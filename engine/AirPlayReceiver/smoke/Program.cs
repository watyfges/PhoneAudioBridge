using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using PhoneAudioBridge.AirPlay;

namespace PhoneAudioBridge.AirPlay.Smoke;

/// <summary>
/// Standalone smoke test for the AirPlay receiver backend.
/// It creates an offscreen hidden Win32 host window, starts the receiver through the
/// public wrapper, then proves (without an iPhone):
///   - the native runtime loads and ap_start() succeeds with only a hidden HWND,
///   - ap_get_stats reports RUNNING with a D3D11 renderer and audio fields present,
///   - TCP 5001 / 7001 are listening and no UDP port is bound by the receiver,
///   - _raop._tcp and _airplay._tcp are advertised via mDNS (raw multicast browse),
///   - no visible window belongs to the receiver process,
///   - volume / mute / receiver-name updates work while running,
///   - Stop() closes the ports and withdraws the mDNS records, and a second
///     Start/Stop cycle succeeds.
/// Results are printed and appended to the evidence file.
/// </summary>
internal static class Program
{
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_CLIPCHILDREN = 0x02000000;
    private const uint WS_VISIBLE = 0x10000000;
    private const uint PM_REMOVE = 0x0001;
    private const string HostClassName = "PhoneAudioBridge.AirPlay.Smoke.Host";
    private const string HostWindowTitle = "AirPlaySmoke-HiddenHost";

    private static readonly object LogLock = new();
    private static readonly StringBuilder Evidence = new();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private static AirPlayEngine? _engine;
    private static nint _hostHwnd;
    private static bool _hostRegistered;
    private static WndProc? _wndProc;
    private static string _evidencePath = "";
    private static int _pass;
    private static int _fail;

    private const string RenameSuffix = " 2";

    // ------------------------------------------------------------------- main

    private static int Main(string[] args)
    {
        Cli cli = Cli.Parse(args);
        _evidencePath = cli.Evidence;
        try
        {
            Run(cli);
        }
        catch (Exception ex)
        {
            Log("UNHANDLED EXCEPTION: " + ex);
            _fail++;
        }
        finally
        {
            Cleanup();
        }

        Log("");
        Log($"RESULT: {_pass} check(s) passed, {_fail} check(s) failed");
        WriteEvidence();
        return _fail == 0 ? 0 : 1;
    }

