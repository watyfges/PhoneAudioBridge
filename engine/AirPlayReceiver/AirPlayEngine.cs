// AirPlayEngine.cs
// Managed wrapper for the native AirPlayCore.dll receiver core shipped by
// xenos1337/AirPlayServer v1.4.0 (MIT; see licenses/ and INTEGRATION.md).
//
// Namespace : PhoneAudioBridge.AirPlay
// Target    : C# 12 / .NET 10. No WPF, WinForms or WinRT dependencies.
//
// Design notes
// ------------
// * AirPlayCore's ap_start() requires a live top-level HWND. It creates its
//   own hidden child window plus a D3D11 renderer under that HWND, and it never
//   makes a window visible itself. Passing a hidden / offscreen top-level
//   window therefore keeps the whole receiver invisible while audio (both
//   audio-only AirPlay and the audio of a mirrored session) still plays.
// * Native callbacks arrive on AirPlayCore's own threads. Strings and images
//   are copied before the callback returns and events are raised on that
//   thread. WinUI callers should pass an event dispatcher to the constructor,
//   for example: new AirPlayEngine(a => dispatcherQueue.TryEnqueue(() => a())).
// * All methods may be called from any thread. Native calls are serialized.
// * One receiver process can host one AirPlayCore instance; ap_start itself
//   also refuses a second instance.
// * Do not gate Start() on CheckBonjour() returning Ready: the native core
//   retries Bonjour registration on its own. BonjourStatus is informational.

using System.Runtime.InteropServices;
using System.Text;

namespace PhoneAudioBridge.AirPlay;

public enum AirPlayState
{
    /// <summary>Not started, or stopped by the caller.</summary>
    Stopped = 0,
    /// <summary>The native receiver is starting / registering with Bonjour.</summary>
    Starting = 1,
    /// <summary>The native receiver is running and advertising itself.</summary>
    Running = 2,
    /// <summary>The native receiver is offline because of an error; see ServerError and LastError.</summary>
    Faulted = 3,
}

/// <summary>Mirrors ApStats.serverError (AP_SERVER_ERROR_*).</summary>
public enum AirPlayServerError
{
    None = 0,
    /// <summary>Bonjour is missing, not answering, or dropped the registration.</summary>
    Bonjour = 1,
    /// <summary>Another program is using the AirPlay TCP port (5001 or 7001).</summary>
    PortInUse = 2,
    Other = 3,
}

/// <summary>Mirrors AP_BONJOUR_* returned by ap_check_bonjour.</summary>
public enum BonjourStatus
{
    Ready = 0,
    /// <summary>The "Bonjour Service" is not installed.</summary>
    NotInstalled = 1,
    /// <summary>Bonjour is installed but stopped; starting it needs elevation.</summary>
    Stopped = 2,
    /// <summary>Bonjour is stopped and the attempt to start it failed (see BonjourError).</summary>
    StartFailed = 3,
}

/// <summary>Video quality preset (only relevant when a sender mirrors video).</summary>
public enum AirPlayQuality
{
    /// <summary>At most 30 new frames per second.</summary>
    Good = 0,
    /// <summary>Frames spaced to 60 per second (native default).</summary>
    Balanced = 1,
    /// <summary>Every frame as soon as it arrives.</summary>
    Fast = 2,
}

public enum AirPlayRemoteCommand
{
    PlayPause,
    Next,
    Previous,
    VolumeUp,
    VolumeDown,
}

public sealed class AirPlayStateChangedEventArgs : EventArgs
{
    public AirPlayStateChangedEventArgs(AirPlayState state, AirPlayServerError error, string? message)
    {
        State = state;
        Error = error;
        Message = message;
    }

    public AirPlayState State { get; }
    public AirPlayServerError Error { get; }
    public string? Message { get; }
}

public sealed class AirPlayConnectionChangedEventArgs : EventArgs
{
    public AirPlayConnectionChangedEventArgs(bool connected, string deviceName)
    {
        Connected = connected;
        DeviceName = deviceName;
    }

    public bool Connected { get; }
    public string DeviceName { get; }
}

public sealed class AirPlayTrackChangedEventArgs : EventArgs
{
    public AirPlayTrackChangedEventArgs(AirPlayTrack track) => Track = track;
    public AirPlayTrack Track { get; }
}

public sealed class AirPlayCoverArtChangedEventArgs : EventArgs
{
    public AirPlayCoverArtChangedEventArgs(byte[]? coverArt) => CoverArt = coverArt;

    /// <summary>JPEG or PNG bytes, at most 8 MiB, or null when the sender cleared the art.</summary>
    public byte[]? CoverArt { get; }
}

public sealed class AirPlayVideoSizeChangedEventArgs : EventArgs
{
    public AirPlayVideoSizeChangedEventArgs(int width, int height)
    {
        Width = width;
        Height = height;
    }

    public int Width { get; }
    public int Height { get; }
}

public sealed class AirPlayPinRequestedEventArgs : EventArgs
{
    public AirPlayPinRequestedEventArgs(int generation, string remoteAddress, string pin)
    {
        Generation = generation;
        RemoteAddress = remoteAddress;
        Pin = pin;
    }

    public int Generation { get; }
    public string RemoteAddress { get; }
    public string Pin { get; }
}

public sealed class AirPlayPinClosedEventArgs : EventArgs
{
    public AirPlayPinClosedEventArgs(int generation) => Generation = generation;
    public int Generation { get; }
}

public sealed class AirPlaySenderPausedChangedEventArgs : EventArgs
{
    public AirPlaySenderPausedChangedEventArgs(bool paused) => Paused = paused;
    public bool Paused { get; }
}

public sealed class AirPlayKeyDownEventArgs : EventArgs
{
    public AirPlayKeyDownEventArgs(int virtualKey, int modifiers)
    {
        VirtualKey = virtualKey;
        Modifiers = modifiers;
    }

