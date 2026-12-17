// PhoneAudioBridge.Wired — managed wrapper for the wired iPhone audio backend.
//
// Native dependency: WiredAudioEngine.dll (x64) + libusb-1.0.dll, both shipped
// in engine/WiredCapture/runtime. WiredAudioEngine.dll is an audio-only fork of
// Mirract's iPhoneMirror.Core (GPL-3.0-only, upstream commit 641c55bc...); see
// engine/WiredCapture/INTEGRATION.md and licenses/.
//
// Contract highlights
//   * Native C ABI = Mirract CoreApi.h, API version 18 (a subset is used).
//   * Start() negotiates a QuickTime USB session in the "compatible" (Demo)
//     projection mode and asks for system audio only. The engine keeps the
//     QuickTime video credit protocol alive but never parses, queues, decodes
//     or renders video. Audio is played by the in-DLL WASAPI renderer to the
//     current default Windows render endpoint.
//   * The DLL is loaded lazily through a DllImport resolver. If the runtime
//     DLLs are not next to the host executable, call UseRuntimeDirectory()
//     before the first engine call.
//   * Status is reported by polling the native status snapshot (~4 Hz while a
//     session is starting/streaming). StatusChanged is raised on a thread-pool
//     thread; WinUI callers must marshal to the UI thread.
//
// This file is dependency-free (BCL only) and targets C# 12 / .NET 10. It also
// compiles for net8.0+ if the host app is multi-targeted.

using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PhoneAudioBridge.Wired;

#region Public models

/// <summary>Capture state reported by the native engine (Mirract CaptureState).</summary>
public enum WiredState
{
    Idle = 0,
    ActivatingUsb = 1,
    WaitingForDevice = 2,
    Handshaking = 3,
    Streaming = 4,
    Stopping = 5,
    Stopped = 6,
    Error = 7,
}

/// <summary>
/// Failure classification (Mirract CaptureFailureKind). The audio-only engine
/// never raises NoVideoFrames / InvalidVideoDimensions; VideoStream and Decoder
/// are only reported by the engine's USB/transport classification for errors
/// that occur after the media loop started (kept for truthful diagnostics).
/// </summary>
public enum WiredFailureKind
{
    None = 0,
    UsbConnection = 1,
    SessionCreation = 2,
    Driver = 3,
    VideoStream = 4,
    InvalidVideoDimensions = 5,
    NoVideoFrames = 6,
    SystemClosed = 7,
    DeviceDisconnected = 8,
    Timeout = 9,
    ExistingSession = 10,
    ChildProcessExited = 11,
    Unknown = 100,
}

/// <summary>Where in the USB/QuickTime pipeline a failure happened.</summary>
public enum WiredFailureStage
{
    None = 0,
    UsbPreflight = 1,
    UsbActivation = 2,
    DeviceReenumeration = 3,
    InterfaceOpen = 4,
    QuickTimeHandshake = 5,
    VideoStream = 6,
    Decoder = 7,
    SessionTeardown = 8,
    DeviceDiscovery = 9,
}

/// <summary>Connection state of a discovered device (Mirract ConnectionState).</summary>
public enum WiredConnectionState
{
    Disconnected = 0,
    UsbPresentNoMux = 1,
    Connected = 2,
    Paired = 3,
    Ready = 4,
    Error = 5,
}

/// <summary>One USB iPhone/iPad discovered through usbmux/Apple Mobile Device Service.</summary>
public sealed record WiredDevice(
    string Udid,
    string Name,
    string ProductType,
    string OsVersion,
    string ConnectionType,
    string Status,
    WiredConnectionState ConnectionState,
    bool UsbConnected,
    bool PairRecordPresent,
    bool LockdownAccessible);

/// <summary>
/// Read-only environment / driver readiness snapshot. All fields are reported by
/// the native engine; "physical Apple USB devices" counts PnP Apple USB devices,
/// while LibusbAppleDevices counts devices visible to the libusb-1.0/driver
/// stack (0 is expected before a libusb0 filter or WinUSB binding is installed).
/// </summary>
public sealed record WiredEnvironment(
    bool AppleMobileDeviceServiceInstalled,
    bool AppleMobileDeviceServiceRunning,
    bool StandardUsbmuxAvailable,
    bool CaptureUsbmuxAvailable,
    uint PhysicalAppleUsbDevices,
    bool LibusbRuntimeAvailable,
    bool UsbDkBackendAvailable,
    bool UsbDkBackendKnown,
    uint LibusbAppleDevices,
    bool LibusbAppleDevicesKnown,
    string LibusbVersion,
    string NativeDiagnostic);