    private static void Run(Cli cli)
    {
        Log("=== AirPlay wireless receiver smoke test (xenos1337/AirPlayServer AirPlayCore v1.4.0) ===");
        Log($"time (local): {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        Log($"OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        Log($".NET: {RuntimeInformation.FrameworkDescription}; process x64={Environment.Is64BitProcess}; logical CPUs={Environment.ProcessorCount}");
        Log($"process id: {Environment.ProcessId}");
        Log($"runtime dir: {cli.Runtime}");
        Log($"evidence: {cli.Evidence}");
        Log($"mode: idleSeconds={cli.IdleSeconds}, rename={cli.Rename}, secondStartStop={cli.Restart}, visibleHost={cli.VisibleHost}");
        if (cli.VisibleHost)
        {
            Log("  --visible-host: the host window is shown on purpose to verify that AirPlayCore's video child stays hidden.");
        }
        Log("");

        Log("-- 1. runtime files --");
        if (!Directory.Exists(cli.Runtime))
        {
            Check(false, $"runtime directory exists ({cli.Runtime})");
            return;
        }

        string[] required = { "AirPlayCore.dll", "airplay2dll.dll", "dnssd.dll", "SDL2.dll", "avcodec-62.dll", "avutil-60.dll" };
        foreach (string name in required)
        {
            string path = Path.Combine(cli.Runtime, name);
            if (!File.Exists(path))
            {
                Log($"  MISSING {name}");
                continue;
            }
            byte[] bytes = File.ReadAllBytes(path);
            string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            Log($"  {name,-16} {bytes.Length,9} bytes  sha256 {hash}");
        }
        Check(required.All(n => File.Exists(Path.Combine(cli.Runtime, n))), "all 6 required runtime DLLs are present");

        bool dllDirSet = SetDllDirectoryW(cli.Runtime);
        Log($"  SetDllDirectory(runtime) -> {dllDirSet} (Win32 error {Marshal.GetLastWin32Error()})");
        Check(dllDirSet, "runtime directory registered for native dependency resolution");

        Log("");
        Log("-- 2. Bonjour state before start --");
        (string scOut, int scExit) = RunCapture("sc.exe", "query \"Bonjour Service\"");
        string stateLine = scOut.Split('\n')
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.StartsWith("STATE", StringComparison.OrdinalIgnoreCase)) ?? "";
        string serviceState = "unknown";
        foreach (string token in new[] { "RUNNING", "STOPPED", "START_PENDING", "STOP_PENDING", "PAUSED" })
        {
            if (stateLine.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                serviceState = token;
                break;
            }
        }
        Log($"  sc.exe query \"Bonjour Service\": exit={scExit}, parsed state={serviceState}" +
            (stateLine.Length > 0 ? $" (\"{stateLine}\")" : ""));
        if (scExit != 0)
        {
            Log("  raw sc.exe output: " + scOut.Trim().Replace("\r", "").Replace("\n", " | "));
        }

        List<NetLine> netBoot = GetNetstat();
        List<NetLine> dnsSdIpc = netBoot.Where(n => n.Proto == "TCP" && n.LocalPort == 5354 && n.State == "LISTENING").ToList();
        Log($"  DNS-SD IPC listeners on TCP 5354: {(dnsSdIpc.Count == 0 ? "(none)" : string.Join("; ", dnsSdIpc.Select(n => $"pid {n.Pid} @ {n.Local}")))}");
        Log("  NOTE: the native receiver only needs a DNS-SD responder on 127.0.0.1:5354. Normally that is Apple's");
        Log("        \"Bonjour Service\" (mDNSResponder.exe). In a non-elevated test session where the service");
        Log("        cannot be started, Apple's mDNSResponder.exe run manually in -server debug mode is equivalent.");
        Check(dnsSdIpc.Count > 0, "a DNS-SD IPC responder is reachable on TCP 5354 (Bonjour service or test daemon)");

        Log("");
        Log("-- 3. top-level host window --");
        if (!CreateHostWindow(cli.VisibleHost))
        {
            Check(false, "host window created");
            return;
        }
        GetWindowRect(_hostHwnd, out RECT hr);
        Log($"  host hwnd=0x{_hostHwnd:X}, class='{HostClassName}', rect=({hr.Left},{hr.Top})-({hr.Right},{hr.Bottom}), IsWindowVisible={IsWindowVisible(_hostHwnd)}");
        if (cli.VisibleHost)
        {
            Check(IsWindowVisible(_hostHwnd), "host window is visible (WS_VISIBLE, --visible-host)");
        }
        else
        {
            Check(!IsWindowVisible(_hostHwnd), "host window is hidden (no WS_VISIBLE), placed offscreen at -32000,-32000");
        }

        Log("");
        Log("-- 4. engine Initialize / Start --");
        _engine = new AirPlayEngine();
        _engine.StateChanged += OnStateChanged;
        _engine.ConnectionChanged += OnConnectionChanged;
        _engine.TrackChanged += OnTrackChanged;
        _engine.CoverArtChanged += OnCoverArtChanged;
        _engine.VideoSizeChanged += OnVideoSizeChanged;
        _engine.PinRequested += OnPinRequested;
        _engine.PinClosed += OnPinClosed;
        _engine.SenderPausedChanged += OnSenderPausedChanged;
        _engine.KeyDown += OnKeyDown;
        _engine.DoubleClicked += OnDoubleClicked;
        _engine.VolumeChanged += OnVolumeChanged;

        Log("");
        Log("-- 3b. receiver-name validation (mirrors native CFgUtf8Utils::IsReceiverNameValid) --");
        Check(AirPlayEngine.IsValidReceiverName(cli.Name), $"configured receiver name '{cli.Name}' passes validation");
        Check(
            !AirPlayEngine.IsValidReceiverName("声桥") &&
            !AirPlayEngine.IsValidReceiverName("AirPlay 声桥") &&
            !AirPlayEngine.IsValidReceiverName(new string('x', 51)) &&
            !AirPlayEngine.IsValidReceiverName("bad\nname") &&
            !AirPlayEngine.IsValidReceiverName("   ") &&
            !AirPlayEngine.IsValidReceiverName(""),
            "CJK, >50-byte, control-character, blank and empty names are rejected (native would silently fall back to 'AirPlay Receiver')");
        bool cjkThrows = false;
        try
        {
            _engine.SetReceiverName("声桥");
        }
        catch (ArgumentException)
        {
            cjkThrows = true;
        }
        Check(cjkThrows, "SetReceiverName(\"声桥\") throws ArgumentException instead of silently advertising 'AirPlay Receiver'");

        try
        {
            _engine.Initialize(_hostHwnd, new AirPlayOptions
            {
                ReceiverName = cli.Name,
                Volume = 60,
                RequirePin = false,
                MatchMonitorResolution = false,
                Width = 1920,
                Height = 1080,
                Quality = AirPlayQuality.Balanced,
                CleanFeed = false,
            });
        }
        catch (Exception ex)
        {
            Check(false, "AirPlayEngine.Initialize: " + ex.Message);
            return;
        }

        Log($"  Initialize OK. BonjourStatus={_engine.BonjourStatus}, BonjourError={_engine.BonjourError}, LastError='{_engine.LastError}'");
        Log($"  receiver name '{cli.Name}' accepted by the wrapper's native-equivalent validation.");
        Log($"  options: name='{cli.Name}', volume=60, PIN=false, advertised=1920x1080 (custom, no monitor matching), quality=Balanced, cleanFeed=0 (screenCast=0)");

        var startWatch = Stopwatch.StartNew();
        bool accepted = _engine.Start();
        long acceptedMs = startWatch.ElapsedMilliseconds;
        Log($"  Start() -> {accepted} after {acceptedMs} ms");
        Check(accepted, "AirPlayCore ap_start() accepted the hidden host window");
        if (!accepted)
        {
            Log("  LastError: " + _engine.LastError);
            return;
        }

        bool running = WaitForState(AirPlayState.Running, 15000);
        long runningMs = startWatch.ElapsedMilliseconds;
        Check(running, $"receiver reached Running in {runningMs} ms (limit 15000 ms)");
        if (!running)
        {
            Log($"  state={_engine.State}, ServerError={_engine.ServerError}, LastError='{_engine.LastError}'");
            return;
        }

        Wait(700); // let mDNS registration settle and collect a couple of stats polls
        AirPlayStats stats = _engine.RefreshStats();
        LogStats("first Running snapshot", stats);
        Check(stats.ServerState == 1, "ap_get_stats().ServerState == 1 (AP_SERVER_RUNNING)");
        Check(stats.ServerError == AirPlayServerError.None, "ap_get_stats().ServerError == None");
        Check(!string.IsNullOrEmpty(stats.Renderer), $"hidden SDL/D3D renderer initialized: '{stats.Renderer}'");
        Check(_engine.State == AirPlayState.Running, "wrapper State == Running");

        Log("");
        Log("-- 5. window visibility while Running --");
        List<WindowInfo> windows = EnumerateProcessWindows(Environment.ProcessId);
        foreach (WindowInfo w in windows)
        {
            Log("  " + w.Describe());
        }
        int visibleNonConsole = windows.Count(w => w.Visible && !w.IsConsole);
        nint view = _engine.ViewHandle;
        Check(view != 0, $"AirPlayCore created its native video child (ViewHandle=0x{view:X})");
        Log($"  ViewHandle=0x{view:X}, IsWindowVisible={IsWindowVisible(view)}");
        Check(view != 0 && !IsWindowVisible(view), "native SDL/D3D video child is not visible");
        if (cli.VisibleHost)
        {
            Check(IsWindowVisible(_hostHwnd), "visible host window stays visible after ap_start (--visible-host)");
            Check(visibleNonConsole == 1, $"exactly one visible non-console window is owned by the process: the host window; video child hidden (found {visibleNonConsole})");
        }
        else
        {
            Check(!IsWindowVisible(_hostHwnd), "host window is still hidden after ap_start");
            Check(visibleNonConsole == 0, $"no visible non-console window is owned by the receiver process (found {visibleNonConsole})");
        }

        Log("");
        Log("-- 6. listening TCP ports while Running --");
        List<NetLine> netRunning = GetNetstat();
        List<NetLine> mineRunning = netRunning.Where(n => n.Pid == Environment.ProcessId).ToList();
        foreach (NetLine n in mineRunning)
        {
            Log("  " + n.Raw);
        }
        List<int> listenPorts = mineRunning.Where(n => n.Proto == "TCP" && n.State == "LISTENING").Select(n => n.LocalPort).Distinct().OrderBy(p => p).ToList();
        List<int> udpPorts = mineRunning.Where(n => n.Proto == "UDP").Select(n => n.LocalPort).Distinct().OrderBy(p => p).ToList();
        Log($"  TCP LISTENING: [{string.Join(", ", listenPorts)}]; UDP bound: [{string.Join(", ", udpPorts)}]");
        Check(listenPorts.Contains(5001), "TCP 5001 is listening (RAOP / AirPlay audio)");
        Check(listenPorts.Contains(7001), "TCP 7001 is listening (AirPlay mirroring / control)");
        Check(udpPorts.Count == 0, "the receiver itself binds no UDP port (mDNS is handled by Bonjour)");

        Log("");
        Log("-- 7. mDNS advertisement (raw multicast browse) --");
        var probe = MdnsProbe.Query(new[] { "_raop._tcp.local", "_airplay._tcp.local" }, 2500);
        foreach (string d in probe.Diagnostics)
        {
            Log("  probe: " + d);
        }
        List<DnsRecord> live = probe.Records.Where(r => r.Ttl > 0).ToList();
        List<DnsRecord> ptrRecords = live.Where(r => r.Type == 12 && (r.Name.Equals("_raop._tcp.local", StringComparison.OrdinalIgnoreCase) || r.Name.Equals("_airplay._tcp.local", StringComparison.OrdinalIgnoreCase))).ToList();
        Log($"  live PTR records for the two service types: {ptrRecords.Count}");
        foreach (DnsRecord r in live.Where(r => r.Type is 12 or 33 or 16 or 1).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Type))
        {
            Log("  " + FormatRecord(r));
        }

