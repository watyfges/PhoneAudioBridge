using PhoneAudioBridge.AirPlay;
using PhoneAudioBridge.Engines;
using PhoneAudioBridge.Models;

namespace PhoneAudioBridge.Services;

public sealed partial class AppController
{
    private AirPlayEngine? _airPlay;
    private AirPlayHostWindow? _airPlayHost;

    // ------------------------------------------------------------------ init

    private async Task InitializeEnginesAsync()
    {
        InitializeAirPlayEngine();
        InitializeWiredEngine();
        await RefreshWiredDevicesCoreAsync(refreshMetadata: true, clearError: true);
    }

    private void InitializeAirPlayEngine()
    {
        if (_airPlay is not null || _shuttingDown)
        {
            return;
        }

        try
        {
            _airPlayHost = new AirPlayHostWindow();
            _airPlay = new AirPlayEngine(DispatchAirPlayEvent);
            _airPlay.StateChanged += OnAirPlayStateChanged;
            _airPlay.ConnectionChanged += OnAirPlayConnectionChanged;
            _airPlay.TrackChanged += OnAirPlayTrackChanged;

            _airPlay.Initialize(_airPlayHost.Handle, new AirPlayOptions
            {
                ReceiverName = _settings.ReceiverName,
                Volume = (int)Math.Round(_settings.WirelessVolume),
                Width = 1920,
                Height = 1080,
                MatchMonitorResolution = false,
                Quality = AirPlayQuality.Balanced,
                CleanFeed = false,
                RequirePin = false,
            });

            _airPlay.IsMuted = _settings.WirelessMuted;
            _wirelessAvailable = true;
            _airPlayEngineDetail = "AirPlayServer 1.4.0 接收核心已就绪；隐藏画面，仅输出声音。";
            UpdateBonjourStateFromSystem();
        }
        catch (Exception exception)
        {
            _wirelessAvailable = false;
            _airPlayEngineDetail = "AirPlay 接收核心不可用：" + RootMessage(exception);
            _store.TryWriteErrorLog("Initialize AirPlay engine", exception);

            try
            {
                _airPlay?.Dispose();
            }
            catch
            {
                // Best effort cleanup after a failed init.
            }

            _airPlay = null;
            try
            {
                _airPlayHost?.Dispose();
            }
            catch
            {
                // Best effort cleanup after a failed init.
            }

            _airPlayHost = null;
        }
    }

    private void DispatchAirPlayEvent(Action action)
    {
        if (_dispatcher is null)
        {
            action();
            return;
        }

        if (_dispatcher.HasThreadAccess)
        {
            action();
        }
        else
        {
            _dispatcher.TryEnqueue(() => action());
        }
    }

    // -------------------------------------------------------------- AirPlay UI

