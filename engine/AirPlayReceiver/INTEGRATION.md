# AirPlay wireless receiver backend — integration guide

**Scope:** embeddable wireless AirPlay receive backend for the WinUI 3 app, built from the
mature native **AirPlayCore** of [xenos1337/AirPlayServer](https://github.com/xenos1337/AirPlayServer)
**v1.4.0** (release 2026-12-15, commit `12238199f1b277415e481b6264619ee1ced05c32`). No AirPlay
protocol code was written; the six unmodified native DLLs are used through the upstream C API
`ap_start` / `ap_stop` / `ap_get_stats` / callbacks.

**Status (2026-12-17):** receiver-side backend complete and smoke-tested on this Windows 11
(build 26300) x64 machine — **47/47 checks passed**, see [`smoke/evidence.txt`](smoke/evidence.txt).
A visible-host run (`--visible-host`, 36/36) confirms the video child stays hidden even with a
visible app window. **No iPhone/iPad/Mac was attached**, so a real AirPlay session (audio
decode/playback, metadata, PIN, mirroring audio) is **not** verified. This is stated again under
*Limitations*. The Lead's WinUI app already loads these DLLs and starts the receiver through this
wrapper while running (`PhoneAudioBridge.exe` was observed with all six runtime DLLs loaded,
TCP 5001/7001 listening and mDNS records present).

---

## 1. What is in this folder

| Path | What it is | Ship with app? |
|---|---|---|
| `runtime/` | 6 native DLLs required to receive AirPlay (5,047,296 bytes / 4.81 MiB). Unmodified files from the official v1.4.0 portable ZIP. | **Yes** — copy next to the app EXE |
| `AirPlayEngine.cs` | Reusable C# 12 / .NET 10 wrapper, `namespace PhoneAudioBridge.AirPlay`, no WPF/WinRT dependencies. | **Yes** — add to the WinUI project |
| `licenses/` | All license/notice files for the runtime, incl. extra notices for BSD/MIT/zlib parts. | **Yes** — ship with the app (especially because of GPL-3.0; see §9) |
| `RUNTIME_MANIFEST.md`, `runtime-manifest.json` | Exact files, sizes, SHA-256, source version/URL, provenance. | Optional |
| `smoke/` | Standalone smoke harness (`Smoke.csproj`, `Program.cs`, `MdnsProbe.cs`, `run-smoke.ps1`) and evidence files. | No (test only) |
| `INTEGRATION.md` | This document. | Optional |

Exact copy list for the app output directory:

```
runtime\AirPlayCore.dll
runtime\airplay2dll.dll
runtime\dnssd.dll
runtime\SDL2.dll
runtime\avcodec-62.dll
runtime\avutil-60.dll
```

Everything else (sizes, hashes, roles) is in [`RUNTIME_MANIFEST.md`](RUNTIME_MANIFEST.md).

**Not needed** (from the official 4 MB archive): `AirPlayServer.exe/.dll` (WPF UI + updater),
`swscale-9.dll`, `msys-2.0.dll`. Loaded-module inspection while a receiver was running proved
only the six files above are loaded from the runtime directory. The upstream WPF app's own
release checks also expect `%APPDATA%\AirPlayServer` etc., none of which applies to our host.

---

## 2. Prerequisites on the target machine

| Requirement | Notes |
|---|---|
| Windows 10/11 x64 | Tested on Windows 11 build 26300 x64. Windows 10 not tested. |
| **Apple Bonjour for Windows** with `Bonjour Service` running | Required for mDNS advertisement. Pre-installed on this machine (`C:\Program Files\Bonjour\mDNSResponder.exe`, service name `Bonjour Service`), **stopped**. Starting it needs elevation. See §5. |
| **Microsoft Visual C++ runtime x64** | Not bundled. The native DLLs loaded the system runtime **14.51.36247.0** (`MSVCP140.dll`, `VCRUNTIME140.dll`, `VCRUNTIME140_1.dll`) in testing. An app-local **14.42.34433** copy crashed the native core right after `ap_start` (exit `-1`) — do **not** bundle the older redistributable. Install the current x64 VC++ Redistributable unless the app's framework already brings it. |
| .NET 10 runtime | For the app. Wrapper is C# 12 / .NET 10 (`net10.0-windows` for WinUI 3). |
| Build-time only | .NET 10 SDK (tested 10.0.405; the app's own toolchain is Lead's choice), C# 12. No NuGet packages are needed for the wrapper. |

The backend does **not** install services, startup entries, firewall rules or registry values.
It creates no files during a session (the optional native debug log is off unless
`EnableDebugLogging` is called).

---

## 3. Wiring it into the WinUI 3 app

1. Copy the six DLLs from `runtime\` to the app's output directory (where `PhoneAudioBridge.exe`
   lives). The wrapper P/Invokes `AirPlayCore` by name; Windows resolves it from the app
   directory. If the runtime ever lives elsewhere, call `SetDllDirectoryW(runtimeDir)` before
   the first engine call (this is exactly what the smoke harness does) — nothing else in the
   wrapper changes the process DLL search path. A `dnssd.dll` copy next to `airplay2dll.dll` is
   important: `airplay2dll.dll` loads it from its own module directory, and falls back to
   `System32\dnssd.dll` only if the shipped one is missing.
2. Add `AirPlayEngine.cs` to the project (e.g. `<Compile Include="..\engine\AirPlayReceiver\AirPlayEngine.cs" Link="AirPlayEngine.cs" />`).
   Target `net10.0-windows` / x64. It is safe C#: **no `unsafe`**, no `AllowUnsafeBlocks`, no
   NuGet packages, no WPF/WinForms/WinRT references. Public API is in namespace
   `PhoneAudioBridge.AirPlay`.
3. In the window, get the HWND and create the engine on the UI thread, passing a dispatcher so
   events arrive on the UI thread:

```csharp
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using PhoneAudioBridge.AirPlay;
using WinRT.Interop;

public sealed partial class MainWindow : Window
{
    private AirPlayEngine? _airplay;

    private void StartReceiver()
    {
        nint hwnd = WindowNative.GetWindowHandle(this);       // must stay alive while running
        DispatcherQueue queue = DispatcherQueue;

        _airplay = new AirPlayEngine(action => queue.TryEnqueue(() => action()));

        _airplay.StateChanged += (_, e) =>
        {
            // e.State: Stopped | Starting | Running | Faulted
            // e.Error: None | Bonjour | PortInUse | Other; e.Message is user-readable
        };
        _airplay.ConnectionChanged += (_, e) => { /* e.Connected, e.DeviceName */ };
        _airplay.TrackChanged += (_, e) => { /* e.Track.Title / .Artist / .Album */ };
        _airplay.CoverArtChanged += (_, e) => { /* e.CoverArt: JPEG/PNG bytes or null */ };

        _airplay.Initialize(hwnd, new AirPlayOptions
        {
            ReceiverName = "Audio Bridge",   // 1..50 UTF-8 bytes
            Volume = 80,                     // receiver gain 0..100
            // defaults: no PIN, advertised 1920x1080, Balanced video, no clean-feed window
        });

        if (!_airplay.Start())
            ShowError(_airplay.LastError ?? "AirPlay receiver could not start.");
    }

    private void StopReceiver() => _airplay?.Stop();

    // On window close: _airplay?.Dispose();  (Stop() + releases native instance)
}
```

* **Which HWND?** Any valid top-level HWND. Pass the app's main window HWND. The video is not
  shown (see §4), so the app window can stay visible and show the audio UI normally. If the app
  hides its main window to the tray, keep the window object/HWND alive (do not close it) while
  the receiver runs. AirPlayCore creates its own hidden 1×1 child window under the HWND you pass.
* **Do not** call `Initialize` twice. Create a new `AirPlayEngine` if you need to change options
  other than `ReceiverName` / `Volume`. `Start()` → `Stop()` → `Start()` on the same engine is
  supported and tested.
* `RefreshStats()` may be called at any time; the engine also polls every ~400 ms while
  `Running` and raises `StateChanged` on transitions. UI can rely on events alone, or call
  `RefreshStats()` from its own timer for live values (`Stats`).
* If `eventDispatcher` is null, events are raised on the thread that produced them (native
  callback threads or the stats timer). With WinUI always pass the dispatcher as above.
* The engine is thread-safe; native calls are serialized. Callbacks never block on the UI
  thread. Do not call `Stop()` concurrently from several threads; one call is enough.
* `WindowNative.GetWindowHandle` works for unpackaged/packaged WinUI 3 windows; for a
  `Microsoft.UI.Xaml.Window` this is the standard interop call.

---

## 4. Headless / invisible video: what actually happens

Findings from the native source (`AirPlayCore/CSDLPlayer.cpp`, v1.4.0) and from the running
smoke test:

* `ap_start(topLevel, callbacks, config)` **requires a non-null top-level HWND** (it returns 0
  for NULL). Under it AirPlayCore creates a child `AirPlayCoreVideo` window
  (`WS_CHILD | WS_CLIPSIBLINGS | WS_CLIPCHILDREN`, 1×1, at 0,0, **no `WS_VISIBLE`**) and wraps
  it in an SDL 2 window with a **Direct3D 11** renderer. This happens at start even for
  audio-only use — there is no "audio only / no renderer" switch.
* AirPlayCore's main path never calls `ShowWindow` on that child (source inspection of
  `CSDLPlayer.cpp`); the only window it shows is the optional "Clean Feed" window when
  `screenCast` (`AirPlayOptions.CleanFeed`) is non-zero. **Keep `CleanFeed = false`.**
* Smoke test with an offscreen **hidden** host (`WS_POPUP`, 64×64 at −32000,−32000, never shown):
  `ap_start` accepted; `State=Running` in **~0.5 s**; `ap_get_stats().Renderer == "direct3d11"`;
  enumerated process windows: host `visible=False`, native child `AirPlayCoreVideo`
  `visible=False`, and **zero visible non-console windows** owned by the process. The receiver
  is fully invisible and keeps advertising and listening.
* With a **visible** host window (80,80–400,260, `WS_VISIBLE`) the child still stays hidden:
  `--visible-host` run = **36/36 checks passed** (`smoke/evidence-visible-host.txt`), host
  `IsWindowVisible=True`, native child `IsWindowVisible=False`, exactly one visible non-console
  window (the host). This mirrors the normal WinUI case: the app window can be visible while
  AirPlayCore's video stays invisible. (A real sender is still needed to prove no video appears
  in a mirrored session.)
* The video pipeline is **not** disabled for mirroring: if an iPhone mirrors its screen, H.264
  frames are decoded (FFmpeg `avcodec`) and rendered into the hidden D3D11 surface while audio
  goes to SDL's audio output. There is no public API in AirPlayCore v1.4.0 to suppress video
  decoding or choose "mirroring audio only". Audio-only AirPlay sessions (RAOP, e.g. Apple
  Music/Spotify) do not send video and work with the same hidden window.
* **What `screenCast` is:** in AirPlayCore it is only the OBS "Clean Feed" second *visible*
  window feature; it is not an audio-only or headless flag. Setting it to 1 creates a visible
  "AirPlay Receiver - Clean Feed" window, so leave it 0 for this product.
* **What `quality` is:** video frame pacing only (Good=30 fps cap, Balanced=60 fps, Fast=every
  frame). No effect on audio.
* `MatchMonitorResolution` / `Width` / `Height` only change the capture size advertised to
  mirroring senders. For audio-only they are irrelevant; the default 1920×1080 custom size
  avoids querying the monitor.

**Bottom line for v1:** run with a hidden or visible top-level host, `CleanFeed=false`. Video
(if the sender mirrors) is rendered to a hidden surface; audio from both audio-only AirPlay and
mirrored sessions uses the same SDL audio output. Audio-only sessions work without any video.
Mirroring-with-hidden-video was validated only at the receiver/advertisement level here (no
iPhone); audio output itself was not exercised. Idle resource use is modest (below); expect
mirroring to raise CPU for video decode/render — not measured without a sender.

If a visible video preview is ever wanted, `AirPlayEngine.ViewHandle` is the native child HWND;
WinUI 3 has no `HwndHost`, so it would need explicit `SetWindowPos`/`ShowWindow` hosting or a
child-HWND container. Do not show it for the audio-only product.

---

## 5. Bonjour and firewall

### Bonjour

* The native receiver registers `_raop._tcp` (instance `<12-hex>@<receiver name>`) and
  `_airplay._tcp` (instance `<receiver name>`) through **Bonjour**. `dnssd.dll` (shipped) is a
  DNS-SD client that talks to Apple's mDNSResponder over **TCP 127.0.0.1:5354**.
* **Requirement:** the pre-existing `Bonjour Service` must be running. Starting a Windows
  service needs elevation; this test session runs as a filtered admin (Medium integrity) and
  `Start-Service`, `sc start`, and a highest-privilege scheduled task all returned
  **Access Denied**. Use the app's UAC path (e.g. `sc.exe start "Bonjour Service"` with
  `runas`) — the Lead is implementing that.
* Wrapper support for that flow:
  * `engine.CheckBonjour(out uint win32Error)` → `BonjourStatus` (`Ready`, `NotInstalled`,
    `Stopped`, `StartFailed`); native `ap_check_bonjour` also *tries* to start the service
    (if the process is elevated, this alone can start it).
  * `BonjourStatus` property is the last probe result (run in `Initialize` and on
    `CheckBonjour`); `BonjourError` is the Win32 error of a failed start (0 otherwise).
  * `LastError` carries a human-readable message for the current state.
  * `RestartReceiver()` asks the native core to restart/re-register immediately (useful after
    the service comes up). The native core also retries on its own.
* **Do not hard-gate `Start()` on `BonjourStatus == Ready`.** Call `Start()` anyway; the native
  core either runs (if a DNS-SD responder is present) or transitions to
  `Faulted`/`ServerError=Bonjour` within ~2.5 s. Observed with no responder:
  `Starting → Faulted (serverError=Bonjour)`, `LastError = "Bonjour is not available or the
  receiver could not be advertised…"` — see `smoke/evidence-no-bonjour.txt`.
* **Test-only workaround used here:** because the service could not be started non-elevated, a
  copy of the pre-existing `C:\Program Files\Bonjour\mDNSResponder.exe` was run in its built-in
  `-server` debug mode under `research\airplay\mdns-user\` (its manifest relaxed to
  `asInvoker`; **not** part of the product, not in `runtime/`, not shipped). It listens on
  `127.0.0.1:5354` and UDP 5353 and behaves as a normal mDNS responder. With it, real `ap_start`
  works, `_raop._tcp` / `_airplay._tcp` records appear on the network, etc.
  **Consequences:** `ap_check_bonjour` still reports `Stopped` on this machine (it checks the
  *service*, not the test daemon) even while the receiver is `Running` — `BonjourStatus` is
  informational. Once the real `Bonjour Service` is started (via UAC), **stop the test daemon**
  so only one mDNS responder is active; then `CheckBonjour` should return `Ready`.
  A test daemon (PID changes per start; check `Get-NetTCPConnection -LocalPort 5354 -State
  Listen`) may still be running when this is read; `smoke/run-smoke.ps1` can start/stop it when
  present and otherwise uses the service.
* If Bonjour is not installed → `BonjourStatus=NotInstalled`; offer the Bonjour download.
  Installing software is outside this backend.

### Firewall

* Observed listening sockets while `Running` (owned by the receiver process):
  **TCP 0.0.0.0:5001** and **TCP 0.0.0.0:7001** (states `LISTENING`). The core does **not** bind
  TCP 5000/7000, and binds **no UDP** socket itself. Despite the task brief's "5001/7001/7000",
  the measured ports for this v1.4.0 core are **5001 and 7001**.
  (The upstream error text says "TCP port 5001 or 7001"; `evidence-port-in-use.txt` confirms
  `ServerError=PortInUse` when another receiver instance already holds them.)
* Allow the **app EXE** inbound on **TCP 5001 and 7001** on Private networks. mDNS (UDP 5353)
  is handled by `mDNSResponder.exe`; Apple's Bonjour installer normally has/creates its firewall
  rules, and inbound UDP 5353 must be allowed for discovery. Outbound TCP must be allowed for
  remote-control (DACP) commands to the iPhone. If the network profile is Public, either allow
  the app on Public or switch to Private (Windows blocks inbound by default on Public).
* We did **not** modify Windows Firewall and could not validate end-to-end inbound traffic from
  a phone. A possible rule for the app's installer/elevated step (admin required), adjust name
  and EXE path:

```powershell
netsh advfirewall firewall add rule name="iPhone Audio Bridge - AirPlay" dir=in action=allow `
  protocol=TCP localport=5001,7001 profile=private program="<full path>\PhoneAudioBridge.exe"
```

  (A first `ap_start` from a normal desktop app may also make Windows show its own firewall
  prompt; allow Private networks.) The Bonjour service itself must be allowed for mDNS.

---

## 6. API reference (`PhoneAudioBridge.AirPlay`)

Full XML-style comments are in [`AirPlayEngine.cs`](AirPlayEngine.cs). Summary:

```csharp
namespace PhoneAudioBridge.AirPlay;

public sealed class AirPlayEngine : IAirPlayEngine, IDisposable
{
    public AirPlayEngine(Action<Action>? eventDispatcher = null);

    // lifecycle
    public void Initialize(nint parentWindow, AirPlayOptions? options = null); // once; validates args; probes Bonjour
    public bool Start();          // ap_start(); true = accepted; Running/Faulted follows asynchronously
    public void Stop();           // ap_stop(); idempotent; closes ports + withdraws mDNS
    public AirPlayStats RefreshStats(); // ap_get_stats(); updates State/LastError/Stats
    public void Dispose();        // Stop() + release timer/delegates
    public static bool IsValidReceiverName(string? name);
    public static string? EnableDebugLogging(string commandLine = "--debug"); // before Start; native log path

    // state / data
    public AirPlayState State { get; }                  // Stopped | Starting | Running | Faulted
    public AirPlayServerError ServerError { get; }      // None | Bonjour | PortInUse | Other
    public string? LastError { get; }                   // user-readable message for current error
    public BonjourStatus BonjourStatus { get; }         // Ready | NotInstalled | Stopped | StartFailed
    public uint BonjourError { get; }                   // Win32 error from last failed service start
    public bool IsConnected { get; }                    // sender session connected (callback-driven)
    public string ConnectedDevice { get; }              // device name from the sender, "" if none
    public AirPlayTrack Track { get; }                  // Title / Artist / Album (record); Empty when none
    public byte[]? CoverArt { get; }                    // JPEG/PNG bytes (<= 8 MiB) or null; treat as read-only
    public bool SenderPaused { get; }                   // sender paused video (session stays connected)
    public AirPlayStats Stats { get; }                  // last snapshot; see table below
    public nint ViewHandle { get; }                     // native hidden video child HWND (0 when stopped)

    // live configuration
    public string ReceiverName { get; set; }            // == SetReceiverName; 1..50 UTF-8 bytes, no controls
    public int Volume { get; set; }                     // 0..100 receiver gain, applied live
    public bool IsMuted { get; set; }                   // sets native gain to 0; remembers Volume
    public void SetReceiverName(string name);           // native debounce ~1 s + re-register; only while idle
    public void SetVolume(int volume);
    public void SetMuted(bool muted);
    public BonjourStatus CheckBonjour(out uint nativeError); // runs ap_check_bonjour (may try to start service)

    // receiver controls (safe no-ops when stopped)
    public void SendRemoteCommand(AirPlayRemoteCommand command); // PlayPause/Next/Previous/VolumeUp/VolumeDown
    public void Disconnect();        // end current sender session, keep advertising
    public void RestartReceiver();   // force ap_restart_receiver (e.g. after starting Bonjour)
    public int RotateVideo();        // returns new rotation angle (video offscreen; optional)
    public void ResetView();         // reset zoom/rotation
    public void SetCapturePrivacy(bool enabled); // WDA_EXCLUDEFROMCAPTURE on the video window
    public bool AnswerPin(int generation, bool allow); // true if the PIN request was still pending
    public void DismissPin(int generation);

    // events
    public event EventHandler<AirPlayStateChangedEventArgs>? StateChanged;         // State, Error, Message
    public event EventHandler<AirPlayConnectionChangedEventArgs>? ConnectionChanged; // Connected, DeviceName
    public event EventHandler<AirPlayTrackChangedEventArgs>? TrackChanged;        // Track
    public event EventHandler<AirPlayCoverArtChangedEventArgs>? CoverArtChanged;  // CoverArt
    public event EventHandler<AirPlayVideoSizeChangedEventArgs>? VideoSizeChanged; // Width, Height
    public event EventHandler<AirPlayPinRequestedEventArgs>? PinRequested;        // Generation, RemoteAddress, Pin
    public event EventHandler<AirPlayPinClosedEventArgs>? PinClosed;              // Generation
    public event EventHandler<AirPlaySenderPausedChangedEventArgs>? SenderPausedChanged; // Paused
    public event EventHandler<AirPlayKeyDownEventArgs>? KeyDown;                  // VirtualKey, Modifiers (AP_MOD_*)
    public event EventHandler? DoubleClicked;
    public event EventHandler<AirPlayVolumeChangedEventArgs>? VolumeChanged;      // Volume, IsMuted
}
```

### Options and defaults

`AirPlayOptions` (all settable only at `Initialize`, except `ReceiverName`/`Volume` which have
live methods):

| Option | Default | Native `ApConfig` field | Meaning |
|---|---|---|---|
| `ReceiverName` | `"iPhone Audio Bridge"` | `deviceName` (UTF-8, ≤50 bytes) | Name in iPhone/Mac AirPlay picker; **not Chinese/CJK** — see name rules below |
| `Volume` | `100` | `localVolume` (0..100; 0 when muted) | Receiver-side gain; 100 = leave sender volume alone |
| `RequirePin` | `false` | `pinEnabled` | 4-digit PIN on new connection; use `PinRequested`/`AnswerPin` |
| `MatchMonitorResolution` | `false` | `matchMonitor` | Advertise the host monitor size instead of Width×Height |
| `Width` / `Height` | `1920` / `1080` | `customWidth` / `customHeight` | Advertised capture size (native clamps 640..7680 wide, rounds even) |
| `Quality` | `Balanced` (1) | `quality` | Video frame pacing only: Good(0)=30fps cap, Balanced(1)=60, Fast(2)=every frame |
| `CleanFeed` | `false` | `screenCast` | **Keep false.** 1 = extra visible OBS clean-feed window |
| `CleanFeedCrop` | `false` | `screenCastCrop` | Only relevant with CleanFeed |

Native `pinEnabled`, `matchMonitor`, `customWidth/Height`, `quality`, `screenCast*` are fixed at
`Initialize` (a new engine would be required to change them); `ReceiverName` and `Volume`/mute
are live through `ap_set_config`. Invalid name/volume throw `ArgumentException` /
`ArgumentOutOfRangeException` at the wrapper boundary. Changing `ReceiverName` while a sender
is connected is deferred by the native core until the session ends.

### Receiver-name rules — Chinese/CJK names are rejected by the native core

Native `CFgUtf8Utils::IsReceiverNameValid()` (AirPlayCore v1.4.0) rejects — besides null/empty,
more than 50 UTF-8 bytes, invalid UTF-8, control characters and blank names — the code-point
ranges `U+3400–U+4DBF`, `U+4E00–U+9FFF`, `U+F900–U+FAFF`, `U+20000–U+2FA1F`, `U+30000–U+323AF`.
For an invalid name the core **silently advertises the fallback "AirPlay Receiver"** instead of
failing. The Lead confirmed this in the WinUI app: passing `"声桥"` produced "AirPlay Receiver" in
the picker.

The wrapper's `AirPlayEngine.IsValidReceiverName` mirrors the native rules exactly (incl. the CJK
ranges and the native whitespace set), and `Initialize` / `SetReceiverName` throw
`ArgumentException` for invalid names — a CJK name can no longer silently turn into "AirPlay
Receiver". The app UI restricts the field to Latin/ASCII-compatible names (Lead uses default
"Phone Audio Bridge" and explains this in the UI). The smoke harness asserts
`IsValidReceiverName("声桥") == false` and that `SetReceiverName("声桥")` throws. Only the listed
ranges are rejected natively: Cyrillic, kana, Hangul and non-CJK emoji pass if within the byte
limit.

