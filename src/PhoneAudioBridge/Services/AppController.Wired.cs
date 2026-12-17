using System.ComponentModel;
using System.Diagnostics;
using PhoneAudioBridge.Models;
using PhoneAudioBridge.Wired;
using WiredCaptureState = PhoneAudioBridge.Wired.WiredState;

namespace PhoneAudioBridge.Services;

public sealed partial class AppController
{
    private WiredEngine? _wiredEngine;
    private bool _wiredInitialized;
    private WiredStatus? _wiredStatus;
    private bool _wiredRefreshing;

    private const string DefaultWiredError = "无法开始有线采集。请确认数据线已连接、iPhone 已解锁并信任此电脑。";

    // ------------------------------------------------------------------ init

    private void InitializeWiredEngine()
    {
        try
        {
            var logDirectory = Path.Combine(_store.DataDirectory, "logs");
            Directory.CreateDirectory(logDirectory);
            var wiredLogPath = Path.Combine(logDirectory, "wired.log");
            try
            {
                // The upstream core logs each device poll. Rotate at startup so
                // the portable folder stays small without touching a live log.
                var existing = new FileInfo(wiredLogPath);
                if (existing.Exists && existing.Length > 1024 * 1024)
                {
                    existing.Delete();
                }
            }
            catch
            {
                // Log rotation is opportunistic only.
            }

            _wiredEngine = new WiredEngine(wiredLogPath);
            _wiredEngine.StatusChanged += OnWiredStatusChanged;
            _wiredEngine.Initialize();
            _wiredInitialized = true;

            ApplyWiredVolumeToEngine();
            var apiVersion = WiredEngine.GetNativeApiVersion();
            _wiredAvailable = true;
            _wiredEngineDetail = $"QuickTime 有线音频核心已就绪（仅采集声音，不解码视频；接口 v{apiVersion}）。";
        }
        catch (Exception exception)
        {
            _wiredAvailable = false;
            _wiredEngineDetail = "有线采集引擎不可用：" + RootMessage(exception);
            _wiredInitialized = false;
            _driverReady = false;
            _driverCheckSucceeded = false;
            _driver = new DriverState(false, false, "USB 驱动状态检测不可用。", "未检测", false);
            _store.TryWriteErrorLog("Initialize wired engine", exception);

            try
            {
                if (_wiredEngine is not null)
                {
                    _wiredEngine.StatusChanged -= OnWiredStatusChanged;
                    _wiredEngine.Dispose();
                }
            }
            catch
            {
                // Best effort cleanup after a failed init.
            }

            _wiredEngine = null;
        }
    }

    // ------------------------------------------------------------- device list