        DnsRecord? raopPtr = ptrRecords.FirstOrDefault(r => r.Name.Equals("_raop._tcp.local", StringComparison.OrdinalIgnoreCase) && r.Data.Contains(cli.Name, StringComparison.OrdinalIgnoreCase));
        DnsRecord? airplayPtr = ptrRecords.FirstOrDefault(r => r.Name.Equals("_airplay._tcp.local", StringComparison.OrdinalIgnoreCase) && r.Data.Contains(cli.Name, StringComparison.OrdinalIgnoreCase));
        Check(raopPtr != null, $"mDNS advertises _raop._tcp.local instance for '{cli.Name}'");
        Check(airplayPtr != null, $"mDNS advertises _airplay._tcp.local instance for '{cli.Name}'");

        bool raopPortOk = false, airplayPortOk = false, raopTxtOk = false, airplayTxtOk = false, raopHwOk = false;
        if (raopPtr != null)
        {
            DnsRecord? srv = live.FirstOrDefault(r => r.Type == 33 && r.Name.Equals(raopPtr.Data, StringComparison.OrdinalIgnoreCase));
            DnsRecord? txt = live.FirstOrDefault(r => r.Type == 16 && r.Name.Equals(raopPtr.Data, StringComparison.OrdinalIgnoreCase));
            if (srv != null)
            {
                raopPortOk = MdnsProbe.TryGetPort(srv, out int port) && port == 5001 && listenPorts.Contains(5001);
                Log($"  RAOP instance: {raopPtr.Data}");
                Log($"  RAOP SRV: {srv.Data} -> port matches TCP 5001: {raopPortOk}");
            }
            if (txt != null)
            {
                raopTxtOk = txt.Data.Contains("am=", StringComparison.Ordinal) && txt.Data.Contains("vs=", StringComparison.Ordinal) && txt.Data.Contains("tp=", StringComparison.Ordinal);
                Log($"  RAOP TXT: {txt.Data}");
            }
            int at = raopPtr.Data.IndexOf('@');
            string prefix = at > 0 ? raopPtr.Data[..at] : "";
            raopHwOk = prefix.Length == 12 && prefix.All(Uri.IsHexDigit);
            Log($"  RAOP instance name prefix (12-hex hardware address) = '{prefix}' -> valid: {raopHwOk}");
        }
        if (airplayPtr != null)
        {
            DnsRecord? srv = live.FirstOrDefault(r => r.Type == 33 && r.Name.Equals(airplayPtr.Data, StringComparison.OrdinalIgnoreCase));
            DnsRecord? txt = live.FirstOrDefault(r => r.Type == 16 && r.Name.Equals(airplayPtr.Data, StringComparison.OrdinalIgnoreCase));
            if (srv != null)
            {
                airplayPortOk = MdnsProbe.TryGetPort(srv, out int port) && port == 7001 && listenPorts.Contains(7001);
                Log($"  AirPlay SRV: {srv.Data} -> port matches TCP 7001: {airplayPortOk}");
            }
            if (txt != null)
            {
                airplayTxtOk = txt.Data.Contains("deviceid=", StringComparison.Ordinal) && txt.Data.Contains("features=", StringComparison.Ordinal) && txt.Data.Contains("srcvers=", StringComparison.Ordinal);
                Log($"  AirPlay TXT: {txt.Data}");
            }
        }
        Check(raopPortOk, "RAOP SRV record points at the listening TCP 5001 port");
        Check(airplayPortOk, "AirPlay SRV record points at the listening TCP 7001 port");
        Check(raopTxtOk, "RAOP TXT record carries receiver capabilities (am=, vs=, tp=)");
        Check(airplayTxtOk, "AirPlay TXT record carries deviceid=, features=, srcvers=");
        Check(raopHwOk, "RAOP instance is '<12-hex hardware address>@<receiver name>' as iOS expects");