/// <summary>
/// Immutable status snapshot. <see cref="NativeMessage"/> is the upstream
/// engine's message (predominantly Simplified Chinese); prefer <see cref="State"/>
/// and <see cref="ErrorSummary"/> for UI text and keep NativeMessage for logs.
/// </summary>
public sealed record WiredStatus
{
    public WiredState State { get; init; }
    public WiredFailureKind FailureKind { get; init; }
    public WiredFailureStage FailureStage { get; init; }
    /// <summary>Native error code (e.g. -2101 USB, -2104 handshake, -2105 video timeout (audio-only: unused), -116 libusb0 write timeout).</summary>
    public int ErrorCode { get; init; }
    /// <summary>Raw upstream status/error message. Diagnostic only; do not localize from it.</summary>
    public string NativeMessage { get; init; } = string.Empty;
    /// <summary>Always 0 in the audio-only build (no video is decoded or rendered).</summary>
    public uint Width { get; init; }
    /// <summary>Always 0 in the audio-only build.</summary>
    public uint Height { get; init; }
    /// <summary>Video packet rate observed on the transport (packets are counted and credited, never decoded).</summary>
    public double Fps { get; init; }
    /// <summary>Count of video transport packets received since the session started (diagnostic only).</summary>
    public ulong VideoPackets { get; init; }
    /// <summary>Count of audio packets received since the session started. This is the primary liveness signal.</summary>
    public ulong AudioPackets { get; init; }
    public uint AudioSampleRate { get; init; }
    public uint AudioChannels { get; init; }

    public bool IsStreaming => State == WiredState.Streaming;
    public bool IsError => State == WiredState.Error;
    public bool IsBusy => State is WiredState.ActivatingUsb or WiredState.WaitingForDevice
        or WiredState.Handshaking or WiredState.Stopping;
    public string StateText => WiredText.State(State);

    /// <summary>Friendly one-line error for UI; empty unless State == Error.</summary>
    public string ErrorSummary => State != WiredState.Error
        ? string.Empty
        : $"{WiredText.Kind(FailureKind)} at {WiredText.Stage(FailureStage)} (code {ErrorCode}). {NativeMessage}".Trim();
}

/// <summary>Result of <see cref="WiredEngine.Stop"/>. Non-zero codes are warnings/errors after teardown.</summary>
public sealed record WiredStopResult(int Code, string? NativeMessage)
{
    /// <summary>True when teardown completed cleanly (code 0).</summary>
    public bool Success => Code == 0;
    /// <summary>Code -12: stopped, but the engine could not confirm the Apple USB configuration was restored.</summary>
    public bool UsbRestoreUnconfirmed => Code is -11 or -12;
    public string Description => Code switch
    {
        0 => "Stopped.",
        -11 => "Teardown failed or the Apple USB configuration could not be restored.",
        -12 => "Stopped, but restoration of the normal Apple USB configuration was not confirmed.",
        _ => WiredText.Result(Code),
    };
}

/// <summary>
/// Driver readiness for the wired QuickTime capture path. The backend needs the
/// libusb-win32 (libusb0) upper filter bound to the Apple mobile USB *parent*;
/// Apple's own parent driver and Apple Mobile Device Service remain in place.
/// </summary>
public enum WiredDriverState
{
    Unknown = 0,
    /// <summary>No libusb0 runtime files, service, filter binding or Apple device found.</summary>
    Missing = 1,
    /// <summary>Only part of the runtime/service/filter stack exists; connect an iPhone and reinstall.</summary>
    Incomplete = 2,
    /// <summary>libusb0 runtime + kernel service are present but no filter is bound and no Apple device is attached.</summary>
    DeviceNotAttached = 3,
    /// <summary>An Apple mobile USB device is attached but the filter stack is not ready for it.</summary>
    NeedsInstall = 4,
    /// <summary>A libusb0 filter is bound to an Apple mobile USB parent and the runtime/service are present.</summary>
    Installed = 5,
}

/// <summary>
/// Snapshot used by the Settings page. Detection is read-only (registry + file
/// presence + native environment) and needs no elevation. The installer
/// (driver/Install-WiredAudioFilter.ps1) is what needs UAC.
/// </summary>
public sealed record WiredDriverStatus(
    WiredDriverState State,
    bool RuntimeDllPresent,
    bool KernelDriverFilePresent,
    bool ServiceRegistered,
    bool FilterBoundToAppleUsb,
    bool AppleUsbDevicePresent,
    bool LibusbSeesAppleDevice,
    string ExistingRuntimeVersion,
    IReadOnlyList<string> BoundAppleParentInstanceIds,
    string Summary)
{
    /// <summary>An install is actionable now (an iPhone is attached and not yet fully bound).</summary>
    public bool CanInstallNow => AppleUsbDevicePresent && State is WiredDriverState.NeedsInstall or WiredDriverState.Incomplete;
}

public sealed class WiredStatusChangedEventArgs : EventArgs
{
    public WiredStatusChangedEventArgs(WiredStatus status) => Status = status;
    public WiredStatus Status { get; }
}