    public int VirtualKey { get; }
    /// <summary>AP_MOD_CTRL (1), AP_MOD_SHIFT (2), AP_MOD_ALT (4).</summary>
    public int Modifiers { get; }
}

public sealed class AirPlayVolumeChangedEventArgs : EventArgs
{
    public AirPlayVolumeChangedEventArgs(int volume, bool isMuted)
    {
        Volume = volume;
        IsMuted = isMuted;
    }

    public int Volume { get; }
    public bool IsMuted { get; }
}

/// <summary>Now-playing metadata reported by the sender. Any field may be empty.</summary>
public sealed record AirPlayTrack(string Title, string Artist, string Album)
{
    public static AirPlayTrack Empty { get; } = new("", "", "");

    public bool IsEmpty => Title.Length == 0 && Artist.Length == 0 && Album.Length == 0;

    public override string ToString() => IsEmpty ? "(no track)" : $"{Title} | {Artist} | {Album}";
}

/// <summary>
/// Snapshot of ApStats. <see cref="ServerState"/> is the raw native
/// AP_SERVER_* value (0 offline, 1 running, 2 starting).
/// </summary>
public sealed record AirPlayStats
{
    public static AirPlayStats Empty { get; } = new();

    public int ServerState { get; init; }
    public AirPlayServerError ServerError { get; init; }
    /// <summary>SDL render driver, e.g. "direct3d11". Non-empty once the hidden renderer is up.</summary>
    public string Renderer { get; init; } = "";
    public int VideoWidth { get; init; }
    public int VideoHeight { get; init; }
    public float SourceFps { get; init; }
    public float DisplayFps { get; init; }
    public float FrameTimeMs { get; init; }
    public float LatencyMs { get; init; }
    public float BitrateMbps { get; init; }
    public float TargetFps { get; init; }
    public ulong TotalFrames { get; init; }
    public ulong DroppedFrames { get; init; }
    public ulong TotalBytes { get; init; }
    public int AudioUnderruns { get; init; }
    public int AudioDropped { get; init; }
    public int AudioQueueSize { get; init; }
    public float ConnectionSeconds { get; init; }
    /// <summary>Sender-reported volume, 0..1. Read-only.</summary>
    public float SenderVolume { get; init; }
    public float InputLevel { get; init; }
    /// <summary>Sender audio sample rate, 0 while no audio is playing.</summary>
    public int AudioStreamRate { get; init; }
    /// <summary>Playback device sample rate, 0 while no audio is playing.</summary>
    public int AudioDeviceRate { get; init; }
    /// <summary>True when the sender accepts remote commands (play/pause/next/previous/volume).</summary>
    public bool RemoteControlAvailable { get; init; }
    public int Rotation { get; init; }
    public float Zoom { get; init; }
    public bool CleanFeedReady { get; init; }
    public int HistoryIndex { get; init; }
}

/// <summary>Options for <see cref="AirPlayEngine.Initialize"/>. Only ReceiverName and Volume can be changed later.</summary>
public sealed class AirPlayOptions
{
    /// <summary>Longest receiver name accepted by the native core, in UTF-8 bytes.</summary>
    public const int MaxReceiverNameBytes = 50;

    /// <summary>
    /// Name shown in the iPhone / Mac AirPlay picker. 1..50 UTF-8 bytes, not blank, no control
    /// characters, and no Chinese/CJK code points: the native core (CFgUtf8Utils.cpp v1.4.0)
    /// explicitly rejects CJK names and would silently advertise "AirPlay Receiver" instead.
    /// Keep the UI to Latin/ASCII-compatible names; see <see cref="AirPlayEngine.IsValidReceiverName"/>.
    /// </summary>
    public string ReceiverName { get; set; } = "iPhone Audio Bridge";

    /// <summary>Receiver-side gain, 0..100. 100 leaves the sender's volume untouched.</summary>
    public int Volume { get; set; } = 100;

    /// <summary>Require the sender to enter an on-screen 4-digit PIN. Use PinRequested to answer.</summary>
    public bool RequirePin { get; set; }

    /// <summary>If true, advertise the monitor of the parent HWND; otherwise Width x Height is advertised.</summary>
    public bool MatchMonitorResolution { get; set; }

    /// <summary>Advertised capture width when MatchMonitorResolution is false (native clamps to 640..7680).</summary>
    public int Width { get; set; } = 1920;

    /// <summary>Advertised capture height when MatchMonitorResolution is false (native clamps; even values).</summary>
    public int Height { get; set; } = 1080;

    public AirPlayQuality Quality { get; set; } = AirPlayQuality.Balanced;

    /// <summary>
    /// Create the extra "AirPlay Receiver - Clean Feed" video window. Keep false
    /// for an invisible / audio-only receiver.
    /// </summary>
    public bool CleanFeed { get; set; }

    public bool CleanFeedCrop { get; set; }

    internal AirPlayOptions Clone() => (AirPlayOptions)MemberwiseClone();
}

public interface IAirPlayEngine : IDisposable
{
    AirPlayState State { get; }
    AirPlayServerError ServerError { get; }
    string? LastError { get; }
    BonjourStatus BonjourStatus { get; }
    uint BonjourError { get; }
    string ReceiverName { get; set; }
    int Volume { get; set; }
    bool IsMuted { get; set; }
    bool IsConnected { get; }
    string ConnectedDevice { get; }
    AirPlayTrack Track { get; }
    byte[]? CoverArt { get; }
    bool SenderPaused { get; }
    AirPlayStats Stats { get; }
    nint ViewHandle { get; }