        Log("");
        Log("-- 8. volume / mute API while Running --");
        _engine.SetVolume(35);
        Wait(250);
        Check(_engine.Volume == 35 && _engine.State == AirPlayState.Running, "SetVolume(35) accepted while running, state unchanged");
        _engine.SetMuted(true);
        Wait(250);
        Check(_engine.IsMuted && _engine.State == AirPlayState.Running, "SetMuted(true) accepted while running, state unchanged");
        _engine.SetMuted(false);
        _engine.SetVolume(60);
        Wait(250);
        Check(!_engine.IsMuted && _engine.Volume == 60 && _engine.State == AirPlayState.Running, "unmute restored volume 60, state unchanged");
        Log("  (ap_set_config applies localVolume live; with no sender connected there is no audio to hear, so this proves the API path, not audible gain.)");

        Log("");
        Log("-- 9. idle resource sample --");
        ResourceSample s0 = SampleProcess();
        Wait(cli.IdleSeconds * 1000);
        AirPlayStats idleStats = _engine.RefreshStats();
        ResourceSample s1 = SampleProcess();
        double wallMs = Math.Max(1, s1.Ms - s0.Ms);
        double cpuMs = s1.CpuMs - s0.CpuMs;
        double cpuOneCore = cpuMs / wallMs * 100.0;
        double cpuAllCores = cpuOneCore / Environment.ProcessorCount;
        Log(string.Format(CultureInfo.InvariantCulture,
            "  {0} s idle window: working set {1:F1} MB (peak {2:F1} MB), private bytes {3:F1} MB, threads {4}, handles {5}",
            wallMs / 1000.0, s1.WorkingSet / 1048576.0, s1.PeakWorkingSet / 1048576.0, s1.PrivateBytes / 1048576.0, s1.Threads, s1.Handles));
        Log(string.Format(CultureInfo.InvariantCulture,
            "  CPU time {0:F0} ms over {1:F0} ms wall => {2:F2}% of one logical core ({3:F2}% of all {4} cores)",
            cpuMs, wallMs, cpuOneCore, cpuAllCores, Environment.ProcessorCount));
        Log($"  stats during idle: renderer='{idleStats.Renderer}', audioStreamRate={idleStats.AudioStreamRate}, audioDeviceRate={idleStats.AudioDeviceRate}, connected={_engine.IsConnected}");
        Log("  (With no iPhone on the network there is no audio stream, so the SDL audio device is not opened; see INTEGRATION.md for what remains unverified.)");