/// <summary>Thrown when a native call returns a non-zero result.</summary>
public sealed class WiredException : Exception
{
    public WiredException(string operation, int resultCode, string? nativeMessage)
        : base(Format(operation, resultCode, nativeMessage))
    {
        Operation = operation;
        ResultCode = resultCode;
        NativeMessage = nativeMessage;
    }

    public string Operation { get; }
    public int ResultCode { get; }
    public string? NativeMessage { get; }

    private static string Format(string operation, int resultCode, string? nativeMessage)
    {
        var summary = $"{operation} failed: {WiredText.Result(resultCode)} (0x{unchecked((uint)resultCode):X8}, {resultCode}).";
        return string.IsNullOrWhiteSpace(nativeMessage) ? summary : $"{summary} Native detail: {nativeMessage}";
    }
}

#endregion

/// <summary>
/// Reusable wrapper for the wired USB iPhone audio engine.
/// Create one instance per process, call <see cref="Initialize"/> then
/// <see cref="EnumerateDevices"/>, then <see cref="Start"/>. <see cref="Start"/>
/// can block for several seconds while USB preflight runs — call it from a
/// background thread or wrap in Task.Run from the UI.
/// </summary>
public sealed class WiredEngine : IDisposable
{
    private const string NativeDll = "WiredAudioEngine.dll";
    private const int ApiVersion = 18;
    private const int PollIntervalMs = 250;

    private static string? s_runtimeDirectory;
    private static readonly object s_resolverGate = new();

    private readonly object _gate = new();
    private readonly Timer _timer;
    private readonly string? _logFilePath;
    private WiredStatus? _lastPublished;
    private bool _initialized;
    private bool _disposed;
    private float _volume = 1.0f;
    private bool _muted;
    private int _polling;

    static WiredEngine()
    {
        try
        {
            // One resolver per assembly. Re-registering throws; ignore because
            // another WiredEngine-first call already installed the same resolver.
            NativeLibrary.SetDllImportResolver(typeof(WiredEngine).Assembly, ResolveNativeLibrary);
        }
        catch (InvalidOperationException)
        {
        }
    }