    event EventHandler<AirPlayStateChangedEventArgs>? StateChanged;
    event EventHandler<AirPlayConnectionChangedEventArgs>? ConnectionChanged;
    event EventHandler<AirPlayTrackChangedEventArgs>? TrackChanged;
    event EventHandler<AirPlayCoverArtChangedEventArgs>? CoverArtChanged;
    event EventHandler<AirPlayVideoSizeChangedEventArgs>? VideoSizeChanged;
    event EventHandler<AirPlayPinRequestedEventArgs>? PinRequested;
    event EventHandler<AirPlayPinClosedEventArgs>? PinClosed;
    event EventHandler<AirPlaySenderPausedChangedEventArgs>? SenderPausedChanged;
    event EventHandler<AirPlayKeyDownEventArgs>? KeyDown;
    event EventHandler? DoubleClicked;
    event EventHandler<AirPlayVolumeChangedEventArgs>? VolumeChanged;

    void Initialize(nint parentWindow, AirPlayOptions? options = null);
    bool Start();
    void Stop();
    AirPlayStats RefreshStats();
    BonjourStatus CheckBonjour(out uint nativeError);
    void SetReceiverName(string name);
    void SetVolume(int volume);
    void SetMuted(bool muted);
    void SendRemoteCommand(AirPlayRemoteCommand command);
    void Disconnect();
    void RestartReceiver();
    int RotateVideo();
    void ResetView();
    void SetCapturePrivacy(bool enabled);
    bool AnswerPin(int generation, bool allow);
    void DismissPin(int generation);
}

/// <summary>
/// Thread-safe managed wrapper for xenos1337/AirPlayServer's AirPlayCore.dll.
/// </summary>
public sealed class AirPlayEngine : IAirPlayEngine
{
    private const string CoreDll = "AirPlayCore";
    private const int HistorySize = 30;
    private const int CoverArtMaxBytes = 8 * 1024 * 1024;
    private const int PollIntervalMs = 400;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly object _gate = new();        // serializes native calls and config/lifecycle fields
    private readonly object _publishGate = new(); // serializes event publication so state events stay ordered
    private readonly Action<Action>? _eventDispatcher;
    private readonly Timer _pollTimer;

    private nint _parentWindow;
    private AirPlayOptions _options = new();
    private ApConfig _config;
    private ApCallbacks _nativeCallbacks;
    private bool _initialized;
    private bool _started;
    private bool _disposed;

    // Callback delegates. Keeping them referenced for the engine's lifetime stops
    // the GC from collecting a delegate whose function pointer native code holds.
    private ConnectionChangedNative? _connectionChanged;
    private VideoSizeChangedNative? _videoSizeChanged;
    private PinRequestNative? _pinRequest;
    private PinClosedNative? _pinClosed;
    private KeyDownNative? _keyDown;
    private DoubleClickNative? _doubleClick;
    private TrackInfoChangedNative? _trackInfoChanged;
    private CoverArtChangedNative? _coverArtChanged;
    private SenderPausedChangedNative? _senderPausedChanged;

    private volatile int _state = (int)AirPlayState.Stopped;
    private volatile int _serverError;
    private volatile string? _lastError;
    private volatile int _bonjourStatus;
    private volatile uint _bonjourError;
    private volatile int _volume = 100;
    private volatile bool _muted;
    private volatile bool _connected;
    private volatile bool _senderPaused;
    private volatile string _connectedDevice = "";
    private volatile AirPlayTrack _track = AirPlayTrack.Empty;
    private volatile byte[]? _coverArt;
    private AirPlayStats _stats = AirPlayStats.Empty;

    private int _publishedState = (int)AirPlayState.Stopped;
    private int _publishedError;
    private string? _publishedMessage;

    /// <param name="eventDispatcher">
    /// Optional marshaller for events. Pass e.g. <c>a =&gt; dispatcherQueue.TryEnqueue(() =&gt; a())</c>
    /// to have every event raised on the WinUI UI thread. If null, events are raised on the
    /// thread that produced them (native callbacks, or the internal stats timer).
    /// </param>
    public AirPlayEngine(Action<Action>? eventDispatcher = null)
    {
        _eventDispatcher = eventDispatcher;
        _pollTimer = new Timer(static state => ((AirPlayEngine)state!).OnPollTimer(), this, Timeout.Infinite, Timeout.Infinite);
    }

    // ------------------------------------------------------------------ events

    public event EventHandler<AirPlayStateChangedEventArgs>? StateChanged;
    public event EventHandler<AirPlayConnectionChangedEventArgs>? ConnectionChanged;
    public event EventHandler<AirPlayTrackChangedEventArgs>? TrackChanged;
    public event EventHandler<AirPlayCoverArtChangedEventArgs>? CoverArtChanged;
    public event EventHandler<AirPlayVideoSizeChangedEventArgs>? VideoSizeChanged;
    public event EventHandler<AirPlayPinRequestedEventArgs>? PinRequested;
    public event EventHandler<AirPlayPinClosedEventArgs>? PinClosed;
    public event EventHandler<AirPlaySenderPausedChangedEventArgs>? SenderPausedChanged;
    public event EventHandler<AirPlayKeyDownEventArgs>? KeyDown;
    public event EventHandler? DoubleClicked;
    public event EventHandler<AirPlayVolumeChangedEventArgs>? VolumeChanged;

    // -------------------------------------------------------------- properties

    public AirPlayState State => (AirPlayState)_state;
    public AirPlayServerError ServerError => (AirPlayServerError)_serverError;
    public string? LastError => _lastError;
    public BonjourStatus BonjourStatus => (BonjourStatus)_bonjourStatus;
    /// <summary>Win32 error from the last failed attempt to start the Bonjour service; 0 otherwise.</summary>
    public uint BonjourError => _bonjourError;
    public bool IsConnected => _connected;
    public string ConnectedDevice => _connectedDevice;
    public AirPlayTrack Track => _track;
    /// <summary>JPEG/PNG cover art bytes, or null. Treat the array as read-only.</summary>
    public byte[]? CoverArt => _coverArt;
    public bool SenderPaused => _senderPaused;
    public AirPlayStats Stats => Volatile.Read(ref _stats);
    /// <summary>The hidden native child window created by AirPlayCore under the parent HWND.</summary>
    public nint ViewHandle
    {
        get
        {
            lock (_gate)
            {
                return _started ? ap_get_view() : IntPtr.Zero;
            }
        }
    }