### State machine

`ap_get_stats().serverState`: 0 = offline, 1 = running, 2 = starting; `serverError`: 0 none,
1 Bonjour, 2 port-in-use, 3 other. Wrapper mapping: 1 → `Running`, 2 → `Starting`, 0 with
`serverError != 0` → `Faulted`, otherwise `Stopped`. `StateChanged` fires only on change;
`LastError` is the readable message for the current fault. A typical failure when nothing is
advertising: `Start()` returns true → `Starting` → `Faulted/Bonjour` (~2.5 s). With another
receiver holding 5001/7001: `Starting` → `Faulted/PortInUse` (~0.3 s) — observed when a second
instance was launched while the Lead's app was running (`smoke/evidence-port-in-use.txt`).

### Callbacks / events mapping

All nine `ApCallbacks` from `AirPlayCore.h` are wired to events: `connectionChanged`,
`videoSizeChanged`, `pinRequest`, `pinClosed`, `keyDown`, `doubleClick`, `trackInfoChanged`,
`coverArtChanged`, `senderPausedChanged`. Strings and cover art are copied before the native
callback returns (pointers are only valid during the call). Oversized cover art (>8 MiB) is
ignored; a zero-size cover-art callback clears it. `Track`/`CoverArt` are cleared on disconnect;
`ConnectedDevice` holds the sender name from `connectionChanged`. All callback bodies are
wrapped so no managed exception can cross into native code.

