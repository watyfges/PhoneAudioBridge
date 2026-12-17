using Microsoft.UI.Dispatching;
using PhoneAudioBridge.Models;

namespace PhoneAudioBridge.Services;

/// <summary>
/// Single application state holder between the WinUI pages and the two audio
/// engines. Engine integration lives in AppController.Engines.cs; this file
/// keeps the UI-facing state transitions deterministic.
/// </summary>
public sealed partial class AppController
{
    private readonly SettingsStore _store;
    private readonly AppSettings _settings;
    private DispatcherQueue? _dispatcher;
    private Timer? _saveTimer;
    private readonly object _saveGate = new();

    private bool _initialized;
    private bool _shuttingDown;

    // ---- Wired state -----------------------------------------------------
    private bool _wiredAvailable = true;
    private bool _wiredListening;
    private bool _wiredBusy;
    private bool _driverReady = true;
    private bool _driverCheckSucceeded = true;
    private string _wiredEngineDetail = "正在准备 QuickTime 音频核心…";
    private IReadOnlyList<WiredDevice> _devices = Array.Empty<WiredDevice>();
    private string? _selectedUdid;
    private string? _wiredError;
    private DateTimeOffset? _wiredStartedAt;

    // ---- Wireless state --------------------------------------------------
    private bool _wirelessAvailable = true;
    private bool _wirelessEnabled;
    private bool _wirelessBusy;
    private bool _wirelessConnected;
    private bool _bonjourInstalled = true;
    private bool _bonjourRunning = true;
    private string _airPlayEngineDetail = "正在准备 AirPlay 接收核心…";
    private string? _wirelessClientName;
    private string? _trackTitle;
    private string? _trackArtist;
    private string? _wirelessError;

    // ---- Driver / Bonjour diagnostics -----------------------------------
    private DriverState _driver = new(true, false, "驱动状态待检测。", "检测中", false);

    public AppController()
    {
        _store = new SettingsStore();
        _settings = _store.Load();
        _settings.Sanitize();
    }

    public event EventHandler? StateChanged;

    public SettingsStore Store => _store;
    public AppSettings Settings => _settings;
    public bool IsInitialized => _initialized;

    public WiredViewState WiredState => new(
        _wiredAvailable,
        _wiredListening,
        _wiredBusy,
        _driverReady,
        _driverCheckSucceeded,
        _devices,
        _selectedUdid,
        _wiredError,
        _wiredStartedAt,
        _wiredEngineDetail);

    public WirelessViewState WirelessState => new(
        _wirelessAvailable,
        _wirelessEnabled,
        _wirelessBusy,
        _wirelessConnected,
        _wirelessClientName,
        _trackTitle,
        _trackArtist,
        _wirelessError,
        _settings.ReceiverName,
        _airPlayEngineDetail);

    public ActiveMode ActiveMode =>
        _wiredListening ? ActiveMode.Wired :
        _wirelessEnabled ? ActiveMode.Wireless :
        ActiveMode.None;

    public ComponentState Components => new(
        _wiredAvailable,
        _wiredEngineDetail,
        _wirelessAvailable,
        _airPlayEngineDetail,
        _bonjourInstalled,
        _bonjourRunning,
        BonjourDetail,
        _driver);

    private string BonjourDetail
    {
        get
        {
            if (!_bonjourInstalled)
            {
                return "未检测到 Apple Bonjour。无线模式需要它来进行局域网发现。";
            }

            return _bonjourRunning
                ? "Apple Bonjour 服务正在运行，可供 iPhone 发现本机。"
                : "Apple Bonjour 已安装但服务未运行；开启无线接收时声桥会尝试启动它。";
        }
    }

    public async Task InitializeAsync(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        await InitializeEnginesAsync();
        _initialized = true;
        RaiseStateChanged();
    }

    public async Task RefreshDevicesAsync()
    {
        if (_wiredBusy || _wiredListening)
        {
            return;
        }

        _wiredError = null;
        await RefreshWiredDevicesCoreAsync();
        RaiseStateChanged();
    }