    /// <param name="logFilePath">
    /// Optional explicit native log file. When null the upstream default
    /// %TEMP%\iPhoneMirror-capture.log is used. The value is exported to the
    /// native logger through IPHONE_MIRROR_LOG_FILE during Initialize (process-wide).
    /// </param>
    public WiredEngine(string? logFilePath = null)
    {
        _logFilePath = string.IsNullOrWhiteSpace(logFilePath) ? null : Path.GetFullPath(logFilePath);
        _timer = new Timer(_ => PollStatus(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Raised on a thread-pool thread when state/failure/audio-packet counters change.</summary>
    public event EventHandler<WiredStatusChangedEventArgs>? StatusChanged;

    public bool IsInitialized => _initialized;

    /// <summary>Default upstream log file (unless overridden by IPHONE_MIRROR_LOG_FILE).</summary>
    public static string DefaultLogFilePath => Path.Combine(Path.GetTempPath(), "iPhoneMirror-capture.log");

    /// <summary>
    /// Point native DLL resolution at a folder containing WiredAudioEngine.dll
    /// and libusb-1.0.dll. Call before the first engine call. Not needed when
    /// the runtime files are copied next to the host executable.
    /// </summary>
    public static void UseRuntimeDirectory(string? directory)
    {
        lock (s_resolverGate)
        {
            s_runtimeDirectory = string.IsNullOrWhiteSpace(directory) ? null : Path.GetFullPath(directory);
        }
    }

    private static IntPtr ResolveNativeLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, NativeDll, StringComparison.OrdinalIgnoreCase))
            return IntPtr.Zero;
        string? directory;
        lock (s_resolverGate) directory = s_runtimeDirectory;
        if (!string.IsNullOrEmpty(directory))
        {
            var candidate = Path.Combine(directory, NativeDll);
            if (File.Exists(candidate)) return NativeLibrary.Load(candidate);
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Calls the native im_api_version export. This is the cheapest way to prove
    /// WiredAudioEngine.dll loads and its C ABI is reachable; no initialization
    /// or state change is required.
    /// </summary>
    public static int GetNativeApiVersion()
    {
        try
        {
            return (int)Native.im_api_version();
        }
        catch (DllNotFoundException error)
        {
            throw new WiredException("Load WiredAudioEngine.dll", -100,
                $"Could not load {NativeDll}. Copy runtime\\WiredAudioEngine.dll and runtime\\libusb-1.0.dll next to the app or call WiredEngine.UseRuntimeDirectory. {error.Message}");
        }
        catch (BadImageFormatException error)
        {
            throw new WiredException("Load WiredAudioEngine.dll", -100,
                $"WiredAudioEngine.dll is not a loadable x64 image for this process. {error.Message}");
        }
    }

    /// <summary>
    /// Validate the managed/native struct layouts, then initialize Winsock and
    /// the native logger. Safe to call more than once.
    /// </summary>
    public void Initialize()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_initialized) return;
            if (!Environment.Is64BitProcess)
                throw new PlatformNotSupportedException("WiredAudioEngine is an x64-only native engine.");
            ValidateAbi();
            if (_logFilePath is not null)
                Environment.SetEnvironmentVariable("IPHONE_MIRROR_LOG_FILE", _logFilePath);
            int rc = Native.im_initialize();
            if (rc != 0) throw new WiredException("Initialize", rc, LastError());
            _initialized = true;
        }
    }

    /// <summary>Read driver/USB environment readiness. Requires Initialize().</summary>
    public WiredEnvironment GetEnvironment()
    {
        EnsureInitialized();
        var native = NativeEnvironmentInfo.Create();
        int rc = Native.im_get_environment(ref native);
        if (rc != 0) throw new WiredException("GetEnvironment", rc, LastError());
        return new WiredEnvironment(
            native.AppleMobileDeviceServiceInstalled != 0,
            native.AppleMobileDeviceServiceRunning != 0,
            native.StandardUsbmuxAvailable != 0,
            native.CaptureUsbmuxAvailable != 0,
            native.PhysicalAppleUsbDevices,
            native.LibusbRuntimeAvailable != 0,
            native.UsbDkBackendAvailable != 0,
            native.UsbDkBackendKnown != 0,
            native.LibusbAppleDevices,
            native.LibusbAppleDevicesKnown != 0,
            native.LibusbVersion ?? string.Empty,
            native.Diagnostic ?? string.Empty);
    }

    /// <summary>
    /// Enumerate Apple USB devices currently visible through usbmux (the same
    /// list also includes AirPlay devices when a wireless receiver is running;
    /// this engine does not start one, so all entries here are wired).
    /// Returns an empty list when no phone is attached.
    /// </summary>
    public IReadOnlyList<WiredDevice> EnumerateDevices(bool refreshMetadata = false)
    {
        EnsureInitialized();
        uint count = 0;
        int rc = Native.im_refresh_devices_ex(null, ref count, refreshMetadata ? 1 : 0);
        if (rc != 0) throw new WiredException("EnumerateDevices", rc, LastError());
        if (count == 0) return Array.Empty<WiredDevice>();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var buffer = new NativeDeviceInfo[count];
            for (int i = 0; i < buffer.Length; i++) buffer[i] = NativeDeviceInfo.Create();
            uint capacity = count;
            rc = Native.im_refresh_devices_ex(buffer, ref capacity, 0);
            if (rc == -3 /* BufferTooSmall */ && capacity > count)
            {
                count = capacity;
                continue;
            }
            if (rc != 0) throw new WiredException("EnumerateDevices", rc, LastError());
            count = capacity;
            var result = new List<WiredDevice>((int)Math.Min(capacity, count));
            for (int i = 0; i < Math.Min(buffer.Length, (int)capacity); i++)
            {
                var d = buffer[i];
                result.Add(new WiredDevice(
                    d.Udid ?? string.Empty,
                    d.Name ?? string.Empty,
                    d.ProductType ?? string.Empty,
                    d.OsVersion ?? string.Empty,
                    d.ConnectionType ?? string.Empty,
                    d.Status ?? string.Empty,
                    (WiredConnectionState)d.State,
                    d.UsbConnected != 0,
                    d.PairRecordPresent != 0,
                    d.LockdownAccessible != 0));
            }
            return result;
        }
        throw new WiredException("EnumerateDevices", -3, "Device list changed repeatedly while enumerating.");
    }

    /// <summary>
    /// Probe the libusb0 filter path for a specific device (read-only, exact
    /// serial). Returns false when the device is absent or the filter is not
    /// installed; the call itself still succeeds.
    /// </summary>
    public bool IsLibusb0DeviceAvailable(string deviceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        EnsureInitialized();
        int available = 0;
        int rc = Native.im_is_libusb0_device_available(deviceId, ref available);
        if (rc != 0) throw new WiredException("IsLibusb0DeviceAvailable", rc, LastError());
        return available != 0;
    }

    /// <summary>
    /// Read-only driver readiness for the Settings page. Combines the native
    /// environment snapshot with registry/file checks: System32\libusb0.dll +
    /// System32\drivers\libusb0.sys + the kernel service key Services\libusb0,
    /// plus Apple USB parents whose UpperFilters value contains libusb0.
    /// Does not elevate and changes nothing. PnP enumeration inside the native
    /// environment call can take several seconds; call it off the UI thread.
    /// </summary>
    public WiredDriverStatus GetDriverStatus()
    {
        EnsureInitialized();
        var env = GetEnvironment();
        string system32 = Environment.SystemDirectory;
        string dllPath = Path.Combine(system32, "libusb0.dll");
        string sysPath = Path.Combine(system32, "drivers", "libusb0.sys");
        bool dllPresent = File.Exists(dllPath);
        bool sysPresent = File.Exists(sysPath);
        string version = string.Empty;
        if (dllPresent)
        {
            try { version = System.Diagnostics.FileVersionInfo.GetVersionInfo(dllPath).FileVersion ?? string.Empty; }
            catch { /* version text is diagnostic only */ }
        }
        bool serviceRegistered = false;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\libusb0", writable: false);
            if (key is not null)
                serviceRegistered = key.GetValue("Type") is int type && type == 1;
        }
        catch { /* treated as not registered */ }

        var bound = FindBoundAppleParentInstanceIds();
        bool applePresent = env.PhysicalAppleUsbDevices > 0;
        bool filterBound = bound.Count > 0;
        bool runtimeReady = dllPresent && sysPresent && serviceRegistered;
        bool libusbSees = env.LibusbAppleDevicesKnown && env.LibusbAppleDevices > 0;

        WiredDriverState state;
        if (runtimeReady && filterBound) state = WiredDriverState.Installed;
        else if (applePresent) state = WiredDriverState.NeedsInstall;
        else if (!dllPresent && !sysPresent && !serviceRegistered && !filterBound) state = WiredDriverState.Missing;
        else if (runtimeReady) state = WiredDriverState.DeviceNotAttached;
        else state = WiredDriverState.Incomplete;

        string summary = state switch
        {
            WiredDriverState.Installed => applePresent
                ? "libusb0 filter is installed on the Apple USB parent. Replug the iPhone if capture still fails."
                : "libusb0 filter is installed on a previously seen Apple USB device; connect the iPhone to use it.",
            WiredDriverState.NeedsInstall => "An Apple USB device is attached but the libusb0 filter stack is not ready. Run Install-WiredAudioFilter.ps1 (elevated) and replug the iPhone.",
            WiredDriverState.DeviceNotAttached => "libusb0 runtime and service are present, but no filter is bound yet. Connect and unlock the iPhone over USB, then run Install-WiredAudioFilter.ps1 (elevated).",
            WiredDriverState.Incomplete => "The libusb0 stack is only partially present (files, service or bindings). Connect the iPhone and run Install-WiredAudioFilter.ps1; use -ForcePayload to repair a mismatched runtime.",
            WiredDriverState.Missing => "libusb0 runtime/service/filter not found. Connect the iPhone via USB and run Install-WiredAudioFilter.ps1 (elevated).",
            _ => "Driver state unknown.",
        };
        return new WiredDriverStatus(state, dllPresent, sysPresent, serviceRegistered, filterBound,
            applePresent, libusbSees, version, bound, summary);
    }

    /// <summary>
    /// Start an audio-only wired capture for the given USB UDID.
    /// Blocks while the engine preflights and claims the USB device; typically
    /// returns quickly when the device is absent. Throws <see cref="WiredException"/>
    /// when the session cannot be started. A successful return means only that
    /// the session worker was launched: observe <see cref="StatusChanged"/> or
    /// poll <see cref="GetStatus"/> for Streaming / Error.
    /// </summary>
    public void Start(string deviceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        EnsureInitialized();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            float volume;
            bool muted;
            lock (_volumeGate)
            {
                volume = _volume;
                muted = _muted;
            }

            // Audio-only, compatible (Demo) QuickTime projection. requested_*,
            // target_fps and the decoder/color values are video-preview controls;
            // the audio-only fork ignores them except for the HPD1 display
            // request, and the fixed Demo mode avoids the native AirPlay/AVC444
            // path entirely.
            var options = new NativeCaptureOptions
            {
                StructSize = (uint)Marshal.SizeOf<NativeCaptureOptions>(),
                ApiVersion = ApiVersion,
                RequestedWidth = 0,
                RequestedHeight = 0,
                TargetFps = 0,
                PlayAudio = muted ? 0 : 1,
                AudioVolume = volume,
                Reserved0 = 0,
                Reserved1 = 0,
                Reserved2 = 0, // 0 = compatible / Demo QuickTime mode (no AVC444)
                Reserved3 = 0, // decoder preference: auto (unused)
                Reserved4 = 0, // color preference: auto (unused)
            };
            int rc = Native.im_start_capture_with_options(deviceId, ref options);
            if (rc != 0) throw new WiredException("Start", rc, LastError());
            _lastPublished = null;
            StartPolling();
        }
    }

    /// <summary>
    /// Stop the active session and release USB resources. Blocks while the
    /// engine tears the QuickTime session down (bounded; can take a few seconds).
    /// Returns a result instead of throwing so callers can surface the "stopped
    /// but Apple USB configuration restore not confirmed" warning (-12).
    /// </summary>
    public WiredStopResult Stop()
    {
        EnsureInitialized();
        WiredStopResult result;
        lock (_gate)
        {
            int rc = Native.im_stop_capture();
            result = new WiredStopResult(rc, rc == 0 ? null : LastError());
        }
        StopPolling();
        try
        {
            Publish(GetStatus(), force: true);
        }
        catch
        {
            // Status is best-effort after a failed stop.
        }
        return result;
    }

    /// <summary>Read a consistent native status snapshot. Never throws for an idle engine.</summary>
    public WiredStatus GetStatus()
    {
        EnsureInitialized();
        var native = NativeCaptureStatus.Create();
        int rc = Native.im_get_capture_status(ref native);
        if (rc != 0) throw new WiredException("GetStatus", rc, LastError());
        return new WiredStatus
        {
            State = (WiredState)native.State,
            FailureKind = (WiredFailureKind)native.FailureKind,
            FailureStage = (WiredFailureStage)native.FailureStage,
            ErrorCode = native.ErrorCode,
            NativeMessage = native.Message ?? string.Empty,
            Width = native.Width,
            Height = native.Height,
            Fps = native.Fps,
            VideoPackets = native.VideoFrames,
            AudioPackets = native.AudioPackets,
            AudioSampleRate = native.AudioSampleRate,
            AudioChannels = native.AudioChannels,
        };
    }

    /// <summary>Append a sanitized line (max 4096 chars) to the native log. Requires Initialize().</summary>
    public void LogMessage(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        EnsureInitialized();
        int rc = Native.im_log_message(message);
        if (rc != 0) throw new WiredException("LogMessage", rc, LastError());
    }

    /// <summary>Optional explicit native log file passed to the constructor.</summary>
    public string? LogFilePath => _logFilePath ?? DefaultLogFilePath;

    /// <summary>Linear output gain in [0, 1]. Stored natively; takes effect immediately on the WASAPI render thread.</summary>
    public float Volume
    {
        get { lock (_volumeGate) return _volume; }
        set
        {
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), "Volume must be finite.");
            var clamped = Math.Clamp(value, 0f, 1f);
            if (_initialized)
            {
                int rc = Native.im_set_audio_volume(clamped);
                if (rc != 0) throw new WiredException("Set volume", rc, LastError());
            }
            lock (_volumeGate) _volume = clamped;
        }
    }

    /// <summary>
    /// Mute switch. Implemented as the engine's playback-enable gate (linear
    /// gain ramps to zero over one WASAPI buffer); the QuickTime audio stream
    /// keeps arriving so un-muting is immediate.
    /// </summary>
    public bool Muted
    {
        get { lock (_volumeGate) return _muted; }
        set
        {
            if (_initialized)
            {
                int rc = Native.im_set_audio_enabled(value ? 0 : 1);
                if (rc != 0) throw new WiredException("Set mute", rc, LastError());
            }
            lock (_volumeGate) _muted = value;
        }
    }

    /// <summary>True while the status polling timer is active.</summary>
    public bool IsPolling => Volatile.Read(ref _polling) != 0;

    private readonly object _volumeGate = new();

    private void EnsureInitialized()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized) throw new InvalidOperationException("WiredEngine.Initialize() must be called first.");
    }

    private static string? LastError()
    {
        var pointer = Native.im_last_error();
        return pointer == IntPtr.Zero ? null : Marshal.PtrToStringUni(pointer);
    }

    private void StartPolling()
    {
        Interlocked.Exchange(ref _polling, 1);
        _timer.Change(0, PollIntervalMs);
    }

    private void StopPolling()
    {
        Interlocked.Exchange(ref _polling, 0);
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    private void PollStatus()
    {
        if (Volatile.Read(ref _polling) == 0 || !_initialized || _disposed) return;
        try
        {
            Publish(GetStatus(), force: false);
        }
        catch
        {
            // A failed poll must never crash a background timer; the next tick retries.
        }
    }

    private void Publish(WiredStatus status, bool force)
    {
        lock (_gate)
        {
            var previous = _lastPublished;
            bool changed = previous is null
                || previous.State != status.State
                || previous.FailureKind != status.FailureKind
                || previous.FailureStage != status.FailureStage
                || previous.ErrorCode != status.ErrorCode
                || previous.AudioPackets != status.AudioPackets
                || previous.AudioSampleRate != status.AudioSampleRate
                || previous.AudioChannels != status.AudioChannels;
            if (!changed && !force) return;
            _lastPublished = status;
        }
        StatusChanged?.Invoke(this, new WiredStatusChangedEventArgs(status));
    }

    // Apple mobile capture PIDs, identical to Mirract's config/apple-mobile-capture-pids.txt.
    private static readonly string[] s_appleMobilePids =
    {
        "1290", "1291", "1292", "1293", "1294", "1297", "1299", "129A", "129C", "129D", "129E", "129F",
        "12A0", "12A1", "12A2", "12A3", "12A4", "12A5", "12A6", "12A8", "12A9", "12AA", "12AB", "12AC",
    };

    private static readonly Regex s_appleParentId = new(
        @"^USB\\VID_05AC&PID_(?<pid>[0-9A-F]{4})\\(?<serial>[A-Za-z0-9][A-Za-z0-9-]{6,39})$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Apple USB parent instance ids (USB\VID_05AC&amp;PID_xxxx\serial) that
    /// currently list libusb0 in their UpperFilters registry value. Includes
    /// previously connected devices; this mirrors the test the installer uses.
    /// </summary>
    private static List<string> FindBoundAppleParentInstanceIds()
    {
        var result = new List<string>();
        try
        {
            using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB", writable: false);
            if (usb is null) return result;
            foreach (var vendor in usb.GetSubKeyNames())
            {
                if (!vendor.StartsWith("VID_05AC&PID_", StringComparison.OrdinalIgnoreCase)) continue;
                var pid = vendor.Substring("VID_05AC&PID_".Length);
                if (Array.FindIndex(s_appleMobilePids, p => string.Equals(p, pid, StringComparison.OrdinalIgnoreCase)) < 0) continue;
                using var vendorKey = usb.OpenSubKey(vendor);
                if (vendorKey is null) continue;
                foreach (var serial in vendorKey.GetSubKeyNames())
                {
                    var instanceId = $"USB\\{vendor}\\{serial}";
                    if (!s_appleParentId.IsMatch(instanceId)) continue;
                    using var instanceKey = vendorKey.OpenSubKey(serial);
                    if (instanceKey?.GetValue("UpperFilters") is string[] filters &&
                        Array.Exists(filters, f => string.Equals(f, "libusb0", StringComparison.OrdinalIgnoreCase)))
                    {
                        result.Add(instanceId);
                    }
                }
            }
        }
        catch
        {
            // Best-effort diagnostic: an unreadable registry yields no bindings.
        }
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    private static void ValidateAbi()
    {
        void Expect<T>(int expected) where T : struct
        {
            int actual = Marshal.SizeOf<T>();
            if (actual != expected)
                throw new InvalidOperationException(
                    $"Native ABI mismatch: managed {typeof(T).Name} is {actual} bytes, engine API v{ApiVersion} expects {expected}.");
        }
        Expect<NativeDeviceInfo>(1184);
        Expect<NativeEnvironmentInfo>(1136);
        Expect<NativeCaptureOptions>(48);
        Expect<NativeCaptureStatus>(464);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            StopPolling();
            _timer.Dispose();
            if (_initialized)
            {
                try { Native.im_stop_capture(); } catch { /* best effort */ }
                try { Native.im_shutdown(); } catch { /* best effort */ }
                _initialized = false;
            }
        }
        GC.SuppressFinalize(this);
    }
}

#region Native interop (CoreApi.h, API version 18)

internal static class Native
{
    [DllImport("WiredAudioEngine.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int im_initialize();

    [DllImport("WiredAudioEngine.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void im_shutdown();

    [DllImport("WiredAudioEngine.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern uint im_api_version();

    [DllImport("WiredAudioEngine.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr im_last_error();

    [DllImport("WiredAudioEngine.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int im_get_environment(ref NativeEnvironmentInfo environment);

    [DllImport("WiredAudioEngine.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int im_refresh_devices_ex(
        [In, Out] NativeDeviceInfo[]? devices, ref uint count, int refreshMetadata);

    [DllImport("WiredAudioEngine.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int im_start_capture_with_options(
        [MarshalAs(UnmanagedType.LPWStr)] string udid, ref NativeCaptureOptions options);

    [DllImport("WiredAudioEngine.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int im_stop_capture();

    [DllImport("WiredAudioEngine.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int im_get_capture_status(ref NativeCaptureStatus status);

    [DllImport("WiredAudioEngine.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int im_set_audio_volume(float volume);

    [DllImport("WiredAudioEngine.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int im_set_audio_enabled(int enabled);

    [DllImport("WiredAudioEngine.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int im_is_libusb0_device_available(
        [MarshalAs(UnmanagedType.LPWStr)] string udid, ref int available);

    [DllImport("WiredAudioEngine.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int im_log_message([MarshalAs(UnmanagedType.LPWStr)] string message);
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct NativeDeviceInfo
{
    public uint StructSize;
    public uint ApiVersion;
    public uint DeviceId;
    public uint MuxPort;
    public int State;
    public int UsbConnected;
    public int PairRecordPresent;
    public int LockdownAccessible;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Udid;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ProductType;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string OsVersion;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string ConnectionType;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 192)] public string Status;

    public static NativeDeviceInfo Create() => new()
    {
        StructSize = (uint)Marshal.SizeOf<NativeDeviceInfo>(),
        ApiVersion = 18,
        Udid = string.Empty,
        Name = string.Empty,
        ProductType = string.Empty,
        OsVersion = string.Empty,
        ConnectionType = string.Empty,
        Status = string.Empty,
    };
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct NativeEnvironmentInfo
{
    public uint StructSize;
    public uint ApiVersion;
    public int AppleMobileDeviceServiceInstalled;
    public int AppleMobileDeviceServiceRunning;
    public int StandardUsbmuxAvailable;
    public int CaptureUsbmuxAvailable;
    public uint PhysicalAppleUsbDevices;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 512)] public string Diagnostic;
    public int LibusbRuntimeAvailable;
    public int UsbDkBackendAvailable;
    public uint LibusbAppleDevices;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string LibusbVersion;
    public int UsbDkBackendKnown;
    public int LibusbAppleDevicesKnown;

    public static NativeEnvironmentInfo Create() => new()
    {
        StructSize = (uint)Marshal.SizeOf<NativeEnvironmentInfo>(),
        Diagnostic = string.Empty,
        LibusbVersion = string.Empty,
    };
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeCaptureOptions
{
    public uint StructSize;
    public uint ApiVersion;
    public uint RequestedWidth;
    public uint RequestedHeight;
    public uint TargetFps;
    public int PlayAudio;
    public float AudioVolume;
    public uint Reserved0;
    public uint Reserved1;
    public uint Reserved2;
    public uint Reserved3;
    public uint Reserved4;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct NativeCaptureStatus
{
    public uint StructSize;
    public uint ApiVersion;
    public int State;
    public uint Width;
    public uint Height;
    public double Fps;
    public double LatencyMs;
    public ulong VideoFrames;
    public ulong AudioPackets;
    public uint AudioSampleRate;
    public uint AudioChannels;
    public int FailureKind;
    public int FailureStage;
    public int ErrorCode;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 192)] public string Message;

    public static NativeCaptureStatus Create() => new()
    {
        StructSize = (uint)Marshal.SizeOf<NativeCaptureStatus>(),
        Message = string.Empty,
    };
}

#endregion

#region Text helpers

internal static class WiredText
{
    internal static string State(WiredState state) => state switch
    {
        WiredState.Idle => "Idle",
        WiredState.ActivatingUsb => "Activating USB QuickTime configuration",
        WiredState.WaitingForDevice => "Waiting for the iPhone to reconnect",
        WiredState.Handshaking => "Waiting for the QuickTime handshake",
        WiredState.Streaming => "Streaming audio",
        WiredState.Stopping => "Stopping",
        WiredState.Stopped => "Stopped",
        WiredState.Error => "Error",
        _ => $"Unknown ({state})",
    };

    internal static string Kind(WiredFailureKind kind) => kind switch
    {
        WiredFailureKind.None => "No failure",
        WiredFailureKind.UsbConnection => "USB connection failure",
        WiredFailureKind.SessionCreation => "Session creation failure",
        WiredFailureKind.Driver => "USB driver failure",
        WiredFailureKind.VideoStream => "Transport stream failure",
        WiredFailureKind.InvalidVideoDimensions => "Invalid video dimensions",
        WiredFailureKind.NoVideoFrames => "No video frames",
        WiredFailureKind.SystemClosed => "The iPhone ended the mirroring session",
        WiredFailureKind.DeviceDisconnected => "The iPhone was disconnected",
        WiredFailureKind.Timeout => "Timeout",
        WiredFailureKind.ExistingSession => "A session already exists",
        WiredFailureKind.ChildProcessExited => "A helper process exited",
        WiredFailureKind.Unknown => "Unknown failure",
        _ => $"Unknown ({kind})",
    };

    internal static string Stage(WiredFailureStage stage) => stage switch
    {
        WiredFailureStage.None => "no stage",
        WiredFailureStage.UsbPreflight => "USB preflight",
        WiredFailureStage.UsbActivation => "USB activation",
        WiredFailureStage.DeviceReenumeration => "device re-enumeration",
        WiredFailureStage.InterfaceOpen => "interface open",
        WiredFailureStage.QuickTimeHandshake => "QuickTime handshake",
        WiredFailureStage.VideoStream => "transport stream",
        WiredFailureStage.Decoder => "decoder",
        WiredFailureStage.SessionTeardown => "session teardown",
        WiredFailureStage.DeviceDiscovery => "device discovery",
        _ => $"stage {stage}",
    };

    /// <summary>English gloss for the native Result enum (CoreApi.h).</summary>
    internal static string Result(int code) => code switch
    {
        0 => "OK",
        -1 => "Invalid argument",
        -2 => "Engine is not initialized",
        -3 => "Buffer too small",
        -4 => "USB transport unavailable (device not found, not paired, or USB backend/driver not ready)",
        -5 => "QuickTime protocol error",
        -6 => "Device not found",
        -7 => "Capture backend unavailable",
        -8 => "A capture session already exists",
        -9 => "Driver operation blocked by safety policy",
        -10 => "USB configuration not ready (a configuration switch is in progress)",
        -11 => "Session teardown failed",
        -12 => "Stopped, but the Apple USB configuration restore was not confirmed",
        -100 => "Internal engine error",
        _ => "Native error",
    };
}

#endregion