    private async Task RefreshWiredDevicesCoreAsync(bool refreshMetadata = true, bool clearError = true)
    {
        if (_wiredRefreshing || _shuttingDown)
        {
            return;
        }

        if (_wiredEngine is null || !_wiredInitialized)
        {
            UpdateDriverStateFromInspection(null, null);
            return;
        }

        _wiredRefreshing = true;
        try
        {
            if (clearError)
            {
                _wiredError = null;
            }

            IReadOnlyList<PhoneAudioBridge.Wired.WiredDevice> nativeDevices;
            try
            {
                nativeDevices = await Task.Run(() => _wiredEngine.EnumerateDevices(refreshMetadata));
            }
            catch (Exception exception)
            {
                _store.TryWriteErrorLog("Enumerate wired devices", exception);
                if (clearError)
                {
                    _wiredError = "无法读取 USB 设备列表：" + RootMessage(exception);
                }

                // A refresh can race a QuickTime configuration switch. Never
                // re-probe the driver while capture is active: the device is
                // intentionally not in its normal Apple configuration then.
                if (!_wiredListening && !_wiredBusy)
                {
                    await UpdateDriverStateFromInspectionAsync(null, null);
                }
                return;
            }

            var mapped = nativeDevices
                .Where(d => d.UsbConnected && !string.IsNullOrWhiteSpace(d.Udid))
                .Select(d => new PhoneAudioBridge.Models.WiredDevice(
                    d.Udid,
                    string.IsNullOrWhiteSpace(d.Name) ? "iPhone" : d.Name.Trim(),
                    d.ProductType,
                    d.OsVersion,
                    d.UsbConnected,
                    string.IsNullOrWhiteSpace(d.Status) ? string.Empty : d.Status.Trim()))
                .GroupBy(d => d.Udid, StringComparer.Ordinal)
                .Select(g => g.First())
                .OrderByDescending(d => d.Ready)
                .ThenBy(d => d.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _devices = mapped;
            if (_selectedUdid is null || mapped.All(d => !string.Equals(d.Udid, _selectedUdid, StringComparison.Ordinal)))
            {
                _selectedUdid = mapped.FirstOrDefault()?.Udid;
            }

            await UpdateDriverStateFromInspectionAsync(mapped);
        }
        finally
        {
            _wiredRefreshing = false;
        }
    }

    /// <summary>Called by the wired page every couple of seconds; does not disturb an active session or clear errors.</summary>
    public async Task RefreshDevicesSilentlyAsync()
    {
        if (_wiredBusy || _wiredListening || _wiredRefreshing || _shuttingDown || !_wiredAvailable)
        {
            return;
        }

        await RefreshWiredDevicesCoreAsync(refreshMetadata: false, clearError: false);
        RaiseStateChanged();
    }

    private void UpdateDriverStateFromInspection(IReadOnlyList<PhoneAudioBridge.Models.WiredDevice>? devices, WiredEnvironment? environment)
    {
        _ = UpdateDriverStateFromInspectionAsync(devices ?? _devices, environment);
    }

    private async Task UpdateDriverStateFromInspectionAsync(
        IReadOnlyList<PhoneAudioBridge.Models.WiredDevice>? devices = null,
        WiredEnvironment? environment = null)
    {
        devices ??= _devices;
        WiredDriverInspection inspection;
        try
        {
            inspection = WiredDriverInspector.Inspect();
        }
        catch (Exception exception)
        {
            _driverCheckSucceeded = false;
            _driverReady = false;
            _driver = new DriverState(false, false, "USB 驱动状态检测失败：" + RootMessage(exception), "未检测", false);
            return;
        }

        // While a capture is running (or switching into QuickTime mode), the
        // per-device libusb0 probe is meaningless: the iPhone is deliberately
        // in configuration 5, not its normal Apple configuration. Re-probing
        // there made the UI claim "needs driver" during a perfectly healthy
        // listening session. Trust the registry binding and the active state.
        if (_wiredListening || _wiredBusy)
        {
            var bound = inspection.HasBoundFilter || _driver.IsInstalled;
            _driverCheckSucceeded = inspection.QuerySucceeded;
            _driverReady = bound;
            _driver = new DriverState(
                bound,
                inspection.InstallerAvailable,
                bound
                    ? "libusb0 过滤驱动已绑定到当前 iPhone，正在聆听；聆听期间不重新探测 USB 配置。"
                    : "正在切换 USB 配置，暂不重新探测驱动状态。",
                bound ? "已安装" : _driver.ShortLabel,
                inspection.QuerySucceeded,
                inspection.HasBoundFilter);
            return;
        }

        WiredEnvironment? env = environment;
        if (env is null && _wiredEngine is not null && _wiredInitialized)
        {
            try
            {
                var engine = _wiredEngine;
                env = await Task.Run(() => engine.GetEnvironment());
            }
            catch (Exception exception)
            {
                _store.TryWriteErrorLog("Read wired environment", exception);
            }
        }

        var hasDevices = devices.Count > 0;
        var deviceAvailable = false;
        if (hasDevices && _wiredEngine is not null && _wiredInitialized)
        {
            var probe = devices.FirstOrDefault(d => string.Equals(d.Udid, _selectedUdid, StringComparison.Ordinal))
                ?? devices[0];
            try
            {
                var engine = _wiredEngine;
                deviceAvailable = await Task.Run(() => engine.IsLibusb0DeviceAvailable(probe.Udid));
            }
            catch (Exception exception)
            {
                _store.TryWriteErrorLog("Probe libusb0 device", exception);
            }
        }

        var runtimeService = inspection.RuntimeServiceInstalled;
        var boundFilter = inspection.HasBoundFilter;
        var installed = hasDevices ? deviceAvailable : boundFilter;
        var ready = hasDevices ? deviceAvailable : boundFilter;
        var detail = BuildDriverDetail(hasDevices, deviceAvailable, boundFilter, runtimeService, inspection.InstallerAvailable);

        if (env is null)
        {
            _driverCheckSucceeded = false;
            _driverReady = false;
            _driver = new DriverState(false, inspection.InstallerAvailable, "USB 驱动状态检测失败，请点击“重新检测”。", "未检测", false);
            return;
        }

        _driverCheckSucceeded = inspection.QuerySucceeded;
        _driverReady = ready && inspection.QuerySucceeded;
        var shortLabel = installed
            ? "已安装"
            : hasDevices
                ? "待安装"
                : runtimeService
                    ? "待连接"
                    : "未安装";
        _driver = new DriverState(
            installed && inspection.QuerySucceeded,
            inspection.InstallerAvailable,
            detail,
            shortLabel,
            inspection.QuerySucceeded,
            inspection.HasBoundFilter);
    }

    private static string BuildDriverDetail(
        bool hasDevices,
        bool deviceAvailable,
        bool boundFilter,
        bool runtimeService,
        bool installerAvailable)
    {
        string detail;
        if (hasDevices)
        {
            if (deviceAvailable)
            {
                detail = "libusb0 过滤驱动已绑定到当前 iPhone，可以开始聆听。";
            }
            else if (boundFilter)
            {
                detail = "当前 iPhone 尚未绑定 libusb0 过滤驱动。点击“安装”按提示完成，然后重新插拔数据线。";
            }
            else if (runtimeService)
            {
                detail = "检测到 libusb0 运行库，但还没有绑定到当前 iPhone。点击“安装”完成绑定，然后重新插拔数据线。";
            }
            else
            {
                detail = "尚未安装 libusb0 过滤驱动。点击“安装”按提示完成，然后重新插拔数据线。";
            }
        }
        else if (boundFilter)
        {
            detail = "libusb0 过滤驱动已安装。连接 iPhone 后即可使用有线模式。";
        }
        else if (runtimeService)
        {
            detail = "检测到 libusb0 运行库，但还没有绑定到 iPhone。连接 iPhone 后点击“安装驱动”完成绑定。";
        }
        else
        {
            detail = "尚未安装 libusb0 过滤驱动。连接 iPhone 后点击“安装驱动”，按提示完成一次安装。";
        }

        if (!installerAvailable)
        {
            detail += " 未找到随包附带的驱动安装脚本（driver\\Install-WiredAudioFilter.ps1）。";
        }

        return detail;
    }

    // ------------------------------------------------------------------ output

    private void OnWiredStatusChanged(object? sender, WiredStatusChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _wiredEngine) || _shuttingDown)
        {
            return;
        }