        Log("");
        Log("-- 10. live receiver-name change --");
        string originalName = cli.Name;
        string renamedName = cli.Name + RenameSuffix;
        string currentName = originalName;
        if (cli.Rename)
        {
            long renameStart = Clock.ElapsedMilliseconds;
            _engine.SetReceiverName(renamedName);
            Log($"  SetReceiverName('{renamedName}') called; native debounces 1000 ms, restarts registration only while idle");
            bool advertisedNew = false;
            bool sawRestart = false;
            long lastProbe = 0;
            while (Clock.ElapsedMilliseconds - renameStart < 12000)
            {
                Wait(150);
                _engine.RefreshStats();
                if (_engine.State == AirPlayState.Starting) sawRestart = true;
                if (Clock.ElapsedMilliseconds - lastProbe < 700) continue;
                lastProbe = Clock.ElapsedMilliseconds;
                var renameProbe = MdnsProbe.Query(new[] { "_raop._tcp.local", "_airplay._tcp.local" }, 800);
                bool newPtr = renameProbe.Records.Any(r => r.Ttl > 0 && r.Type == 12 &&
                    (r.Name.Equals("_raop._tcp.local", StringComparison.OrdinalIgnoreCase) || r.Name.Equals("_airplay._tcp.local", StringComparison.OrdinalIgnoreCase)) &&
                    r.Data.Contains(renamedName, StringComparison.OrdinalIgnoreCase));
                if (newPtr && _engine.State == AirPlayState.Running)
                {
                    advertisedNew = true;
                    foreach (DnsRecord r in renameProbe.Records.Where(r => r.Ttl > 0 && r.Name.Contains(renamedName, StringComparison.OrdinalIgnoreCase) && r.Type is 12 or 33).OrderBy(r => r.Type))
                    {
                        Log("  " + FormatRecord(r));
                    }
                    break;
                }
            }
            Log($"  rename result after {Clock.ElapsedMilliseconds - renameStart} ms: advertisedNew={advertisedNew}, observedStartingState={sawRestart}, state={_engine.State}, currentName='{_engine.ReceiverName}'");
            Check(advertisedNew, $"receiver re-advertised itself as '{renamedName}' after live SetReceiverName()");
            Check(_engine.State == AirPlayState.Running, "receiver returned to Running after the rename restart");
            if (advertisedNew)
            {
                currentName = renamedName;
                List<int> portsAfterRename = GetNetstat().Where(n => n.Pid == Environment.ProcessId && n.Proto == "TCP" && n.State == "LISTENING").Select(n => n.LocalPort).Distinct().OrderBy(p => p).ToList();
                Log($"  TCP LISTENING ports after rename: [{string.Join(", ", portsAfterRename)}]");
                Check(portsAfterRename.Contains(5001) && portsAfterRename.Contains(7001), "TCP 5001/7001 are listening again after the rename restart");
            }
        }
        else
        {
            Log("  skipped (--no-rename)");
        }

        Log("");
        Log("-- 11. Stop() and cleanup verification --");
        AirPlayStats lastRunningStats = _engine.RefreshStats();
        LogStats("last Running snapshot", lastRunningStats);
        var stopWatch = Stopwatch.StartNew();
        _engine.Stop();
        long stopMs = stopWatch.ElapsedMilliseconds;
        Log($"  Stop() returned after {stopMs} ms; state={_engine.State}, serverError={_engine.ServerError}");
        Check(_engine.State == AirPlayState.Stopped, "wrapper State == Stopped after Stop()");
        Check(stopMs < 5000, $"Stop() completed in {stopMs} ms (limit 5000 ms)");

        Wait(900);
        List<NetLine> afterStop = GetNetstat().Where(n => n.Pid == Environment.ProcessId).ToList();
        Log("  sockets owned by the process after Stop: " + (afterStop.Count == 0 ? "(none)" : string.Join("; ", afterStop.Select(n => n.Raw))));
        List<int> listenersAfterStop = afterStop.Where(n => n.Proto == "TCP" && n.State == "LISTENING").Select(n => n.LocalPort).Distinct().ToList();
        Check(!listenersAfterStop.Contains(5001) && !listenersAfterStop.Contains(7001), "TCP 5001/7001 are no longer listening after Stop()");
        Check(listenersAfterStop.Count == 0, "no TCP listeners remain on the receiver process after Stop()");

        Wait(600);
        var goneProbe = MdnsProbe.Query(new[] { "_raop._tcp.local", "_airplay._tcp.local" }, 1500);
        List<DnsRecord> lingering = goneProbe.Records.Where(r => r.Ttl > 0 && r.Type == 12 &&
            (r.Name.Equals("_raop._tcp.local", StringComparison.OrdinalIgnoreCase) || r.Name.Equals("_airplay._tcp.local", StringComparison.OrdinalIgnoreCase)) &&
            r.Data.Contains(originalName, StringComparison.OrdinalIgnoreCase)).ToList();
        Log($"  after Stop: live PTR replies mentioning '{originalName}*': {lingering.Count}");
        foreach (DnsRecord r in lingering)
        {
            Log("    lingering: " + FormatRecord(r));
        }
        Check(lingering.Count == 0, "receiver's mDNS PTR records have been withdrawn after Stop()");