    public int Volume
    {
        get => _volume;
        set => SetVolume(value);
    }

    public bool IsMuted
    {
        get => _muted;
        set => SetMuted(value);
    }

    public string ReceiverName
    {
        get => _options.ReceiverName;
        set => SetReceiverName(value);
    }

    // -------------------------------------------------------------- validation

    /// <summary>
    /// Mirrors the native CFgUtf8Utils::IsReceiverNameValid(): 1..50 UTF-8 bytes, valid UTF-8,
    /// no control characters, not blank, and no Chinese/CJK code points. The native core rejects
    /// those names and would otherwise silently advertise the fallback "AirPlay Receiver", so the
    /// wrapper rejects them up front (ArgumentException from SetReceiverName/Initialize).
    /// </summary>
    public static bool IsValidReceiverName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        int byteLength;
        try
        {
            byteLength = StrictUtf8.GetByteCount(name);
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
        if (byteLength == 0 || byteLength > AirPlayOptions.MaxReceiverNameBytes) return false;

        bool blank = true;
        foreach (Rune rune in name.EnumerateRunes())
        {
            int codePoint = rune.Value;
            if (IsControlCodePoint(codePoint) || IsChineseCodePoint(codePoint)) return false;
            if (!IsSpaceCodePoint(codePoint)) blank = false;
        }
        return !blank;
    }

    // Same rules as AirPlayCore/FgUtf8Utils.cpp (v1.4.0). In particular the native core rejects
    // Chinese code points (it has an explicit IsChineseCodePoint check); other scripts are allowed.
    private static bool IsControlCodePoint(int codePoint) =>
        codePoint < 0x20 || (codePoint >= 0x7F && codePoint <= 0x9F);

    private static bool IsChineseCodePoint(int codePoint) =>
        (codePoint >= 0x3400 && codePoint <= 0x4DBF) ||
        (codePoint >= 0x4E00 && codePoint <= 0x9FFF) ||
        (codePoint >= 0xF900 && codePoint <= 0xFAFF) ||
        (codePoint >= 0x20000 && codePoint <= 0x2FA1F) ||
        (codePoint >= 0x30000 && codePoint <= 0x323AF);

    private static bool IsSpaceCodePoint(int codePoint) =>
        codePoint == 0x20 || codePoint == 0xA0 || codePoint == 0x1680 ||
        (codePoint >= 0x2000 && codePoint <= 0x200A) ||
        codePoint == 0x2028 || codePoint == 0x2029 || codePoint == 0x202F ||
        codePoint == 0x205F || codePoint == 0x3000;

    private static void ValidateOptions(AirPlayOptions options)
    {
        if (!IsValidReceiverName(options.ReceiverName))
        {
            throw new ArgumentException(
                "ReceiverName must be 1..50 UTF-8 bytes, not blank, contain no control characters and no Chinese/CJK characters (the native core would silently fall back to 'AirPlay Receiver').",
                nameof(options));
        }
        if (options.Volume < 0 || options.Volume > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Volume must be between 0 and 100.");
        }
        if (options.Width <= 0 || options.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Width and Height must be positive.");
        }
    }

    // --------------------------------------------------------------- lifecycle

    /// <summary>
    /// Prepares the engine for a given top-level window. Call once before <see cref="Start"/>.
    /// The parent window only needs to exist; it can be hidden or offscreen. Its client area
    /// hosts AirPlayCore's video child, so pass a container sized for the picture if you ever
    /// want the mirrored video visible. For an audio-only / invisible receiver pass a hidden
    /// top-level window and leave <see cref="AirPlayOptions.CleanFeed"/> false.
    /// This also runs ap_check_bonjour(), which may attempt to start the installed Bonjour service.
    /// </summary>
    public void Initialize(nint parentWindow, AirPlayOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (parentWindow == IntPtr.Zero)
        {
            throw new ArgumentException("A valid top-level HWND is required (AirPlayCore creates its video child under it).", nameof(parentWindow));
        }

        options ??= new AirPlayOptions();
        ValidateOptions(options);
        AirPlayOptions copy = options.Clone();

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_initialized)
            {
                throw new InvalidOperationException(
                    "The engine is already initialized. To change options other than ReceiverName/Volume, Dispose it and create a new engine.");
            }

            _parentWindow = parentWindow;
            _options = copy;
            _volume = copy.Volume;
            _muted = false;
            _config = BuildConfigLocked();