    private void OnAirPlayStateChanged(object? sender, AirPlayStateChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _airPlay) || _shuttingDown)
        {
            return;
        }

        if (e.State == AirPlayState.Running)
        {
            _wirelessError = null;
            if (!_wirelessBusy)
            {
                _wirelessEnabled = true;
            }
        }
        else if (e.State == AirPlayState.Faulted && !_wirelessBusy)
        {
            _wirelessError = MapAirPlayError(e.Error, e.Message);
            _wirelessEnabled = false;
            _wirelessConnected = false;
            _wirelessClientName = null;
            ClearTrack();
        }
        else if (e.State == AirPlayState.Stopped && !_wirelessBusy)
        {
            _wirelessEnabled = false;
            _wirelessConnected = false;
            _wirelessClientName = null;
            ClearTrack();
        }

        RaiseStateChanged();
    }

    private void OnAirPlayConnectionChanged(object? sender, AirPlayConnectionChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _airPlay) || _shuttingDown)
        {
            return;
        }

        _wirelessConnected = e.Connected;
        _wirelessClientName = e.Connected && !string.IsNullOrWhiteSpace(e.DeviceName) ? e.DeviceName : null;
        if (!e.Connected)
        {
            ClearTrack();
        }

        RaiseStateChanged();
    }

    private void OnAirPlayTrackChanged(object? sender, AirPlayTrackChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _airPlay) || _shuttingDown)
        {
            return;
        }

        _trackTitle = string.IsNullOrWhiteSpace(e.Track.Title) ? null : e.Track.Title.Trim();
        _trackArtist = string.IsNullOrWhiteSpace(e.Track.Artist) ? null : e.Track.Artist.Trim();
        if (string.IsNullOrWhiteSpace(_trackTitle) && string.IsNullOrWhiteSpace(_trackArtist))
        {
            ClearTrack();
        }

        RaiseStateChanged();
    }

    private void ClearTrack()
    {
        _trackTitle = null;
        _trackArtist = null;
    }

    private async Task SetWirelessEnabledCoreAsync(bool enabled)
    {
        if (enabled)
        {
            await EnableAirPlayAsync();
        }
        else
        {
            await DisableAirPlayAsync();
        }
    }

    private async Task EnableAirPlayAsync()
    {
        _wirelessBusy = true;
        _wirelessError = null;
        _wirelessEnabled = true;
        _wirelessConnected = false;
        _wirelessClientName = null;
        ClearTrack();
        RaiseStateChanged();

        var succeeded = false;
        try
        {
            if (_wiredBusy)
            {
                _wirelessError = "有线模式正在切换中，请稍候再开启 AirPlay 接收。";
                return;
            }

            if (_wiredListening)
            {
                await StopWiredCoreAsync();
            }

            if (_airPlay is null)
            {
                InitializeAirPlayEngine();
            }

            if (_airPlay is null || !_wirelessAvailable)
            {
                _wirelessError = "AirPlay 接收核心不可用。请检查程序目录中的 AirPlayCore 等组件是否完整。";
                return;
            }

            var serviceState = BonjourService.QueryState();
            _bonjourInstalled = serviceState != BonjourServiceState.NotInstalled;
            _bonjourRunning = serviceState == BonjourServiceState.Running;
            var firstTimeout = serviceState == BonjourServiceState.Running ? 8.0 : 2.5;
            var first = await TryStartAirPlayAsync(firstTimeout);
            if (first.Success)
            {
                succeeded = true;
                _wirelessError = null;
                _wirelessEnabled = true;
                _wirelessConnected = _airPlay.IsConnected;
                _wirelessClientName = string.IsNullOrWhiteSpace(_airPlay.ConnectedDevice) ? null : _airPlay.ConnectedDevice;
                return;
            }

            var hasNativeFault = first.Error == AirPlayServerError.Bonjour || first.Error == AirPlayServerError.PortInUse || first.Error == AirPlayServerError.Other;
            var shouldEnsureBonjour =
                first.Error == AirPlayServerError.Bonjour ||
                (!hasNativeFault && serviceState != BonjourServiceState.Running);

            if (shouldEnsureBonjour)
            {
                // No hard gate on Bonjour: a working mDNS path may already have
                // started the receiver. Only when it actually fails do we ask
                // Windows for one administrator prompt to start Bonjour.
                if (serviceState != BonjourServiceState.Running)
                {
                    StopAirPlayQuietly();
                    var bonjour = await BonjourService.EnsureRunningAsync();
                    UpdateBonjourStateFromSystem();
                    if (!bonjour.Success)
                    {
                        _wirelessError = bonjour.Message;
                        _store.TryWriteErrorLog("Ensure Bonjour for AirPlay", new InvalidOperationException(bonjour.Message));
                        return;
                    }

                    _bonjourInstalled = true;
                    _bonjourRunning = true;
                    try
                    {
                        _airPlay.CheckBonjour(out _);
                    }
                    catch
                    {
                        // The native core retries registration by itself; Start is the authority.
                    }

                    RaiseStateChanged();
                    var second = await TryStartAirPlayAsync(8.0);
                    if (second.Success)
                    {
                        succeeded = true;
                        _wirelessError = null;
                        _wirelessEnabled = true;
                        _wirelessConnected = _airPlay.IsConnected;
                        _wirelessClientName = string.IsNullOrWhiteSpace(_airPlay.ConnectedDevice) ? null : _airPlay.ConnectedDevice;
                        return;
                    }

                    _wirelessError = second.Message ?? "Bonjour 已启动，但 AirPlay 接收器仍未能开始广播。请检查 5001 / 7001 端口是否被占用后重试。";
                    return;
                }

                _wirelessError = "Apple Bonjour 服务正在运行，但 AirPlay 仍无法在局域网中广播。请重新启动 Bonjour 服务后再试。";
                return;
            }

            _wirelessError = first.Message ?? "AirPlay 接收器未能启动。请稍后重试。";
        }
        catch (Exception exception)
        {
            _wirelessError = "开启 AirPlay 接收失败：" + RootMessage(exception);
            _store.TryWriteErrorLog("Enable AirPlay", exception);
        }
        finally
        {
            if (!succeeded)
            {
                StopAirPlayQuietly();
                _wirelessEnabled = false;
                _wirelessConnected = false;
                _wirelessClientName = null;
                ClearTrack();
            }

            _wirelessBusy = false;
            RaiseStateChanged();
        }
    }

    private async Task DisableAirPlayAsync()
    {
        _wirelessBusy = true;
        _wirelessError = null;
        RaiseStateChanged();
        try
        {
            var engine = _airPlay;
            if (engine is not null)
            {
                await Task.Run(() =>
                {
                    try
                    {
                        engine.Stop();
                    }
                    catch
                    {
                        // The UI is intentionally returning to idle regardless.
                    }
                });
            }
        }
        finally
        {
            _wirelessEnabled = false;
            _wirelessConnected = false;
            _wirelessClientName = null;
            ClearTrack();
            _wirelessBusy = false;
            RaiseStateChanged();
        }
    }

    private async Task<AirPlayStartOutcome> TryStartAirPlayAsync(double timeoutSeconds)
    {
        var engine = _airPlay;
        if (engine is null)
        {
            return AirPlayStartOutcome.Fail(AirPlayServerError.Other, "AirPlay 接收核心不可用。");
        }

        bool accepted;
        try
        {
            accepted = engine.Start();
        }
        catch (Exception exception)
        {
            return AirPlayStartOutcome.Fail(AirPlayServerError.Other, RootMessage(exception));
        }

        if (!accepted)
        {
            return AirPlayStartOutcome.Fail(AirPlayServerError.Other, "AirPlay 接收核心拒绝了启动请求。请重新启动声桥后再试。");
        }

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);
        while (DateTime.UtcNow < deadline)
        {
            var state = engine.State;
            if (state == AirPlayState.Running)
            {
                return AirPlayStartOutcome.Ok();
            }

            if (state == AirPlayState.Faulted)
            {
                return AirPlayStartOutcome.Fail(engine.ServerError, MapAirPlayError(engine.ServerError, engine.LastError));
            }

            if (state == AirPlayState.Stopped)
            {
                return AirPlayStartOutcome.Fail(AirPlayServerError.Other, "AirPlay 接收器在启动过程中停止了。");
            }

            await Task.Delay(120);
        }

        if (engine.State == AirPlayState.Running)
        {
            return AirPlayStartOutcome.Ok();
        }

        if (engine.State == AirPlayState.Faulted)
        {
            return AirPlayStartOutcome.Fail(engine.ServerError, MapAirPlayError(engine.ServerError, engine.LastError));
        }

        return AirPlayStartOutcome.TimedOut();
    }

    private void StopAirPlayQuietly()
    {
        try
        {
            _airPlay?.Stop();
        }
        catch
        {
            // Best effort during teardown/retry.
        }
    }

    private static string MapAirPlayError(AirPlayServerError error, string? fallback) => error switch
    {
        AirPlayServerError.Bonjour => "无法在局域网中广播：Apple Bonjour 服务未运行或注册失败。请启动 Bonjour 服务后重试。",
        AirPlayServerError.PortInUse => "AirPlay 所需的 TCP 端口（5001 或 7001）被其他程序占用。请关闭其他 AirPlay 接收器后重试。",
        AirPlayServerError.Other => "AirPlay 接收核心启动失败，请重试或重启声桥。",
        _ => string.IsNullOrWhiteSpace(fallback) ? "AirPlay 接收器未能启动。" : fallback!,
    };

    private void UpdateBonjourStateFromSystem()
    {
        var state = BonjourService.QueryState();
        _bonjourInstalled = state != BonjourServiceState.NotInstalled;
        _bonjourRunning = state == BonjourServiceState.Running;
        if (_airPlay is not null && _airPlay.BonjourStatus == BonjourStatus.Ready)
        {
            _bonjourInstalled = true;
            _bonjourRunning = true;
        }
    }

    private Task<bool> EnsureBonjourCoreAsync()
    {
        return EnsureBonjourAndRefreshAsync();
    }

    private async Task<bool> EnsureBonjourAndRefreshAsync()
    {
        var result = await BonjourService.EnsureRunningAsync();
        UpdateBonjourStateFromSystem();
        if (result.Success && _airPlay is not null)
        {
            try
            {
                _airPlay.CheckBonjour(out _);
            }
            catch
            {
                // Native registration may still recover on its own.
            }

            UpdateBonjourStateFromSystem();
        }

        if (!result.Success)
        {
            _wirelessError = result.Message;
            _store.TryWriteErrorLog("Ensure Bonjour", new InvalidOperationException(result.Message));
        }
        else
        {
            _wirelessError = null;
        }

        return result.Success;
    }

    private void ApplyReceiverNameToEngine()
    {
        try
        {
            if (_airPlay is not null)
            {
                _airPlay.ReceiverName = _settings.ReceiverName;
            }
        }
        catch (Exception exception)
        {
            _store.TryWriteErrorLog("Apply AirPlay receiver name", exception);
        }
    }

    private void ApplyWirelessVolumeToEngine()
    {
        try
        {
            if (_airPlay is not null)
            {
                _airPlay.Volume = (int)Math.Round(Math.Clamp(_settings.WirelessVolume, 0, 100));
                _airPlay.IsMuted = _settings.WirelessMuted;
            }
        }
        catch (Exception exception)
        {
            _store.TryWriteErrorLog("Apply AirPlay volume", exception);
        }
    }

    private async Task RecheckComponentsCoreAsync()
    {
        _bonjourRunning = BonjourService.IsRunning;
        _bonjourInstalled = BonjourService.QueryState() != BonjourServiceState.NotInstalled;

        if (_airPlay is null && !_wirelessBusy)
        {
            InitializeAirPlayEngine();
        }
        else if (_airPlay is not null)
        {
            try
            {
                _airPlay.CheckBonjour(out _);
            }
            catch
            {
                // Informational only; Start is the authority.
            }

            UpdateBonjourStateFromSystem();
        }

        await RecheckWiredCoreAsync();
    }

    private void LaunchDriverHelperCore()
    {
        LaunchWiredDriverHelperCore();
    }

    private void ShutdownEngines()
    {
        try
        {
            _airPlay?.Stop();
        }
        catch
        {
            // Best effort on exit.
        }

        try
        {
            _airPlay?.Dispose();
        }
        catch
        {
            // Best effort on exit.
        }

        _airPlay = null;

        try
        {
            _airPlayHost?.Dispose();
        }
        catch
        {
            // Best effort on exit.
        }

        _airPlayHost = null;
        ShutdownWiredEngine();
    }

    private static string RootMessage(Exception exception)
    {
        var current = exception;
        while (current.InnerException is not null)
        {
            current = current.InnerException;
        }

        return current.Message;
    }

    private sealed record AirPlayStartOutcome(bool Success, AirPlayServerError Error, string? Message)
    {
        public static AirPlayStartOutcome Ok() => new(true, AirPlayServerError.None, null);
        public static AirPlayStartOutcome Fail(AirPlayServerError error, string? message) => new(false, error, message);
        public static AirPlayStartOutcome TimedOut() => new(false, AirPlayServerError.None, null);
    }

}