        Log("");
        Log("-- 12. second Start/Stop cycle (engine reuse) --");
        if (cli.Restart)
        {
            var cycleWatch = Stopwatch.StartNew();
            bool accepted2 = _engine.Start();
            Check(accepted2, "second Start() accepted after Stop()");
            bool running2 = accepted2 && WaitForState(AirPlayState.Running, 15000);
            Check(running2, $"second Start() reached Running in {cycleWatch.ElapsedMilliseconds} ms");
            if (running2)
            {
                Wait(700);
                AirPlayStats stats2 = _engine.RefreshStats();
                Check(stats2.ServerState == 1, "second cycle: serverState == 1");
                List<int> ports2 = GetNetstat().Where(n => n.Pid == Environment.ProcessId && n.Proto == "TCP" && n.State == "LISTENING").Select(n => n.LocalPort).Distinct().OrderBy(p => p).ToList();
                Log($"  TCP LISTENING after second Start: [{string.Join(", ", ports2)}]");
                Check(ports2.Contains(5001) && ports2.Contains(7001), "TCP 5001/7001 listening again after second Start()");
                var probe2 = MdnsProbe.Query(new[] { "_raop._tcp.local", "_airplay._tcp.local" }, 1800);
                List<DnsRecord> ptr2 = probe2.Records.Where(r => r.Ttl > 0 && r.Type == 12 &&
                    (r.Name.Equals("_raop._tcp.local", StringComparison.OrdinalIgnoreCase) || r.Name.Equals("_airplay._tcp.local", StringComparison.OrdinalIgnoreCase)) &&
                    r.Data.Contains(originalName, StringComparison.OrdinalIgnoreCase)).ToList();
                Log($"  PTR records found after second Start: {ptr2.Count}");
                foreach (DnsRecord r in ptr2)
                {
                    Log("    " + FormatRecord(r));
                }
                Check(ptr2.Count >= 2, "both services are advertised again after second Start()");
                if (currentName != originalName)
                {
                    Check(ptr2.Any(r => r.Data.Contains(currentName, StringComparison.OrdinalIgnoreCase)), $"renamed instance '{currentName}' is advertised again after second Start()");
                }
                var stop2Watch = Stopwatch.StartNew();
                _engine.Stop();
                long stop2Ms = stop2Watch.ElapsedMilliseconds;
                Log($"  second Stop() took {stop2Ms} ms; state={_engine.State}");
                Check(_engine.State == AirPlayState.Stopped, "state == Stopped after second Stop()");
                Check(stop2Ms < 5000, $"second Stop() completed in {stop2Ms} ms (limit 5000 ms)");
            }
        }
        else
        {
            Log("  skipped (--no-restart)");
        }

        Log("");
        Log("-- 13. final process resources --");
        ResourceSample end = SampleProcess();
        Log(string.Format(CultureInfo.InvariantCulture,
            "  after two cycles: working set {0:F1} MB (peak {1:F1} MB), private bytes {2:F1} MB, CPU time {3:F1} s, threads {4}, handles {5}",
            end.WorkingSet / 1048576.0, end.PeakWorkingSet / 1048576.0, end.PrivateBytes / 1048576.0, end.CpuMs / 1000.0, end.Threads, end.Handles));

        Log("");
        Log("-- 14. Dispose --");
        _engine.Dispose();
        _engine = null;
        Log("  AirPlayEngine.Dispose() completed; host window will now be destroyed.");
        Check(true, "Dispose() completed without throwing");