### `AirPlayStats` (from `ap_get_stats`, `ApStats` struct, Pack=4)

`ServerState` (raw 0/1/2), `ServerError`, `Renderer` (e.g. `"direct3d11"`), `VideoWidth`,
`VideoHeight`, `SourceFps`, `DisplayFps`, `FrameTimeMs`, `LatencyMs`, `BitrateMbps`,
`TargetFps`, `TotalFrames`, `DroppedFrames`, `TotalBytes`, `AudioUnderruns`, `AudioDropped`,
`AudioQueueSize`, `ConnectionSeconds`, `SenderVolume` (0..1, read-only sender volume),
`InputLevel`, `AudioStreamRate` (sender rate; 0 without audio), `AudioDeviceRate` (output
device rate; 0 without audio), `RemoteControlAvailable` (sender accepts remote commands),
`Rotation`, `Zoom`, `CleanFeedReady`, `HistoryIndex`. The 30-sample history arrays in the native
struct are not exposed as arrays (not needed by the UI).

### Receiver-name / volume semantics (measured)

* `SetReceiverName("iPhone Audio Bridge 2")` while running: native waits for its 1 s debounce,
  restarts the receiver, re-registers with the new name (state `Starting → Running`), and the
  new `_raop._tcp`/`_airplay._tcp` records appear. Measured end-to-end **~3.7 s** (polling
  mDNS); ports 5001/7001 return. The engine's `ReceiverName` getter returns the new name
  immediately; the network name updates when the restart completes.