    public void SelectDevice(string? udid)
    {
        if (string.Equals(_selectedUdid, udid, StringComparison.Ordinal))
        {
            return;
        }

        _selectedUdid = udid;
        RaiseStateChanged();
    }

    public async Task ToggleWiredAsync()
    {
        if (_wiredBusy)
        {
            return;
        }

        if (_wiredListening)
        {
            await StopWiredCoreAsync();
        }
        else
        {
            var udid = _selectedUdid;
            if (string.IsNullOrWhiteSpace(udid))
            {
                _wiredError = "请先连接并选择一台 iPhone。";
                RaiseStateChanged();
                return;
            }

            await StartWiredCoreAsync(udid);
        }

        RaiseStateChanged();
    }

    public void SetWiredVolume(double value)
    {
        _settings.WiredVolume = Math.Clamp(value, 0, 100);
        ApplyWiredVolumeToEngine();
        ScheduleSave();
        RaiseStateChanged();
    }

    public void ToggleWiredMute()
    {
        _settings.WiredMuted = !_settings.WiredMuted;
        ApplyWiredVolumeToEngine();
        ScheduleSave();
        RaiseStateChanged();
    }

    public async Task SetWirelessEnabledAsync(bool enabled)
    {
        if (_wirelessBusy || _wirelessEnabled == enabled)
        {
            RaiseStateChanged();
            return;
        }

        await SetWirelessEnabledCoreAsync(enabled);
        RaiseStateChanged();
    }

    public bool ApplyReceiverName(string value)
    {
        if (!AppSettings.IsValidReceiverName(value))
        {
            return false;
        }

        var normalized = AppSettings.NormalizeReceiverName(value);
        if (string.Equals(_settings.ReceiverName, normalized, StringComparison.Ordinal))
        {
            return true;
        }

        _settings.ReceiverName = normalized;
        ApplyReceiverNameToEngine();
        ScheduleSave();
        RaiseStateChanged();
        return true;
    }

    public void SetWirelessVolume(double value)
    {
        _settings.WirelessVolume = Math.Clamp(value, 0, 100);
        ApplyWirelessVolumeToEngine();
        ScheduleSave();
        RaiseStateChanged();
    }

    public void ToggleWirelessMute()
    {
        _settings.WirelessMuted = !_settings.WirelessMuted;
        ApplyWirelessVolumeToEngine();
        ScheduleSave();
        RaiseStateChanged();
    }

    public async Task<ComponentState> RecheckComponentsAsync()
    {
        _wiredError = null;
        _wirelessError = null;
        await RecheckComponentsCoreAsync();
        RaiseStateChanged();
        return Components;
    }

    public void LaunchDriverHelper()
    {
        LaunchDriverHelperCore();
    }

    public async Task<bool> TryEnsureBonjourAsync()
    {
        var result = await EnsureBonjourCoreAsync();
        RaiseStateChanged();
        return result;
    }

    public void Shutdown()
    {
        if (_shuttingDown)
        {
            return;
        }

        _shuttingDown = true;
        SaveImmediately();
        ShutdownEngines();
        _saveTimer?.Dispose();
        _saveTimer = null;
    }

    public string FormatWiredElapsed()
    {
        if (!_wiredListening || _wiredStartedAt is null)
        {
            return "00:00";
        }

        return FormatDuration(DateTimeOffset.Now - _wiredStartedAt.Value);
    }

    public static string FormatDuration(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        return elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : $"{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }

    private void ScheduleSave()
    {
        _saveTimer ??= new Timer(_ => SaveImmediately(), null, Timeout.Infinite, Timeout.Infinite);
        _saveTimer.Change(450, Timeout.Infinite);
    }

    private void SaveImmediately()
    {
        lock (_saveGate)
        {
            _store.TrySave(_settings);
        }
    }

    private void RaiseStateChanged()
    {
        if (_dispatcher is null)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (_dispatcher.HasThreadAccess)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            _dispatcher.TryEnqueue(() => StateChanged?.Invoke(this, EventArgs.Empty));
        }
    }
}