        Log("");
        Log("LIMITATIONS OF THIS TEST: No iPhone/iPad/Mac was available, so no real AirPlay session, audio decode/playback,");
        Log("track metadata, cover art, PIN flow, or mirroring-audio path was exercised. Only the receiver-side startup,");
        Log("advertisement, listening sockets, lifecycle, configuration and invisibility were verified.");
    }

    // ---------------------------------------------------------- event handlers

    private static void OnStateChanged(object? sender, AirPlayStateChangedEventArgs e)
    {
        Log($"[event] StateChanged: {e.State} (serverError={e.Error})" + (e.Message is null ? "" : $" - {e.Message}"));
    }

    private static void OnConnectionChanged(object? sender, AirPlayConnectionChangedEventArgs e)
    {
        Log($"[event] ConnectionChanged: connected={e.Connected}, device='{e.DeviceName}'");
    }

    private static void OnTrackChanged(object? sender, AirPlayTrackChangedEventArgs e)
    {
        Log($"[event] TrackChanged: '{e.Track}'");
    }

    private static void OnCoverArtChanged(object? sender, AirPlayCoverArtChangedEventArgs e)
    {
        Log($"[event] CoverArtChanged: {e.CoverArt?.Length ?? 0} bytes");
    }

    private static void OnVideoSizeChanged(object? sender, AirPlayVideoSizeChangedEventArgs e)
    {
        Log($"[event] VideoSizeChanged: {e.Width}x{e.Height}");
    }

    private static void OnPinRequested(object? sender, AirPlayPinRequestedEventArgs e)
    {
        Log($"[event] PinRequested: generation={e.Generation}, remote='{e.RemoteAddress}', pin='{e.Pin}'");
    }

    private static void OnPinClosed(object? sender, AirPlayPinClosedEventArgs e)
    {
        Log($"[event] PinClosed: generation={e.Generation}");
    }

    private static void OnSenderPausedChanged(object? sender, AirPlaySenderPausedChangedEventArgs e)
    {
        Log($"[event] SenderPausedChanged: paused={e.Paused}");
    }

    private static void OnKeyDown(object? sender, AirPlayKeyDownEventArgs e)
    {
        Log($"[event] KeyDown: vk={e.VirtualKey}, modifiers={e.Modifiers}");
    }

    private static void OnDoubleClicked(object? sender, EventArgs e)
    {
        Log("[event] DoubleClicked");
    }

    private static void OnVolumeChanged(object? sender, AirPlayVolumeChangedEventArgs e)
    {
        Log($"[event] VolumeChanged: volume={e.Volume}, muted={e.IsMuted}");
    }

    // ------------------------------------------------------------- test helpers

    private static void Wait(int milliseconds)
    {
        long end = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < end)
        {
            PumpMessages();
            try
            {
                _engine?.RefreshStats();
            }
            catch
            {
                // A disposed engine (during cleanup) must not fail the wait helper.
            }
            Thread.Sleep(40);
        }
        PumpMessages();
    }

    private static bool WaitForState(AirPlayState target, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            PumpMessages();
            _engine!.RefreshStats();
            if (_engine.State == target) return true;
            if (target == AirPlayState.Running && _engine.State == AirPlayState.Faulted) return false;
            Thread.Sleep(100);
        }
        PumpMessages();
        _engine!.RefreshStats();
        return _engine.State == target;
    }

    private static void LogStats(string label, AirPlayStats s)
    {
        Log($"  {label}: state={_engine?.State}, serverState={s.ServerState}, serverError={s.ServerError}, renderer='{s.Renderer}', video={s.VideoWidth}x{s.VideoHeight}, targetFps={s.TargetFps}, audioStreamRate={s.AudioStreamRate}, audioDeviceRate={s.AudioDeviceRate}, connected={_engine?.IsConnected}, remoteControl={s.RemoteControlAvailable}");
    }

    private static string FormatRecord(DnsRecord r) =>
        $"[{r.Section}] {r.Name} {r.TypeName} ttl={r.Ttl} {r.Data}";

    private static void Check(bool ok, string what)
    {
        lock (LogLock)
        {
            if (ok) _pass++;
            else _fail++;
            string line = $"  [{(ok ? "PASS" : "FAIL")}] {what}";
            Console.WriteLine(line);
            Evidence.AppendLine(line);
        }
    }

    private static void Log(string line)
    {
        lock (LogLock)
        {
            Console.WriteLine(line);
            Evidence.AppendLine(line);
        }
    }

    private static void WriteEvidence()
    {
        try
        {
            string? directory = Path.GetDirectoryName(_evidencePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            lock (LogLock)
            {
                File.WriteAllText(_evidencePath, Evidence.ToString(), new UTF8Encoding(false));
            }
            Console.WriteLine($"evidence written: {_evidencePath}");
        }
        catch (Exception ex)
        {
            Console.WriteLine("evidence write failed: " + ex.Message);
            _fail++;
        }
    }

    private static ResourceSample SampleProcess()
    {
        using Process process = Process.GetCurrentProcess();
        process.Refresh();
        return new ResourceSample(
            Environment.TickCount64,
            process.WorkingSet64,
            process.PrivateMemorySize64,
            process.PeakWorkingSet64,
            process.TotalProcessorTime.TotalMilliseconds,
            process.Threads.Count,
            process.HandleCount);
    }

    private static (string Output, int ExitCode) RunCapture(string fileName, string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using Process? process = Process.Start(psi);
            if (process is null) return ("", -1);
            string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            bool exited = process.WaitForExit(15000);
            return (output, exited ? process.ExitCode : -1);
        }
        catch (Exception ex)
        {
            return ("ERROR: " + ex.Message, -1);
        }
    }

    private static List<NetLine> GetNetstat()
    {
        (string output, _) = RunCapture("netstat.exe", "-ano");
        var result = new List<NetLine>();
        foreach (string rawLine in output.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;
            string[] tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 4) continue;

            if (tokens[0] == "TCP" && tokens.Length >= 5 && int.TryParse(tokens[4], out int tcpPid))
            {
                int colon = tokens[1].LastIndexOf(':');
                if (colon >= 0 && int.TryParse(tokens[1][(colon + 1)..], out int localPort))
                {
                    result.Add(new NetLine("TCP", tokens[1], localPort, tokens[2], tokens[3], tcpPid, line));
                }
            }
            else if (tokens[0] == "UDP" && tokens.Length >= 4 && int.TryParse(tokens[3], out int udpPid))
            {
                int colon = tokens[1].LastIndexOf(':');
                if (colon >= 0 && int.TryParse(tokens[1][(colon + 1)..], out int localPort))
                {
                    result.Add(new NetLine("UDP", tokens[1], localPort, tokens[2], "", udpPid, line));
                }
            }
        }
        return result;
    }

    // ------------------------------------------------------------- host window

    private static bool CreateHostWindow(bool visible)
    {
        nint instance = GetModuleHandleW(null);
        _wndProc = WndProcCallback; // keep the delegate alive while the window class exists
        var wc = new WNDCLASS
        {
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = instance,
            lpszClassName = HostClassName,
        };
        ushort atom = RegisterClassW(ref wc);
        if (atom == 0)
        {
            Log($"  RegisterClassW failed: Win32 error {Marshal.GetLastWin32Error()}");
            return false;
        }
        _hostRegistered = true;

        // Default: WS_POPUP top-level window without WS_VISIBLE, far offscreen.
        // With --visible-host the window is shown on purpose; AirPlayCore still keeps
        // its own video child hidden (the child has no WS_VISIBLE and AirPlayCore never
        // shows it — only the optional clean-feed window is shown via SDL).
        uint style = WS_POPUP | WS_CLIPCHILDREN | (visible ? WS_VISIBLE : 0);
        _hostHwnd = CreateWindowExW(0, HostClassName, HostWindowTitle, style,
            visible ? 80 : -32000, visible ? 80 : -32000, visible ? 320 : 64, visible ? 180 : 64, 0, 0, instance, 0);
        if (_hostHwnd == 0)
        {
            Log($"  CreateWindowExW failed: Win32 error {Marshal.GetLastWin32Error()}");
            return false;
        }
        return true;
    }

    private static void Cleanup()
    {
        if (_engine != null)
        {
            try
            {
                _engine.Dispose();
            }
            catch (Exception ex)
            {
                Log("cleanup: engine dispose failed: " + ex.Message);
            }
            _engine = null;
        }
        if (_hostHwnd != 0)
        {
            DestroyWindow(_hostHwnd);
            _hostHwnd = 0;
        }
        if (_hostRegistered)
        {
            UnregisterClassW(HostClassName, GetModuleHandleW(null));
            _hostRegistered = false;
        }
    }

    private static void PumpMessages()
    {
        while (PeekMessageW(out MSG msg, 0, 0, 0, PM_REMOVE))
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    private static nint WndProcCallback(nint hwnd, uint message, nuint wParam, nint lParam) =>
        DefWindowProcW(hwnd, message, wParam, lParam);

    private static List<WindowInfo> EnumerateProcessWindows(int pid)
    {
        var result = new List<WindowInfo>();
        var seen = new HashSet<nint>();

        void Add(nint handle, bool isChild)
        {
            if (!seen.Add(handle)) return;
            GetWindowRect(handle, out RECT rect);
            result.Add(new WindowInfo(isChild, handle, IsWindowVisible(handle), GetClassString(handle), GetTextString(handle), rect));
        }

        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint owner);
            if (owner != (uint)pid) return true;
            Add(hwnd, false);
            EnumChildWindows(hwnd, (child, _) =>
            {
                Add(child, true);
                return true;
            }, 0);
            return true;
        }, 0);

        return result;
    }

    private static string GetClassString(nint hwnd)
    {
        var sb = new StringBuilder(256);
        GetClassNameW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string GetTextString(nint hwnd)
    {
        var sb = new StringBuilder(256);
        GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    // ------------------------------------------------------------- CLI & types

    private sealed class Cli
    {
        public string Runtime { get; private set; } = "";
        public string Evidence { get; private set; } = "";
        public string Name { get; private set; } = "iPhone Audio Bridge";
        public int IdleSeconds { get; private set; } = 3;
        public bool Rename { get; private set; } = true;
        public bool Restart { get; private set; } = true;
        public bool VisibleHost { get; private set; }

        public static Cli Parse(string[] args)
        {
            var cli = new Cli
            {
                Runtime = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "runtime")),
                Evidence = Path.Combine(AppContext.BaseDirectory, "evidence.txt"),
            };
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--runtime" when i + 1 < args.Length:
                        cli.Runtime = Path.GetFullPath(args[++i]);
                        break;
                    case "--evidence" when i + 1 < args.Length:
                        cli.Evidence = Path.GetFullPath(args[++i]);
                        break;
                    case "--name" when i + 1 < args.Length:
                        cli.Name = args[++i];
                        break;
                    case "--idle-seconds" when i + 1 < args.Length:
                        cli.IdleSeconds = int.Parse(args[++i], CultureInfo.InvariantCulture);
                        break;
                    case "--no-rename":
                        cli.Rename = false;
                        break;
                    case "--no-restart":
                        cli.Restart = false;
                        break;
                    case "--visible-host":
                        cli.VisibleHost = true;
                        break;
                }
            }
            return cli;
        }
    }

    private sealed record NetLine(string Proto, string Local, int LocalPort, string Foreign, string State, int Pid, string Raw);

    private sealed record ResourceSample(long Ms, long WorkingSet, long PrivateBytes, long PeakWorkingSet, double CpuMs, int Threads, int Handles);

    private sealed record WindowInfo(bool IsChild, nint Handle, bool Visible, string ClassName, string Title, RECT Rect)
    {
        public bool IsConsole =>
            ClassName is "ConsoleWindowClass" or "CASCADIA_HOSTING_WINDOW_CLASS" or "PseudoConsoleWindow";

        public string Describe() =>
            $"{(IsChild ? "child" : "top  ")} hwnd=0x{Handle:X}, visible={Visible}, class='{ClassName}', title='{Title}', rect=({Rect.Left},{Rect.Top})-({Rect.Right},{Rect.Bottom}){(IsConsole ? " [console host]" : "")}";
    }

    // --------------------------------------------------------------- Win32 interop

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private delegate nint WndProc(nint hwnd, uint message, nuint wParam, nint lParam);

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectoryW(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint GetModuleHandleW(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassW(ref WNDCLASS wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DefWindowProcW(nint hwnd, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool PeekMessageW(out MSG msg, nint hwnd, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG msg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DispatchMessageW(ref MSG msg);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClassW(string className, nint instance);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint parent, EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint hwnd, StringBuilder buffer, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint hwnd, StringBuilder buffer, int capacity);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out RECT rect);
}