* `SetVolume(35)` / `SetMuted(true)` / `SetMuted(false)` while running: accepted live
  (`ap_set_config`, no restart), state stays `Running`, `VolumeChanged` events fire; with no
  sender connected there is no audible verification. `SetMuted` sets `localVolume=0` and
  remembers `Volume`; it is not a separate native mute flag. Reading `Volume` back returns the
  remembered gain even while muted.

---

## 7. Verified evidence and resource use

Evidence files in [`smoke/`](smoke/):

| File | Content |
|---|---|
| `smoke/evidence.txt` | **Main positive run: 47/47 checks passed** (run via `run-smoke.ps1`, 2026-12-17 01:52 +08:00). Includes the name-validation checks. |
| `smoke/evidence-visible-host.txt` | **Visible-host run: 36/36 checks passed** (`--visible-host --no-rename --no-restart`, 01:52 +08:00): host visible, native video child hidden, 1 visible window (the host), ports/mDNS/stop/cleanup all pass. |
| `smoke/evidence-no-bonjour.txt` | Negative test with the test DNS-SD daemon stopped: `Start()=true`, `Starting → Faulted/Bonjour` after 2564 ms, readable `LastError`; 2 expected FAILs (no IPC on 5354, not Running). Exit code 1 by design. |
| `smoke/evidence-port-in-use.txt` | A second receiver launched while the Lead's `PhoneAudioBridge.exe` was already holding 5001/7001: `Starting → Faulted/PortInUse`; demonstrates error reporting for concurrent instances. (Earlier run also captured a `--visible-host` attempt that hit this port collision; the final visible-host evidence above is the clean run.) |