            // ap_check_bonjour may try to start "Bonjour Service"; it never throws.
            int status = ap_check_bonjour(out uint error);
            _bonjourStatus = status;
            _bonjourError = error;
            if (status != 0)
            {
                _lastError = DescribeBonjour(status, error);
            }
            _initialized = true;
        }

        UpdatePublishedState();
    }

    /// <summary>
    /// Calls ap_start() and returns true when the native core accepted the call.
    /// The receiver then moves Starting -> Running (or Faulted) asynchronously; poll
    /// <see cref="State"/>/<see cref="RefreshStats"/> or wait for <see cref="StateChanged"/>.
    /// A true return does not mean Bonjour registration has succeeded yet.
    /// </summary>
    public bool Start()
    {
        bool accepted;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_initialized)
            {
                throw new InvalidOperationException("Call Initialize(parentWindow, options) before Start().");
            }
            if (_started)
            {
                return true;
            }

            EnsureCallbacksLocked();
            _config = BuildConfigLocked();
            accepted = ap_start(_parentWindow, ref _nativeCallbacks, ref _config) != 0;
            if (!accepted)
            {
                _state = (int)AirPlayState.Stopped;
                _serverError = 0;
                _lastError = "AirPlayCore rejected ap_start(). Check that the parent HWND is still valid and that no other receiver instance is running in this process.";
                _started = false;
                return false;
            }

            _started = true;
            _stats = AirPlayStats.Empty;
            _state = (int)AirPlayState.Starting;
            _serverError = 0;
            _lastError = null;
            _pollTimer.Change(200, PollIntervalMs);
        }

        RefreshStats();
        return true;
    }

    /// <summary>Calls ap_stop(); safe to call repeatedly, and always safe to call from a UI "stop" handler.</summary>
    public void Stop()
    {
        bool wasConnected;
        lock (_gate)
        {
            if (_disposed) return;
            _pollTimer.Change(Timeout.Infinite, Timeout.Infinite);

            bool wasStarted = _started;
            _started = false;

            // Clear managed state before the blocking native stop so a timer callback that
            // is waiting on _gate cannot read stale stats afterwards.
            wasConnected = _connected;
            _stats = AirPlayStats.Empty;
            _state = (int)AirPlayState.Stopped;
            _serverError = 0;
            _lastError = null;
            _connected = false;
            _connectedDevice = "";
            _track = AirPlayTrack.Empty;
            _coverArt = null;
            _senderPaused = false;

            if (wasStarted)
            {
                ap_stop();
            }
        }

        if (wasConnected)
        {
            Raise(() => ConnectionChanged?.Invoke(this, new AirPlayConnectionChangedEventArgs(false, "")));
        }
        UpdatePublishedState();
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        lock (_gate)
        {
            _disposed = true;
            _initialized = false;
        }
        _pollTimer.Dispose();
        GC.SuppressFinalize(this);
    }

    private void OnPollTimer()
    {
        try
        {
            if (!_disposed)
            {
                RefreshStats();
            }
        }
        catch
        {
            // A timer callback must never take the process down. The next poll retries.
        }
    }

    /// <summary>
    /// Reads ap_get_stats() and updates State/ServerError/LastError/Stats, raising
    /// StateChanged when the receiver state changes. Safe to call at any time.
    /// </summary>
    public AirPlayStats RefreshStats()
    {
        AirPlayStats stats;
        lock (_gate)
        {
            if (_disposed || !_started)
            {
                return _stats;
            }

            ap_get_stats(out ApStats native);
            stats = ConvertStats(native);
            AirPlayState state = MapState(native.ServerState, native.ServerError);
            var error = (AirPlayServerError)native.ServerError;
            string? message = state switch
            {
                AirPlayState.Running => null,
                AirPlayState.Faulted => DescribeServerError(error),
                _ => null,
            };

            Volatile.Write(ref _stats, stats);
            _state = (int)state;
            _serverError = (int)error;
            _lastError = message;
        }

        UpdatePublishedState();
        return stats;
    }

    private void UpdatePublishedState()
    {
        lock (_publishGate)
        {
            var state = (AirPlayState)_state;
            var error = (AirPlayServerError)_serverError;
            string? message = _lastError;
            if ((int)state == _publishedState &&
                (int)error == _publishedError &&
                string.Equals(message, _publishedMessage, StringComparison.Ordinal))
            {
                return;
            }

            _publishedState = (int)state;
            _publishedError = (int)error;
            _publishedMessage = message;
            var args = new AirPlayStateChangedEventArgs(state, error, message);
            Raise(() => StateChanged?.Invoke(this, args));
        }
    }

    private static AirPlayState MapState(int nativeState, int nativeError) => nativeState switch
    {
        1 => AirPlayState.Running,
        2 => AirPlayState.Starting,
        _ => nativeError != 0 ? AirPlayState.Faulted : AirPlayState.Stopped,
    };

    private static string DescribeServerError(AirPlayServerError error) => error switch
    {
        AirPlayServerError.Bonjour =>
            "Bonjour is not available or the receiver could not be advertised. Make sure Apple's \"Bonjour Service\" is running (starting it needs administrator rights), then retry.",
        AirPlayServerError.PortInUse =>
            "Another program is using one of the AirPlay TCP ports (5001 or 7001). Close it and try again.",
        AirPlayServerError.Other =>
            "The AirPlay receiver could not start (internal error).",
        _ => "",
    };

    private static string DescribeBonjour(int status, uint win32Error) => (BonjourStatus)status switch
    {
        BonjourStatus.NotInstalled => "Apple Bonjour is not installed. Install Bonjour for Windows so that devices can discover this PC.",
        BonjourStatus.Stopped => "Apple's \"Bonjour Service\" is stopped. Starting it requires administrator rights; the receiver cannot advertise itself until it runs.",
        BonjourStatus.StartFailed => $"Apple's \"Bonjour Service\" could not be started (Win32 error {win32Error}). Starting it requires administrator rights.",
        _ => "Bonjour is ready.",
    };

    // ----------------------------------------------------- bonjour & config API

    /// <summary>
    /// Re-runs ap_check_bonjour(). It returns Ready only when the installed "Bonjour Service"
    /// is running (or was just started successfully). Note: a user-mode DNS-SD daemon on
    /// TCP 5354 can satisfy the native receiver even while this reports Stopped.
    /// </summary>
    public BonjourStatus CheckBonjour(out uint nativeError)
    {
        BonjourStatus status;
        uint error;
        bool notStarted;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            int raw = ap_check_bonjour(out error);
            status = (BonjourStatus)raw;
            _bonjourStatus = raw;
            _bonjourError = error;
            notStarted = !_started;
            if (notStarted)
            {
                _lastError = raw == 0 ? null : DescribeBonjour(raw, error);
            }
        }
        nativeError = error;
        if (notStarted)
        {
            UpdatePublishedState();
        }
        return status;
    }

    /// <summary>
    /// Changes the advertised name. The native core applies name changes while no sender is
    /// connected: it debounces briefly, restarts its Bonjour registration and keeps the
    /// previous name until the restart completes. Ignored while connected until disconnect.
    /// Throws ArgumentException for invalid names, including Chinese/CJK names (native would
    /// silently fall back to "AirPlay Receiver"). See <see cref="IsValidReceiverName"/>.
    /// </summary>
    public void SetReceiverName(string name)
    {
        if (!IsValidReceiverName(name))
        {
            throw new ArgumentException(
                "ReceiverName must be 1..50 UTF-8 bytes, not blank, contain no control characters and no Chinese/CJK characters (the native core would silently fall back to 'AirPlay Receiver').",
                nameof(name));
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (string.Equals(name, _options.ReceiverName, StringComparison.Ordinal)) return;
            _options.ReceiverName = name;
            ApplyConfigLocked();
        }
    }

    /// <summary>Receiver-side gain, 0..100. Applied to the next audio frame (no restart).</summary>
    public void SetVolume(int volume)
    {
        if (volume < 0 || volume > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(volume), "Volume must be between 0 and 100.");
        }

        bool changed;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            changed = _volume != volume;
            _volume = volume;
            ApplyConfigLocked();
        }

        if (changed) RaiseVolumeChanged();
    }

    /// <summary>Mutes by setting the native output gain to 0; unmuting restores the previous volume.</summary>
    public void SetMuted(bool muted)
    {
        bool changed;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            changed = _muted != muted;
            _muted = muted;
            ApplyConfigLocked();
        }

        if (changed) RaiseVolumeChanged();
    }

    private void RaiseVolumeChanged()
    {
        var args = new AirPlayVolumeChangedEventArgs(_volume, _muted);
        Raise(() => VolumeChanged?.Invoke(this, args));
    }

    private void ApplyConfigLocked()
    {
        if (!_initialized) return;
        _config = BuildConfigLocked();
        if (_started)
        {
            // ap_set_config() is safe while running; the render thread copies it each frame.
            ap_set_config(ref _config);
        }
    }

    private ApConfig BuildConfigLocked() => new()
    {
        DeviceName = EncodeReceiverName(_options.ReceiverName),
        PinEnabled = _options.RequirePin ? 1 : 0,
        MatchMonitor = _options.MatchMonitorResolution ? 1 : 0,
        CustomWidth = _options.Width,
        CustomHeight = _options.Height,
        Quality = (int)_options.Quality,
        ScreenCast = _options.CleanFeed ? 1 : 0,
        ScreenCastCrop = _options.CleanFeedCrop ? 1 : 0,
        LocalVolume = _muted ? 0 : _volume,
    };

    private static byte[] EncodeReceiverName(string name)
    {
        byte[] buffer = new byte[256];
        int length = StrictUtf8.GetBytes(name, 0, name.Length, buffer, 0);
        if (length > AirPlayOptions.MaxReceiverNameBytes)
        {
            throw new ArgumentException("ReceiverName is longer than 50 UTF-8 bytes.", nameof(name));
        }
        buffer[length] = 0;
        return buffer;
    }

    // -------------------------------------------------- remote control / extras

    public void SendRemoteCommand(AirPlayRemoteCommand command)
    {
        string text = command switch
        {
            AirPlayRemoteCommand.PlayPause => "playpause",
            AirPlayRemoteCommand.Next => "nextitem",
            AirPlayRemoteCommand.Previous => "previtem",
            AirPlayRemoteCommand.VolumeUp => "volumeup",
            AirPlayRemoteCommand.VolumeDown => "volumedown",
            _ => throw new ArgumentOutOfRangeException(nameof(command)),
        };

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                // Queued by the native core on a worker thread; only useful when
                // Stats.RemoteControlAvailable is true.
                ap_remote_command(text);
            }
        }
    }

    /// <summary>Ends the current sender session (the receiver keeps advertising).</summary>
    public void Disconnect()
    {
        lock (_gate)
        {
            if (_disposed || !_started) return;
            ap_disconnect();
        }
    }

    /// <summary>Asks the native core to restart its receiver / Bonjour registration now.</summary>
    public void RestartReceiver()
    {
        lock (_gate)
        {
            if (_disposed || !_started) return;
            ap_restart_receiver();
        }
    }

    /// <summary>Rotates the (hidden or visible) video by 90 degrees; returns the new angle.</summary>
    public int RotateVideo()
    {
        lock (_gate)
        {
            if (_disposed || !_started) return 0;
            return ap_rotate();
        }
    }

    public void ResetView()
    {
        lock (_gate)
        {
            if (_disposed || !_started) return;
            ap_reset_view();
        }
    }

    /// <summary>Excludes the receiver's window from supported screen-capture APIs (WDA_EXCLUDEFROMCAPTURE).</summary>
    public void SetCapturePrivacy(bool enabled)
    {
        lock (_gate)
        {
            if (_disposed || !_started) return;
            ap_set_capture_privacy(enabled ? 1 : 0);
        }
    }

    /// <summary>Answers a PinRequested event. Returns true if the PIN request was still pending.</summary>
    public bool AnswerPin(int generation, bool allow)
    {
        lock (_gate)
        {
            if (_disposed || !_started) return false;
            return ap_pin_answer(generation, allow ? 1 : 0) != 0;
        }
    }

    /// <summary>Withdraws a pending PIN prompt (e.g. the user closed the dialog).</summary>
    public void DismissPin(int generation)
    {
        lock (_gate)
        {
            if (_disposed || !_started) return;
            ap_pin_dismiss(generation);
        }
    }

    /// <summary>
    /// Enables AirPlayCore's native debug log (up to 30 history values etc.) when commandLine
    /// contains "--debug". Returns the log path, or null if logging could not be enabled.
    /// Call before <see cref="Start"/>.
    /// </summary>
    public static string? EnableDebugLogging(string commandLine = "--debug", int maxPathBytes = 1024)
    {
        if (maxPathBytes < 2) throw new ArgumentOutOfRangeException(nameof(maxPathBytes));
        byte[] buffer = new byte[maxPathBytes];
        if (ap_debug_start(commandLine ?? "", buffer, buffer.Length) == 0) return null;
        int length = Array.IndexOf(buffer, (byte)0);
        if (length < 0) length = buffer.Length;
        return Encoding.UTF8.GetString(buffer, 0, length);
    }

    // ------------------------------------------------------------ native events

    private void Raise(Action action)
    {
        if (_eventDispatcher is { } dispatcher)
        {
            try
            {
                dispatcher(action);
                return;
            }
            catch
            {
                // A broken dispatcher must not kill a native callback or a timer thread.
                // Fall through and raise inline instead.
            }
        }
        action();
    }

    private static string ReadUtf8(nint pointer) =>
        pointer == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(pointer) ?? "";

    private void OnConnectionChangedNative(int connected, nint deviceName)
    {
        try
        {
            if (_disposed) return;
            bool isConnected = connected != 0;
            string name = isConnected ? ReadUtf8(deviceName) : "";
            _connected = isConnected;
            _connectedDevice = name;
            _senderPaused = false;
            if (!isConnected)
            {
                _track = AirPlayTrack.Empty;
                _coverArt = null;
            }
            var args = new AirPlayConnectionChangedEventArgs(isConnected, name);
            Raise(() => ConnectionChanged?.Invoke(this, args));
        }
        catch
        {
            // Never let a managed exception unwind into native code.
        }
    }

    private void OnVideoSizeChangedNative(int width, int height)
    {
        try
        {
            if (_disposed) return;
            var args = new AirPlayVideoSizeChangedEventArgs(width, height);
            Raise(() => VideoSizeChanged?.Invoke(this, args));
        }
        catch { }
    }

    private void OnPinRequestNative(int generation, nint remoteAddress, nint pin)
    {
        try
        {
            if (_disposed) return;
            var args = new AirPlayPinRequestedEventArgs(generation, ReadUtf8(remoteAddress), ReadUtf8(pin));
            Raise(() => PinRequested?.Invoke(this, args));
        }
        catch { }
    }

    private void OnPinClosedNative(int generation)
    {
        try
        {
            if (_disposed) return;
            var args = new AirPlayPinClosedEventArgs(generation);
            Raise(() => PinClosed?.Invoke(this, args));
        }
        catch { }
    }

    private void OnKeyDownNative(int virtualKey, int modifiers)
    {
        try
        {
            if (_disposed) return;
            var args = new AirPlayKeyDownEventArgs(virtualKey, modifiers);
            Raise(() => KeyDown?.Invoke(this, args));
        }
        catch { }
    }

    private void OnDoubleClickNative()
    {
        try
        {
            if (_disposed) return;
            Raise(() => DoubleClicked?.Invoke(this, EventArgs.Empty));
        }
        catch { }
    }

    private void OnTrackInfoChangedNative(nint title, nint artist, nint album)
    {
        try
        {
            if (_disposed) return;
            var track = new AirPlayTrack(ReadUtf8(title), ReadUtf8(artist), ReadUtf8(album));
            _track = track;
            var args = new AirPlayTrackChangedEventArgs(track);
            Raise(() => TrackChanged?.Invoke(this, args));
        }
        catch { }
    }

    private void OnCoverArtChangedNative(nint data, int size)
    {
        try
        {
            if (_disposed) return;
            if (size <= 0 || data == IntPtr.Zero)
            {
                _coverArt = null;
                var cleared = new AirPlayCoverArtChangedEventArgs(null);
                Raise(() => CoverArtChanged?.Invoke(this, cleared));
                return;
            }
            if (size > CoverArtMaxBytes) return; // ignore oversized input

            byte[] image = new byte[size];
            Marshal.Copy(data, image, 0, size);
            _coverArt = image;
            var args = new AirPlayCoverArtChangedEventArgs(image);
            Raise(() => CoverArtChanged?.Invoke(this, args));
        }
        catch { }
    }

    private void OnSenderPausedChangedNative(int paused)
    {
        try
        {
            if (_disposed) return;
            _senderPaused = paused != 0;
            var args = new AirPlaySenderPausedChangedEventArgs(paused != 0);
            Raise(() => SenderPausedChanged?.Invoke(this, args));
        }
        catch { }
    }

    private void EnsureCallbacksLocked()
    {
        if (_nativeCallbacks.ConnectionChanged != IntPtr.Zero) return;

        _connectionChanged = OnConnectionChangedNative;
        _videoSizeChanged = OnVideoSizeChangedNative;
        _pinRequest = OnPinRequestNative;
        _pinClosed = OnPinClosedNative;
        _keyDown = OnKeyDownNative;
        _doubleClick = OnDoubleClickNative;
        _trackInfoChanged = OnTrackInfoChangedNative;
        _coverArtChanged = OnCoverArtChangedNative;
        _senderPausedChanged = OnSenderPausedChangedNative;

        _nativeCallbacks = new ApCallbacks
        {
            ConnectionChanged = Marshal.GetFunctionPointerForDelegate(_connectionChanged),
            VideoSizeChanged = Marshal.GetFunctionPointerForDelegate(_videoSizeChanged),
            PinRequest = Marshal.GetFunctionPointerForDelegate(_pinRequest),
            PinClosed = Marshal.GetFunctionPointerForDelegate(_pinClosed),
            KeyDown = Marshal.GetFunctionPointerForDelegate(_keyDown),
            DoubleClick = Marshal.GetFunctionPointerForDelegate(_doubleClick),
            TrackInfoChanged = Marshal.GetFunctionPointerForDelegate(_trackInfoChanged),
            CoverArtChanged = Marshal.GetFunctionPointerForDelegate(_coverArtChanged),
            SenderPausedChanged = Marshal.GetFunctionPointerForDelegate(_senderPausedChanged),
        };
    }

    // ----------------------------------------------------------- native structs

    // Mirrors AirPlayCore.h (v1.4.0). Keep field order and types identical.
    [StructLayout(LayoutKind.Sequential)]
    private struct ApConfig
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public byte[] DeviceName;
        public int PinEnabled;
        public int MatchMonitor;
        public int CustomWidth;
        public int CustomHeight;
        public int Quality;
        public int ScreenCast;
        public int ScreenCastCrop;
        public int LocalVolume;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ApCallbacks
    {
        public nint ConnectionChanged;
        public nint VideoSizeChanged;
        public nint PinRequest;
        public nint PinClosed;
        public nint KeyDown;
        public nint DoubleClick;
        public nint TrackInfoChanged;
        public nint CoverArtChanged;
        public nint SenderPausedChanged;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct ApStats
    {
        public ulong TotalFrames;
        public ulong DroppedFrames;
        public ulong TotalBytes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HistorySize)] public float[] SourceFpsHistory;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HistorySize)] public float[] DisplayFpsHistory;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HistorySize)] public float[] FrameTimeHistory;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HistorySize)] public float[] LatencyHistory;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HistorySize)] public float[] BitrateHistory;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HistorySize)] public float[] AudioQueueHistory;
        public int HistoryIndex;
        public float SourceFps;
        public float DisplayFps;
        public float FrameTimeMs;
        public float LatencyMs;
        public float BitrateMbps;
        public float TargetFps;
        public int VideoWidth;
        public int VideoHeight;
        public int AudioUnderruns;
        public int AudioDropped;
        public int AudioQueueSize;
        public float ConnectionSeconds;
        public float Zoom;
        public int Rotation;
        public int CleanFeedReady;
        public int ServerState;
        public float SenderVolume;
        public float InputLevel;
        public int AudioStreamRate;
        public int AudioDeviceRate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Renderer;
        public int RemoteControl;
        public int ServerError;
    }

    private static AirPlayStats ConvertStats(in ApStats s)
    {
        string renderer = "";
        if (s.Renderer is { Length: > 0 })
        {
            int length = Array.IndexOf(s.Renderer, (byte)0);
            if (length < 0) length = s.Renderer.Length;
            renderer = Encoding.UTF8.GetString(s.Renderer, 0, length);
        }

        return new AirPlayStats
        {
            ServerState = s.ServerState,
            ServerError = (AirPlayServerError)s.ServerError,
            Renderer = renderer,
            VideoWidth = s.VideoWidth,
            VideoHeight = s.VideoHeight,
            SourceFps = s.SourceFps,
            DisplayFps = s.DisplayFps,
            FrameTimeMs = s.FrameTimeMs,
            LatencyMs = s.LatencyMs,
            BitrateMbps = s.BitrateMbps,
            TargetFps = s.TargetFps,
            TotalFrames = s.TotalFrames,
            DroppedFrames = s.DroppedFrames,
            TotalBytes = s.TotalBytes,
            AudioUnderruns = s.AudioUnderruns,
            AudioDropped = s.AudioDropped,
            AudioQueueSize = s.AudioQueueSize,
            ConnectionSeconds = s.ConnectionSeconds,
            SenderVolume = s.SenderVolume,
            InputLevel = s.InputLevel,
            AudioStreamRate = s.AudioStreamRate,
            AudioDeviceRate = s.AudioDeviceRate,
            RemoteControlAvailable = s.RemoteControl != 0,
            Rotation = s.Rotation,
            Zoom = s.Zoom,
            CleanFeedReady = s.CleanFeedReady != 0,
            HistoryIndex = s.HistoryIndex,
        };
    }

    // ----------------------------------------------------------- native imports

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ConnectionChangedNative(int connected, nint deviceName);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void VideoSizeChangedNative(int width, int height);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void PinRequestNative(int generation, nint remoteAddress, nint pin);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void PinClosedNative(int generation);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void KeyDownNative(int virtualKey, int modifiers);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void DoubleClickNative();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void TrackInfoChangedNative(nint title, nint artist, nint album);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void CoverArtChangedNative(nint data, int size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SenderPausedChangedNative(int paused);

    private const CallingConvention Cdecl = CallingConvention.Cdecl;

    [DllImport(CoreDll, EntryPoint = "ap_debug_start", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern int ap_debug_start(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string commandLine,
        [Out] byte[] pathOut, int pathOutSize);

    [DllImport(CoreDll, EntryPoint = "ap_check_bonjour", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern int ap_check_bonjour(out uint error);

    [DllImport(CoreDll, EntryPoint = "ap_is_receiver_name_valid", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern int ap_is_receiver_name_valid([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(CoreDll, EntryPoint = "ap_start", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern int ap_start(nint topLevel, ref ApCallbacks callbacks, ref ApConfig config);

    [DllImport(CoreDll, EntryPoint = "ap_get_view", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern nint ap_get_view();

    [DllImport(CoreDll, EntryPoint = "ap_set_config", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern void ap_set_config(ref ApConfig config);

    [DllImport(CoreDll, EntryPoint = "ap_rotate", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern int ap_rotate();

    [DllImport(CoreDll, EntryPoint = "ap_reset_view", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern void ap_reset_view();

    [DllImport(CoreDll, EntryPoint = "ap_restart_receiver", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern void ap_restart_receiver();

    [DllImport(CoreDll, EntryPoint = "ap_disconnect", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern void ap_disconnect();

    [DllImport(CoreDll, EntryPoint = "ap_remote_command", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern void ap_remote_command([MarshalAs(UnmanagedType.LPUTF8Str)] string command);

    [DllImport(CoreDll, EntryPoint = "ap_set_capture_privacy", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern void ap_set_capture_privacy(int enabled);

    [DllImport(CoreDll, EntryPoint = "ap_get_stats", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern void ap_get_stats(out ApStats stats);

    [DllImport(CoreDll, EntryPoint = "ap_pin_answer", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern int ap_pin_answer(int generation, int allow);

    [DllImport(CoreDll, EntryPoint = "ap_pin_dismiss", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern void ap_pin_dismiss(int generation);

    [DllImport(CoreDll, EntryPoint = "ap_stop", CallingConvention = Cdecl, ExactSpelling = true)]
    private static extern void ap_stop();
}