        _wiredStatus = e.Status;
        if (_wiredBusy)
        {
            return;
        }

        var status = e.Status;
        DispatchAirPlayEvent(() => ApplyWiredStatusFromEvent(status));
    }

    private void ApplyWiredStatusFromEvent(WiredStatus status)
    {
        if (_shuttingDown || _wiredBusy)
        {
            return;
        }

        if (status.State == WiredCaptureState.Streaming)
        {
            if (!_wiredListening)
            {
                _wiredListening = true;
                _wiredStartedAt ??= DateTimeOffset.Now;
                _wiredError = null;
                RaiseStateChanged();
            }
        }
        else if (status.State == WiredCaptureState.Error)
        {
            var wasActive = _wiredListening || _wiredError is null;
            _wiredListening = false;
            _wiredStartedAt = null;
            _wiredError = FriendlyWiredError(status);
            _store.TryWriteErrorLog("Wired capture fault", new InvalidOperationException(status.ErrorSummary));
            if (wasActive)
            {
                RaiseStateChanged();
            }

            _ = StopWiredQuietlyAsync();
        }
        else if (status.State is WiredCaptureState.Stopped or WiredCaptureState.Idle && _wiredListening)
        {
            _wiredListening = false;
            _wiredStartedAt = null;
            _wiredError = null;
            RaiseStateChanged();
        }
    }

    private void ApplyWiredVolumeToEngine()
    {
        try
        {
            if (_wiredEngine is not null && _wiredInitialized)
            {
                _wiredEngine.Volume = (float)Math.Clamp(_settings.WiredVolume / 100.0, 0.0, 1.0);
                _wiredEngine.Muted = _settings.WiredMuted;
            }
        }
        catch (Exception exception)
        {
            _store.TryWriteErrorLog("Apply wired volume", exception);
        }
    }

    // -------------------------------------------------------------- start/stop

    private async Task StartWiredCoreAsync(string udid)
    {
        _wiredBusy = true;
        _wiredError = null;
        _wiredListening = false;
        _wiredStartedAt = null;
        RaiseStateChanged();

        try
        {
            if (_wirelessBusy)
            {
                _wiredError = "无线模式正在切换中，请稍候再开始有线聆听。";
                return;
            }

            if (_wirelessEnabled)
            {
                await DisableAirPlayAsync();
            }

            if (_wiredEngine is null || !_wiredInitialized)
            {
                _wiredError = "有线采集引擎不可用。请检查程序目录中的 WiredAudioEngine.dll 与 libusb-1.0.dll 是否完整。";
                return;
            }

            if (_driverCheckSucceeded && !_driverReady && !_driver.IsInstalled)
            {
                _wiredError = "还没有为 iPhone 安装并绑定 USB 过滤驱动。请先点击“安装驱动”，完成后重新插拔数据线再试。";
                return;
            }

            var engine = _wiredEngine;

            try
            {
                await Task.Run(() => engine.Start(udid));
            }
            catch (WiredException exception)
            {
                _wiredError = FriendlyWiredStartException(exception);
                _store.TryWriteErrorLog("Start wired capture", exception);
                await StopWiredQuietlyAsync();
                return;
            }
            catch (Exception exception)
            {
                _wiredError = "无法开始有线采集：" + RootMessage(exception);
                _store.TryWriteErrorLog("Start wired capture", exception);
                await StopWiredQuietlyAsync();
                return;
            }

            // Start() has launched the native worker. Wait for audio packets
            // to actually flow before claiming success or enabling controls.
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(16);
            WiredStatus? last = null;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(140);
                try
                {
                    last = await Task.Run(() => engine.GetStatus());
                    _wiredStatus = last;
                }
                catch (Exception exception)
                {
                    _wiredError = "读取有线采集状态失败：" + RootMessage(exception);
                    _store.TryWriteErrorLog("Read wired status", exception);
                    await StopWiredQuietlyAsync();
                    return;
                }

                if (last.State == WiredCaptureState.Streaming)
                {
                    _wiredListening = true;
                    _wiredStartedAt = DateTimeOffset.Now;
                    _wiredError = null;
                    return;
                }

                if (last.State == WiredCaptureState.Error)
                {
                    _wiredError = FriendlyWiredError(last);
                    _store.TryWriteErrorLog("Wired capture fault while starting", new InvalidOperationException(last.ErrorSummary));
                    await StopWiredQuietlyAsync();
                    return;
                }
            }

            _wiredError = "iPhone 没有回应 QuickTime 握手，等待音频流超时。请先解锁 iPhone 并保持屏幕常亮，重新插拔数据线；仍不行时重启 iPhone（重启后若出现“信任”请重新确认）再试。";
            await StopWiredQuietlyAsync();
        }
        catch (Exception exception)
        {
            _wiredError = "启动有线聆听时出错：" + RootMessage(exception);
            _store.TryWriteErrorLog("Start wired capture (outer)", exception);
            await StopWiredQuietlyAsync();
        }
        finally
        {
            _wiredBusy = false;
            RaiseStateChanged();
        }
    }

    private async Task StopWiredCoreAsync()
    {
        _wiredBusy = true;
        _wiredError = null;
        RaiseStateChanged();
        try
        {
            if (_wiredEngine is not null && _wiredInitialized)
            {
                var engine = _wiredEngine;
                WiredStopResult? result = null;
                try
                {
                    result = await Task.Run(() => engine.Stop());
                }
                catch (Exception exception)
                {
                    _store.TryWriteErrorLog("Stop wired capture", exception);
                    _wiredError = "停止有线聆听时出错：" + RootMessage(exception);
                }

                if (result is not null && !result.Success)
                {
                    _store.TryWriteErrorLog(
                        "Stop wired capture returned a warning",
                        new InvalidOperationException($"{result.Description} Native: {result.NativeMessage}"));
                    if (result.Code == -11)
                    {
                        _wiredError = "停止采集时未能恢复 iPhone 的 USB 配置，请重新插拔数据线后再试。";
                    }
                }
            }
        }
        finally
        {
            _wiredListening = false;
            _wiredStartedAt = null;
            _wiredStatus = null;
            _wiredBusy = false;
            RaiseStateChanged();
        }
    }

    private async Task StopWiredQuietlyAsync()
    {
        var engine = _wiredEngine;
        if (engine is null || !_wiredInitialized)
        {
            return;
        }

        try
        {
            await Task.Run(() =>
            {
                try
                {
                    engine.Stop();
                }
                catch
                {
                    // Best effort after a failed start.
                }
            });
        }
        catch
        {
            // Best effort.
        }
    }

    // ------------------------------------------------------------- diagnostics

    private async Task RecheckWiredCoreAsync()
    {
        if (_wiredBusy || _wiredListening || _wiredRefreshing || !_wiredAvailable)
        {
            await UpdateDriverStateFromInspectionAsync(_devices);
            return;
        }

        await RefreshWiredDevicesCoreAsync(refreshMetadata: true, clearError: false);
    }

    private void LaunchWiredDriverHelperCore()
    {
        var inspection = WiredDriverInspector.Inspect();
        if (inspection.InstallerPath is null)
        {
            _wiredError = "找不到驱动安装脚本（driver\\Install-WiredAudioFilter.ps1）。请重新解压完整的便携包。";
            RaiseStateChanged();
            return;
        }

        try
        {
            var logDirectory = Path.Combine(_store.DataDirectory, "logs");
            Directory.CreateDirectory(logDirectory);
            var logPath = Path.Combine(logDirectory, "driver-install.log");
            var script = inspection.InstallerPath;
            var arguments = $"-NoProfile -ExecutionPolicy Bypass -NoExit -File \"{script}\" -LogPath \"{logPath}\"";
            var startInfo = new ProcessStartInfo("powershell.exe", arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(script) ?? AppContext.BaseDirectory,
                WindowStyle = ProcessWindowStyle.Normal,
            };

            var process = Process.Start(startInfo);
            if (process is null)
            {
                _wiredError = "无法启动驱动安装程序。";
                RaiseStateChanged();
                return;
            }

            _wiredError = null;
            RaiseStateChanged();
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            _wiredError = "已取消管理员许可，USB 驱动未安装。";
            RaiseStateChanged();
        }
        catch (Exception exception)
        {
            _wiredError = "无法启动驱动安装程序：" + RootMessage(exception);
            _store.TryWriteErrorLog("Launch driver installer", exception);
            RaiseStateChanged();
        }
    }

    public void LaunchDriverUninstaller()
    {
        var uninstaller = WiredDriverInspector.FindUninstaller();
        if (uninstaller is null)
        {
            _wiredError = "找不到驱动卸载脚本（driver\\Uninstall-WiredAudioFilter.ps1）。请重新解压完整的便携包。";
            RaiseStateChanged();
            return;
        }

        try
        {
            var logDirectory = Path.Combine(_store.DataDirectory, "logs");
            Directory.CreateDirectory(logDirectory);
            var logPath = Path.Combine(logDirectory, "driver-uninstall.log");
            var arguments = $"-NoProfile -ExecutionPolicy Bypass -NoExit -File \"{uninstaller}\" -LogPath \"{logPath}\"";
            var startInfo = new ProcessStartInfo("powershell.exe", arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(uninstaller) ?? AppContext.BaseDirectory,
                WindowStyle = ProcessWindowStyle.Normal,
            };

            if (Process.Start(startInfo) is null)
            {
                _wiredError = "无法启动驱动卸载程序。";
                RaiseStateChanged();
                return;
            }

            _wiredError = null;
            RaiseStateChanged();
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            _wiredError = "已取消管理员许可，USB 过滤驱动未被移除。";
            RaiseStateChanged();
        }
        catch (Exception exception)
        {
            _wiredError = "无法启动驱动卸载程序：" + RootMessage(exception);
            _store.TryWriteErrorLog("Launch driver uninstaller", exception);
            RaiseStateChanged();
        }
    }

    private void ShutdownWiredEngine()
    {
        var engine = _wiredEngine;
        _wiredEngine = null;
        _wiredInitialized = false;
        if (engine is null)
        {
            return;
        }

        try
        {
            engine.StatusChanged -= OnWiredStatusChanged;
        }
        catch
        {
            // Best effort on exit.
        }

        try
        {
            if (_wiredListening || _wiredBusy || engine.IsPolling)
            {
                engine.Stop();
            }
        }
        catch
        {
            // Best effort on exit.
        }

        try
        {
            engine.Dispose();
        }
        catch
        {
            // Best effort on exit.
        }
    }

    private static string FriendlyWiredError(WiredStatus status)
    {
        if (status.FailureStage == WiredFailureStage.QuickTimeHandshake)
        {
            return "iPhone 没有回应 QuickTime 握手。请先解锁 iPhone 并保持屏幕常亮，再重新插拔数据线；仍不行时重启 iPhone（重启后若出现“信任”提示，请重新确认）再试。";
        }

        return status.FailureKind switch
        {
            WiredFailureKind.Driver =>
                "无法通过 libusb0 过滤驱动打开 iPhone 的 USB 接口。请重新插拔数据线；若仍失败，请重新安装驱动。",
            WiredFailureKind.DeviceDisconnected =>
                "iPhone 已断开连接。请重新接上数据线，待手机解锁后重试。",
            WiredFailureKind.UsbConnection =>
                "与 iPhone 的 USB 连接失败。请解锁手机并轻点“信任”，或更换数据线 / USB 接口后重试。",
            WiredFailureKind.Timeout =>
                "等待 iPhone 响应超时。请解锁手机、保持屏幕亮起，并确认已信任此电脑后重试。",
            WiredFailureKind.SystemClosed =>
                "采集会话已结束。请重新点击“开始聆听”。",
            WiredFailureKind.ExistingSession =>
                "已有一个有线采集会话。请先停止聆听，再重新开始。",
            WiredFailureKind.SessionCreation =>
                "无法与 iPhone 建立 QuickTime 音频会话。请确认手机已解锁并信任此电脑。",
            _ => "有线采集中断。请重新解锁 iPhone、检查数据线连接，然后重试。",
        };
    }

    private static string FriendlyWiredStartException(WiredException exception)
    {
        return exception.ResultCode switch
        {
            -4 => "无法打开 iPhone 的 USB 接口。请确认数据线已连接、手机已解锁并信任此电脑；若仍失败，请安装或重新绑定 USB 驱动后重新插拔数据线。",
            -9 => "USB 驱动安全校验未通过。请重新安装声桥随附的 libusb0 过滤驱动。",
            -10 => "iPhone 的 USB 配置尚未就绪，请重新插拔数据线后重试。",
            _ when !string.IsNullOrWhiteSpace(exception.NativeMessage) =>
                "无法开始有线采集：" + exception.NativeMessage,
            _ => DefaultWiredError,
        };
    }
}