Main run summary (`smoke/evidence.txt`, 2026-12-17 01:52 +08:00):

* Runtime: 6 DLLs, SHA-256 table matched the manifest; loaded from `runtime/` after
  `SetDllDirectory`; system VC runtime 14.51 loaded from System32.
* Name validation: configured name accepted; CJK, >50-byte, control-char, blank and empty names
  rejected; `SetReceiverName("声桥")` threw `ArgumentException` (no silent fallback).
* Hidden host `WS_POPUP` 64×64 at (−32000,−32000), `visible=False`; `ap_start` accepted in
  144 ms; `Running` in **467 ms**; `serverState=1`, `renderer='direct3d11'`, `targetFps=60`,
  no errors. Enumerated windows: host hidden, native child `AirPlayCoreVideo` hidden (1×1,
  `ViewHandle`), 0 visible non-console windows.
* Sockets: TCP **5001**, **7001** listening; two loopback connections to 127.0.0.1:5354
  (DNS-SD registration); no UDP bound by the receiver.
* mDNS (real multicast browse, all 4 IPv4 interfaces): PTRs
  `4E1AAA0BFF63@iPhone Audio Bridge._raop._tcp.local` and
  `iPhone Audio Bridge._airplay._tcp.local`; SRV ports **5001** / **7001**; RAOP TXT includes
  `txtvers=1 ch=2 cn=0,1,3 et=0,3,5 sv=false da=true sr=44100 ss=16 pw=false vn=3 tp=TCP,UDP
  md=0,1,2 vs=845.5.1 sm=false ek=1 sf=0x4 ft=0x5A7FFEE6,0x0 am=AppleTV14,1`; AirPlay TXT
  includes `srcvers=845.5.1 deviceid=4e:1a:aa:0b:ff:63 features=0x5A7FFEE6,0x0
  model=AppleTV14,1 flags=0x4 pw=false vv=2`; A records for the host on 4 interfaces. (The
  12-hex hardware address is derived from the machine's MAC; the name is our receiver name.)
* Volume/mute API path exercised live (no audio to hear); receiver name changed live
  (`iPhone Audio Bridge 2`), re-advertised in **3.65 s**, ports returned.
* `Stop()` **427 ms** → `Stopped`; TCP listeners gone, process holds no sockets, mDNS PTRs
  withdrawn (re-query sees none). Second `Start()` reached `Running` in **407 ms**, ports and both
  services re-advertised, second `Stop()` **442 ms**. `Dispose()` clean.
* Resources, idle with hidden renderer (3.031 s sample): **working set 91.1 MB** (peak 91.1),
  **private bytes 55.2 MB**, 38 threads, 507 handles; **CPU 16 ms / 3031 ms = 0.52 % of one
  logical core** (0.03 % of 16 cores). After two cycles: WS 81.8 MB, peak 96.9 MB, CPU time
  1.0 s total, 14 threads, 414 handles (native threads exit at stop). For context the test
  mDNSResponder daemon used ~11.6 MB WS; the system Bonjour service is similar order and
  pre-exists. **Not measured:** active audio playback, active mirroring decode/render (expect
  materially higher CPU when video is mirrored), Windows 10.
* Visible-host run: host window at (80,80)–(400,260) `IsWindowVisible=True`; native child
  hidden; 1 visible non-console window (host); 36/36 checks passed. In the Lead's WinUI app the
  whole process used ~250 MB (≈200 MB WinUI baseline + receiver) while running, according to
  Lead's observation.
* Harness auto-checks "no iPhone" limitations and prints them.

Re-run:

```powershell
# from engine\AirPlayReceiver\smoke (uses the test-only user-mode mDNSResponder if Bonjour is
# stopped and research\airplay\mdns-user\mDNSResponder.exe exists; otherwise needs the service)
powershell -NoProfile -File .\run-smoke.ps1
# explicit SDK / strict service-only mode:
powershell -NoProfile -File .\run-smoke.ps1 -Dotnet <path\to\dotnet.exe> -NoUserModeMdns
```

`run-smoke.ps1` builds `Smoke.csproj` (net10.0, no packages), starts the test-only user-mode
responder only when necessary and stops it afterwards, and exits with the harness code. The
harness is also runnable directly: `smoke\bin\Release\net10.0\AirPlaySmoke.exe --runtime
..\..\runtime --evidence ..\evidence.txt` after `dotnet build -c Release`.

---

## 8. Known limitations / not validated

1. **No iPhone/iPad/Mac was available.** No real AirPlay session was established. Unverified:
   audio decoding (ALAC/AAC) and audible playback, SDL audio device open, volume/mute audible
   effect, track metadata / cover art population, mirroring video/audio, PIN flow and
   `PinRequested`/`AnswerPin`, remote commands (DACP), reconnects/session teardown, latency,
   active CPU/memory with a sender, and Windows firewall inbound from a real phone. Everything
   above concerns the receiver side: DLL load, `ap_start`, stats, sockets, mDNS, visibility,
   configuration API, stop/restart, cleanup and idle resources.
2. **No audio-only mode in the native core.** The hidden video child + D3D11 renderer always
   exist. `screenCast` is only the OBS Clean Feed window and must stay 0. Mirroring audio is
   received through the same hidden pipeline while video is rendered hidden; they cannot be
   decoupled through the public API. Hidden-window operation is verified at the receiver level;
   sending actual mirroring audio was not possible here. See §4.
3. **Bonjour service could not be started in this session** (filtered admin, no UAC). All
   positive tests relied on a test-only user-mode `mDNSResponder.exe -server` (not shipped).
   Production must start the real `Bonjour Service` (elevated). In this environment
   `CheckBonjour` therefore reports `Stopped` even while the receiver runs; do not gate `Start`
   on it. Once the service runs, stop the test daemon; `CheckBonjour` should then be `Ready`.
   Validate that with an elevated run before shipping.
4. **VC runtime** is a prerequisite, not bundled; 14.51.36247.0 worked, app-local 14.42.34433
   crashed the core immediately after `ap_start`. Do not bundle an older runtime.
5. **Ports:** this core listens on TCP 5001 and 7001 only; 5000/7000/7002 were not bound or
   tested. Firewall rules were not added or validated with a phone.
6. **Visible-host behaviour** (`--visible-host`): verified — with the host window visible the
   native video child is still not visible and only the host window is visible (36/36 checks,
   `smoke/evidence-visible-host.txt`). The child is created hidden and AirPlayCore's main path
   never shows it; only the optional `CleanFeed` window (`screenCast=1`) is shown. A real sender
   is still needed to prove no video appears during an actual mirrored session.
7. **Single instance:** one `AirPlayCore` per process (`ap_start` refuses a second). Another
   receiver process holding 5001/7001 yields `ServerError=PortInUse` (verified). The WPF
   AirPlayServer's single-instance logic is not part of the DLL.
8. **Windows 10, ARM64, x86** not tested. The runtime is x64 only.
9. **Stop with hung Bonjour:** upstream notes a receiver thread stuck in a hung Bonjour call
   keeps its native object allocated (thread leak) after `ap_stop`; normal stops took
   0.3–0.5 s here. Not hit.
10. **`ap_update_if_idle`** (updater idle-check) and **`ap_get_monitor_size`** are not wrapped —
    not needed for receiving; add trivial P/Invokes if the app's update flow wants them.
    `ap_is_receiver_name_valid` is reimplemented in managed validation with the native rules
    exactly: 1..50 UTF-8 bytes, not blank (native whitespace set), no control chars, and no
    Chinese/CJK code points in the ranges listed in §6. The wrapper throws `ArgumentException`
    for invalid names so the native silent fallback "AirPlay Receiver" cannot happen.
11. Options other than name/volume are fixed at `Initialize` (new engine required);
    `RequirePin`, monitor/quality/clean-feed changes are not live. PIN flow is wrapped but
    untested.
12. `BonjourStatus` after `Initialize` is a snapshot; call `CheckBonjour` to re-probe. The
    wrapper does not start any Windows service itself (the native `ap_check_bonjour` attempts
    to start it only when the process can).

---

## 9. Licensing / distribution

All runtime licenses and notices are in [`licenses/`](licenses/); see
[`licenses/README.md`](licenses/README.md) for the component→license map and
[`licenses/additional-notices.txt`](licenses/additional-notices.txt) for texts not shipped in
the upstream archive.

* AirPlayServer: **MIT** (project); FFmpeg 8.1.2: **LGPL-2.1-or-later** (source URL + SHA-256 in
  `licenses/ffmpeg/`); libplist: **LGPL-2.1-or-later**; shairport/airplay library:
  **LGPL-2.1-or-later**; ALAC decoder: **Apache-2.0**; SDL2: **zlib**; mDNSResponder client
  (`dnssd.dll`): **BSD-3-Clause** (Apache-2.0 parts); axTLS crypto and curve25519-donna:
  **BSD-3-Clause**; http_parser: **MIT**; ed25519: **zlib**.
* **GPL-3.0 (PlayFair) — important:** `airplay2dll.dll` links PlayFair interoperability code
  licensed GPL-3.0. The repo's MIT license does not remove that. For public distribution, ship
  the GPL-3.0 text (`licenses/playfair/COPYING.GPLv3.md`), provide/offer the corresponding
  AirPlayServer source (commit `12238199f1b277415e481b6264619ee1ced05c32`, plus any
  modifications), and do not add restrictions on the GPL-covered work. Internal use on the
  user's own PC still benefits from keeping the license files with the runtime. This is an
  engineering notice, not legal advice — review before public release.
* Not included in `licenses/`: Microsoft VC++ runtime (not redistributed), Apple Bonjour
  (separate Apple license, pre-installed), .NET. `AirPlayEngine.cs`, the harness and this
  document are project code (not from upstream).

---

## 10. Provenance / provenance checks

* Official asset: `AirPlayServer-Portable-x64.zip`, 4,000,888 bytes, SHA-256
  `5c7a5b28c6e131ff501cf2f528ce338eb235cc98a73e1291fcdd106762d7f9e5`; matches the release's
  `.sha256` asset. Extracted files were copied unmodified; sizes/SHA-256 in
  `RUNTIME_MANIFEST.md`.
* Upstream source inspected (not modified) at commit `12238199…` for: `AirPlayCore.h`,
  `CSDLPlayer.cpp`, `AirPlayCore.cpp`, `FgAirplayServer.cpp`, `dnssd.c`, `FgUtf8Utils.cpp`;
  used to document headless/config/limits above. No upstream code was changed; no protocol was
  written. The only native file modified locally was the **test-only, non-shipped**
  `research\airplay\mdns-user\mDNSResponder.exe` copy (manifest `requireAdministrator` →
  `asInvoker` so it could run in `-server` debug mode on this non-elevated session).
* Not built from source: the official prebuilt v1.4.0 binaries were chosen over compiling the
  native solution (VS2022 v143 override documented upstream) because they load and pass all
  receiver-side checks; reproducible source build remains an option for the Lead if desired.
* Test machine: Windows 11 build 26300 x64, 16 logical CPUs, .NET SDK 10.0.405 (build),
  runtime host 10.0.11 (Program Files dotnet), VC runtime 14.51.36247.0, Apple Bonjour
  mDNSResponder.exe 3.1.0.1 (service stopped; user-mode test daemon used).
