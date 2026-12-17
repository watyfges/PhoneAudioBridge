# Wired USB iPhone audio backend — integration guide

Audio-only wired iPhone/iPad capture for the PhoneAudioBridge WinUI app, built by
reusing Mirract's mature C++ QuickTime USB core. **No protocol code was written.**
The engine, wrapper, native assets, smoke tests and driver helper are in this
folder.

| | |
|---|---|
| Status | **Real-device test in progress (2026-12-17, iPhone18,3 / iOS 27.3).** Two real-device blockers were found and fixed: (1) UsbDk was selected ahead of libusb0 on the libusb0-filtered stack; (2) the libusb0 helper `iPhoneMirror.UsbConfigurationSwitch.exe` was missing from the fork. With both fixed, a live test reached **USB activation via the helper → QuickTime interface claimed → Handshaking**; audio is **not yet confirmed** because the phone sent no PING during agent tests (likely locked). See §12 and §7D. |
| Native engine | `runtime/WiredAudioEngine.dll` — audio-only fork of Mirract `iPhoneMirror.Core` v1.8.6-pre2 (`641c55bc…`), Windows x64, C ABI v18 |
| Managed wrapper | `WiredAudioEngine.cs` — `PhoneAudioBridge.Wired.WiredEngine` (one file, BCL-only, C# 12, net10.0 / net10.0-windows) |
| Runtime copy list | **`WiredAudioEngine.dll` + `libusb-1.0.dll` + `iPhoneMirror.UsbConfigurationSwitch.exe`**, all in the same folder next to the app exe (or point `WiredEngine.UseRuntimeDirectory()` at that folder; the helper is resolved from the DLL's directory) |
| Native payload | 1,452,544 + 158,720 + 515,584 = **2,126,848 bytes (2.03 MiB)** |
| Audio output | In-DLL WASAPI renderer → current **default** Windows render endpoint (shared, event-driven; IAudioClient3 low-latency or autoconvert fallback) |
| Video | **Not decoded or rendered**: no decoder instance, no video worker thread, no preview surface. Video transport packets are counted and credited only (see §2) |
| Driver | Optional per-device libusb-win32 **upper filter** on the Apple USB parent (no replacement of Apple's driver). Installed on the test machine by the user (UpperFilters=libusb0, existing 1.4.0.0 runtime); helper + payload + pinned hashes in `driver/` |
| Main evidence | `smoke/evidence.txt` (post-fix run), `smoke/evidence-backend-fix.txt` (root cause/fix/live results), `smoke/driver-preview.txt`, `smoke/evidence/*.log`; re-run with `smoke\run-smoke.ps1` |
| License | **GPL-3.0-only** (fork of Mirract) — see §10 and `licenses/`; **product-owner decision required before shipping a proprietary app** |

---

## 1. Folder map

```
engine/WiredCapture/
├─ WiredAudioEngine.cs              C# wrapper (namespace PhoneAudioBridge.Wired)
├─ INTEGRATION.md                   this file
├─ runtime/
│  ├─ WiredAudioEngine.dll          native engine (x64, 1,452,544 bytes)
│  ├─ libusb-1.0.dll                libusb 1.0.29 x64 (158,720 bytes)
│  ├─ iPhoneMirror.UsbConfigurationSwitch.exe  libusb0 config-switch/reconnect helper (515,584 bytes)
│  └─ manifest.json                 SHA256 + size + source revision; verified by the smoke harness
├─ native/                          corresponding source for the DLL + reproducible build
│  ├─ CMakeLists.txt                builds WiredAudioEngine.dll + helper + smoke/verification tools
│  ├─ audio-only.patch              exact diff vs upstream 641c55bc… (8 modified + 1 new; applies cleanly)
│  ├─ UPSTREAM.md                   provenance, copied files, fork changes
│  ├─ build.ps1                     cmake configure/build (+ -Stage runtime)
│  ├─ Update-RuntimeManifest.ps1    regenerate runtime/manifest.json after rebuild
│  ├─ resources/WiredAudioEngine.rc.in
│  ├─ src/Core/…, src/Core/tools/… (helper sources), src/Shared/…, src/WirelessHost/*.h, src/FrameProviders/FrameProvider.h
│  └─ third_party/{libusb, libusb-win32, onnxruntime-headers}
├─ driver/
│  ├─ Install-WiredAudioFilter.ps1    elevated, per-device filter install (reuses Mirract's approach/assets)
│  ├─ Uninstall-WiredAudioFilter.ps1  elevated, removes the filter binding
│  ├─ amd64/{install-filter.exe, libusb0.dll, libusb0.sys}   libusb-win32 1.2.6.0, hashes pinned
│  └─ licenses/{COPYING_GPL.txt, COPYING_LGPL.txt, README.txt}
├─ licenses/
│  ├─ README.md, SOURCE_AVAILABILITY.md
│  ├─ LICENSE-GPL-3.0-Mirract.txt, THIRD_PARTY_NOTICES-upstream.md
│  ├─ libusb-COPYING-LGPL-2.1.txt, libusb-win32-COPYING_{LGPL,GPL}.txt
│  ├─ onnxruntime-{LICENSE,RIFE-LICENSE}.txt
│  └─ source/{libusb-1.0.29.tar.bz2, libusb-win32-src-1.2.6.0.zip}
└─ smoke/
   ├─ run-smoke.ps1                 builds C# harness, runs smokes + backend-order test + read-only live probe, writes evidence.txt
   ├─ evidence.txt                  actual post-fix run (with phone attached; Start negative path skipped)
   ├─ evidence-backend-fix.txt      UsbDk-ordering fix + helper fix: root cause, tests, live probe, live capture attempts
   ├─ driver-preview.txt            non-mutating driver script checks
   ├─ evidence/*.log                native logs from the evidence run
   ├─ bin/{WiredAudioSmoke, WiredBackendSelectionTests, WiredLiveProbe, WiredLiveCaptureTest}.exe
   ├─ native/{audio_smoke, backend_selection_test, live_probe, live_capture_test}.cpp
   └─ WiredSmoke/{WiredSmoke.csproj, Program.cs, bin/…}
```

Scratch build trees live outside the deliverable (`%TEMP%\PhoneAudioBridge-build`,
`research/wired/build`), not in `engine/WiredCapture/`.

---

## 2. What the native engine does

```
iPhone ──USB──> Apple USB parent (+ libusb0 upper filter when installed)
                  │  backend preflight: libusb1 → libusb0 → usbdk on a libusb0-filtered stack
                  │  libusb0 path runs iPhoneMirror.UsbConfigurationSwitch.exe (activate/restore/reconnect)
                  ▼
       QuickTime session (upstream SessionProtocol: PING/HPD1/HPA1/CWPA/NEED/clock replies)
                  ├── video packets (FEED)  ── counted + NEED credit ──> DISCARDED before parsing
                  └── audio packets (EAT! / PCM) ──> CaptureSession audio path
                                                        │  bounded ring
                                                        ▼
                              WasapiRenderer (IAudioClient3 shared event-driven; autoconvert fallback)
                                                        │
                                                        ▼
                                         default Windows render endpoint
```

* **Audio rendering is internal** to `WiredAudioEngine.dll`; the app does not
  need `NAudio`, `SoundPlayer`, or its own audio pipeline. The renderer is the
  upstream `WasapiRenderer.cpp` (the same file compiled into the synthetic
  smoke executable), using `eRender` / `eMultimedia` default endpoint, shared
  mode, event-driven, `IAudioClient3::InitializeSharedAudioStream` with the
  minimum engine period when the endpoint accepts 48 kHz/S16/stereo directly;
  otherwise the shared `AUTOCONVERTPCM | SRC_DEFAULT_QUALITY` fallback.
* **Volume** — `e.Volume = 0..1` → `im_set_audio_volume`; linear PCM16 gain
  applied on the render thread, ramped over one endpoint buffer (no clicks).
* **Mute** — `e.Muted` → `im_set_audio_enabled(false)`; sets gain target to 0
  while the stream stays live, so un-muting is immediate. Not the Windows
  endpoint mute (no system state is changed).
* **Video is genuinely disabled** (fork patch, compile-time `WIRED_AUDIO_ONLY=1`):
  * the video decoder worker thread is **not started** (`if constexpr (!kAudioOnly)`);
  * video samples are **not parsed** for the decoder, not queued, never reach
    `MediaFoundationVideoDecoder`, and no decoded frame / D3D surface exists;
  * the 12 s “no decoded video frame” failure and the frame-rate fast-reconnect
    are removed; `Width`/`Height` status stay 0, `VideoPackets` is only a
    transport activity counter.
  * What remains on purpose: the QuickTime display request (`HPD1`), the
    per-video-packet `NEED` credit and the session handshake. Upstream's capture
    path only delivers system audio inside that session; removing the display
    request or credits would risk stalling audio and is untested. **USB bus
    bandwidth for the mirrored video transport is still used**, even though no
    video is decoded or rendered. The USB receive loop does one bounded copy
    for packet framing; the video payload is not allocated into a queue.
* Audio stream negotiated by upstream: typically 48 kHz, stereo, signed
  16-bit LE PCM, 1024-frame packets (~21.3 ms). `CaptureStatus.AudioSampleRate`
  / `AudioChannels` reflect the negotiated ASBD while streaming.
* No network sockets are opened or bound by this backend: no usbmuxd service on
  37015, no mDNS/Bonjour, no AirPlay ports. It talks to the already-running
  Apple Mobile Device Service (usbmux on 27015) and to USB. It will not conflict
  with the AirPlay backend's 5001/7001 test ports.
* No service, registry value or driver file is written by the engine itself.
  Only the optional driver helper changes driver state (elevated, explicit).

### Audio-only fork — summary of changes

Exact diff: `native/audio-only.patch` (**+219 / −41 lines; 8 modified + 1 new
file**). This includes the original audio-only patch plus the 2026-12-17
real-device fixes below. Upstream source files unchanged otherwise. Full
detail: `native/UPSTREAM.md`.

### USB backend selection fix + libusb0 helper (2026-12-17 real-device fixes)

Real-device testing with a libusb0-filtered iPhone18,3 (iOS 27.3) exposed two
problems, both fixed:

1. **UsbDk won the preflight on a libusb0-filtered stack.** Unrelated software
   on the test machine installs UsbDk (`System32\UsbDkHelper.dll`, service
   `UsbDk` Running). Upstream's unsafe-stack order was libusb1 → **UsbDk** →
   libusb0. `inspect_apple_usb_filter_stack` reports `Unsafe` for
   `UpperFilters=libusb0` + `LowerFilters=AppleLowerFilter`; libusb1 could not
   find the device (expected), then UsbDk enumerated the **normal-config**
   Apple parent (`quicktime_descriptor=false`), was selected, and the worker
   failed after the QuickTime PnP transition with *"Apple USB device not found
   by serial or physical port"* (-2101). **Fix:** a pure, unit-tested ordering
   function (`Capture/UsbBackendSelection.h`) moves **libusb0 ahead of UsbDk**
   on an unsafe/libusb0-filtered stack (libusb1 → libusb0 → usbdk). In addition
   the preflight **rejects any non-libusb0 candidate that is still in the
   normal configuration** on such a stack (it cannot switch configurations
   there), and UsbDk is only attempted when `UsbDkHelper.dll` exists
   (`transport::usbdk_available()`). Safe stacks keep upstream's order and the
   active-backend preference; libusb1 remains the first probe on the unsafe
   stack and UsbDk remains available as a last resort when the device is
   *already* in QuickTime configuration. Upstream's `usb_safety` warning still
   appears (the filter stack itself is unchanged); no driver/binding is
   modified by the engine.
2. **Missing helper executable.** The fork initially omitted upstream
   `src/Core/tools`; at re-enumeration the libusb0 path failed with *"USB
   configuration helper is missing"* (-2102). **Fix:** the unchanged upstream
   helper is now built as `iPhoneMirror.UsbConfigurationSwitch.exe`
   (target added to `native/CMakeLists.txt` with upstream's recipe) and shipped
   next to `WiredAudioEngine.dll` in `runtime/` (listed in `manifest.json`).
   `LibUsb0Transport.cpp` resolves it from the DLL's directory and calls
   `activate|restore <serial> <expected_qt_config> <topology>` (or
   `reconnect … <deadline>`). It is mandatory on the libusb0 path.

Live evidence after both fixes: `usb_backend_order … order=libusb1,libusb0,usbdk`
→ libusb1 `target_not_found` → libusb0 selected
(`topology=bus-0:00000000:\\.\libusb0-0001--0x05ac-0x12a8`,
`active_configuration=4`, `quicktime_descriptor=false`) → helper
`activate exit_code=0` → QuickTime interface claimed (`configuration=5`,
`interface=2`, `exact_serial=true`) → `Handshaking`. In the agent's runs the
iPhone then sent no PING (and a retry saw a bulk-write `-116` timeout, the
upstream symptom of a locked/asleep device) — no audio was captured yet.
`im_stop_capture` restored the normal Apple configuration
(`helper restore exit_code=0`, phone back as MI_00/01/02, bindings unchanged).
See §7D and §12.
Notably, because we no longer fail a session when the phone generates no media
for >10 s, **an idle iPhone can keep the session in `Streaming` with no audio
packets** (QuickTime may send no PCM while nothing is playing). Treat
`AudioPackets` growth, not `Streaming` alone, as “sound is flowing”. A missing
USB parent or a USB read failure still terminates the session through the
upstream paths.

---

## 3. Runtime placement

Copy **exactly these three files** into the same folder next to the app
executable (or any folder passed to `WiredEngine.UseRuntimeDirectory(folder)`
before the first engine call). All three are listed in `runtime/manifest.json`:

| File | Bytes | SHA256 (shipped 2026-12-17 build) |
|---|---:|---|
| `runtime/WiredAudioEngine.dll` | 1,452,544 | `e83fc939fb7873c6cf928660e3829fd6778ceb49daad539162c84c7469b715be` |
| `runtime/libusb-1.0.dll` | 158,720 | `5072054cb3002ae071f382ad5c2c2b0092d9451c537d0c13444c2b6f968f7251` |
| `runtime/iPhoneMirror.UsbConfigurationSwitch.exe` | 515,584 | `239addf32a4431fccc62368cdd560c43a6f02bb047686bb1e5aad2816e2dbbcb` |

Authoritative: `runtime/manifest.json` (the smoke harness checks hashes and sizes
of all listed files before loading). Rebuild → `native\build.ps1 -Stage`
regenerates it.

**The helper is mandatory for wired capture on the libusb0 path.**
`Transport/LibUsb0Transport.cpp` resolves
`<directory of WiredAudioEngine.dll>\iPhoneMirror.UsbConfigurationSwitch.exe`
from the loaded DLL's own path (not from the current directory or PATH) and runs
`activate|restore <serial> <expected_qt_config> <topology>` (and
`reconnect … <deadline>` for elevated reconnect fallback). It must keep that
exact file name and sit **next to the DLL**. Missing it produces
`USB configuration helper is missing` → `USB connection failure at device
re-enumeration (code -2102)`. The helper was built from upstream
`src/Core/tools/UsbConfigurationSwitch.cpp` + `UsbDeviceReconnect.cpp` +
`UsbDeviceReconnect.h` (commit 641c55bc, unchanged) and links only
`CFGMGR32/SETUPAPI/ADVAPI32/libusb0.dll/KERNEL32` (static CRT; no VC redist).
`libusb0.dll` is loaded from System32 (installed with the driver).

**Not needed in the app payload**

* `libusb0.dll` — delay-loaded by name from `%SystemRoot%\System32` (`/DELAYLOAD:libusb0.dll`).
  The helper also imports it. The engine loads, initializes and enumerates without it. It comes with the
  libusb-win32 driver (on this machine an existing libusb-win32 **1.4.0.0**
  runtime is already in System32; see §5).
* UsbDk (`UsbDkHelper.dll`/`UsbDk.sys`) — **not required**; the engine tries it
  only if it is already installed and only after libusb0 on a libusb0-filtered
  stack (see §12). Unrelated software on the test machine happens to install it.
* VC++ runtime — the DLL is built with the **static CRT** (`/MT`); no
  `vcruntime140.dll`/`msvcp140.dll` needed.
* Direct3D / Media Foundation / WASAPI DLLs — OS components (`d3d11.dll`,
  `d3d12.dll`, `d3dcompiler_47.dll`, `dcomp.dll`, `dxgi.dll`, `mfplat.dll`, `mf.dll`,
  `mfuuid.dll`, `wmcodecdspuuid.dll`, `ole32.dll`, `avrt.dll`, `winhttp.dll`,
  `setupapi.dll`, `cfgmgr32.dll`, `bcrypt.dll`, `ws2_32.dll`, `shell32.dll`,
  `advapi32.dll`, `user32.dll`, `kernel32.dll`). The engine statically imports
  several of these even though audio-only mode never touches D3D; they exist on
  every Windows 10/11 desktop.
* Driver files (`driver/amd64/*`) — only for the optional elevated installer;
  never copy them next to the app.
* AirPlay/Go/FFmpeg DLLs — not required; the fork never starts the wireless
  paths. (The upstream `Wireless/` folder is intentionally absent.)

Requirements: **Windows 10 x64 / Windows 11 x64** (upstream target; exercised
here on Windows 11 build 26300 x64). **ARM64 is not supported.** x64 process only
(wrapper rejects non-x64).

---

## 4. Managed API (`WiredAudioEngine.cs`)

Namespace `PhoneAudioBridge.Wired`; one file; BCL only; compiles for
`net10.0-windows` (WinUI) or `net10.0`. It was compiled into the smoke harness
exactly as an app would link it. **Do not also add a second class named
`WiredEngine`; the file name is `WiredAudioEngine.cs`, the class is
`WiredEngine`.**

```csharp
using PhoneAudioBridge.Wired;

// Optional: only if runtime DLLs are not next to the exe.
WiredEngine.UseRuntimeDirectory(runtimeDir);

using var engine = new WiredEngine(logFilePath: null); // null -> %TEMP%\iPhoneMirror-capture.log
engine.Initialize();                                   // does struct-ABI validation, Winsock, logger
WiredEnvironment env  = engine.GetEnvironment();       // AMDS/usbmux/libusb readiness snapshot
WiredDriverStatus drv = engine.GetDriverStatus();      // Settings page: Installed/Missing/NeedsInstall/...
var devices           = engine.EnumerateDevices();     // empty without a phone

engine.StatusChanged += (_, e) =>
{
    var s = e.Status;            // raised on a thread-pool thread; marshal to UI
    // s.State, s.FailureKind, s.FailureStage, s.ErrorCode, s.NativeMessage,
    // s.AudioPackets, s.AudioSampleRate, s.AudioChannels, s.ErrorSummary...
};
engine.Volume = 0.7f;        // 0..1 linear gain (native, applies immediately)
engine.Muted  = false;       // mute gate in the render thread

// Start() blocks during USB preflight; call from Task.Run. Throws WiredException on failure.
await Task.Run(() => engine.Start(devices[0].Udid));
// ... UI observes StatusChanged / GetStatus(); show "Streaming" when AudioPackets grows ...

WiredStatus st = engine.GetStatus();
WiredStopResult stop = engine.Stop();   // blocks through teardown; does not throw; stop.Success == (Code == 0)
engine.Dispose();                       // stop + im_shutdown; disposes polling timer
```

### Lifecycle and semantics

| Member | Behaviour |
|---|---|
| `WiredEngine(string? logFilePath = null)` | Constructor. `logFilePath` sets `IPHONE_MIRROR_LOG_FILE` process-wide during `Initialize`; default is `%TEMP%\iPhoneMirror-capture.log`. |
| `static UseRuntimeDirectory(string? dir)` | DllImport resolver for `WiredAudioEngine.dll`; call before first engine call. Not needed when DLLs are next to the exe. |
| `static GetNativeApiVersion()` | Calls `im_api_version()`; `18` for this build. Throws `WiredException` with a hint if the DLL can't load. Useful for an about/diagnostics line. |
| `Initialize()` | Idempotent. Validates managed↔native struct sizes (1184/1136/48/464) then `im_initialize` (Winsock + logger). Throws `WiredException`/`PlatformNotSupportedException`. |
| `GetEnvironment()` | Native `im_get_environment`: AMDS installed/running, usbmux standard/capture (27015/37015), physical Apple USB device count, libusb runtime/usbdk backends/count/version, Chinese diagnostic. |
| `GetDriverStatus()` | Read-only registry/file/native check; see §5. Not elevated. May take a few hundred ms; call off the UI thread. |
| `EnumerateDevices(bool refreshMetadata = false)` | `im_refresh_devices_ex`; returns `WiredDevice` (Udid, Name, ProductType, OsVersion, ConnectionType, Status, ConnectionState, UsbConnected, PairRecordPresent, LockdownAccessible). Empty without a phone. `Udid` is the usbmux UDID used by `Start`. |
| `IsLibusb0DeviceAvailable(udid)` | Read-only exact-serial libusb0 probe (`im_is_libusb0_device_available`). `false` when absent/filter not installed. |
| `Start(deviceId)` | Builds `CaptureOptions` (`play_audio = !Muted`, `audio_volume`, **`reserved[2] = 0` ⇒ compatible/Demo QuickTime mode**, no widevine/native AVC444 path, requested size/FPS 0 because nothing is rendered) and calls `im_start_capture_with_options`. Blocks during preflight; on success launches the worker and starts 250 ms polling; throws `WiredException` (result code + native detail) on failure. No session is left behind after a failed start (state returns to `Idle`, counters 0 — verified). |
| `Stop()` | Calls `im_stop_capture` (blocks through USB teardown), stops polling, publishes the final status, returns `WiredStopResult`. **Never throws for stopping**; `Code == 0` clean, `-11` teardown failed, `-12` stopped but Apple USB restore not confirmed (`UsbRestoreUnconfirmed`). Both -11/-12 are surfaced, not hidden. |
| `GetStatus()` | Native `CaptureStatus` → `WiredStatus`. Safe to call any time after `Initialize`; before/after sessions reports Idle/Stopped. |
| `Volume` | Float `[0,1]`, finite; calls `im_set_audio_volume` immediately (also stored for next `Start`). NaN/∞ → `ArgumentOutOfRangeException`. |
| `Muted` | Bool; calls `im_set_audio_enabled(!muted)`; also stored for next `Start` (`play_audio`). |
| `StatusChanged` | Raised on the timer thread when State, failure kind/stage, error code, `AudioPackets`, `AudioSampleRate` or `AudioChannels` change (≈4 Hz while audio flows). **Marshal to UI** (`DispatcherQueue.TryEnqueue`). |
| `LogMessage(text)` | `im_log_message` (sanitized, ≤4096 chars) into the native log. |
| `Dispose()` | Stops polling, best-effort `im_stop_capture`, `im_shutdown`, disposes timer. Call on window close. |
| `IsPolling`, `IsInitialized`, `LogFilePath` | Diagnostics. |

`WiredException` exposes `Operation`, `ResultCode` (native `iphoneMirror::Result`),
`NativeMessage`; `Message` is an English gloss + native detail. Result codes:
`0` OK; `-1` invalid argument; `-2` not initialized; `-3` buffer too small;
`-4` USB transport unavailable (device absent/unpaired/backend-driver not
ready); `-5` protocol error; `-6` device not found; `-7` capture backend
unavailable; `-8` session already exists; `-9` driver safety blocked; `-10` USB
configuration switch in progress; `-11` teardown failed; `-12` stopped but USB
restore unconfirmed; `-100` internal error.

`WiredStatus` fields: `State` (`Idle/ActivatingUsb/WaitingForDevice/Handshaking/
Streaming/Stopping/Stopped/Error`), `FailureKind`, `FailureStage`, `ErrorCode`,
`NativeMessage` (upstream message, mostly Simplified Chinese — for logs; UI
should use `StateText` / `ErrorSummary` / its own mapping), `AudioPackets`,
`AudioSampleRate`, `AudioChannels`, `VideoPackets`, `Fps`, `Width=Height=0`,
computed `IsStreaming/IsError/IsBusy`, `ErrorSummary`.

**Threading/latency notes**

* `Initialize`, `GetEnvironment`, `GetDriverStatus`, `EnumerateDevices` do
  PnP/service/registry probes; keep them off the UI thread (or at least expect
  ~0.1–1 s; PnP in the driver *script* took ~9 s on this machine, the native
  environment call is much faster).
* `Start` may block for seconds while the engine preflights USB (and, with a
  phone, activates the QuickTime USB configuration and waits for handshake
  within its worker). A `Start` that returns OK means "worker launched", not
  "audio flowing" — drive the UI from `StatusChanged`.
* `Stop` waits for the worker; don't call it on the UI thread if you can avoid
  it (it can wait for a pending USB transfer/timeout, a few seconds).
* `StatusChanged` is on a timer thread. Do not call `Stop()`/`Dispose()` from
  inside the handler synchronously if it can be avoided.
* `Start` uses the compatible/Demo QuickTime mode on purpose: no native
  AirPlay/AVC444/H.264-444 runtime is needed and no orientation side-channel is
  started. Do not change `reserved[2]` without a device to validate.
* The managed strings for native errors are partly Chinese; `WiredText`
  gives English state/kind/stage/result glosses. If the product is English-only,
  present those and keep `NativeMessage` for logs.

### Mapping the app's UI states

| WiredStatus | Suggested UI |
|---|---|
| `Idle` (after failed Start) | “Not connected” + last error from the thrown `WiredException` |
| `ActivatingUsb`, `WaitingForDevice`, `Handshaking` | “Connecting…” (WaitingForDevice = re-enumeration during QuickTime activation) |
| `Streaming` | “Audible” while `AudioPackets` is increasing; “Connected — no audio playing” if it stops growing (QuickTime may send no PCM while silent) |
| `Stopping`, `Stopped` | “Stopped”; if `Stop()` returned -12 show the USB-restore warning |
| `Error` | Use `WiredStatus.ErrorSummary` + `FailureKind/Stage/ErrorCode`; suggest replug/driver check for `UsbConnection`/`Driver`/`UsbPreflight`/`InterfaceOpen`, keep unlocked for handshake/timeout |

---

## 5. Driver requirement, detection and one-click install

### Why a driver is needed

QuickTime capture requires the Apple USB composite **parent** to expose the
vendor-specific capture configuration. Apple's stock USB driver does not, so the
supported approach (Mirract's, reused here) is to add **libusb-win32's
`libusb0` upper filter** to that parent:

* **Apple's parent driver and Apple Mobile Device Service stay in place** — do
  not replace the parent with WinUSB/Zadig. Apple Devices or iTunes (Apple
  Mobile Device Support) must already be installed and the AMDS service running;
  the phone must be unlocked and “Trust This Computer” accepted.
* The filter is installed **per device instance**: `USB\VID_05AC&PID_xxxx\<serial>`
  (the composite parent, never an `&MI_xx` interface child and never
  AirPods/Watch/other 05AC devices — only Mirract's 24 Apple mobile capture PIDs).
* `libusb0.dll`/`libusb0.sys` and the `libusb0` kernel service are shared
  machine-wide; the filter binding is what is per-device.
* The engine tries libusb-1.0/UsbDk first and falls back to the libusb0 filter;
  once the filter is bound and the phone is replugged, the libusb0 path is what
  the preflight error message calls out when it fails
  (`… backend_attempts=libusb1:…; usbdk:…; libusb0:…`).

### Readiness in C# (`GetDriverStatus()`), no elevation

`WiredDriverStatus` fields: `State`, `RuntimeDllPresent` (System32\libusb0.dll),
`KernelDriverFilePresent` (System32\drivers\libusb0.sys), `ServiceRegistered`
(`Services\libusb0`, Type=1), `FilterBoundToAppleUsb` (any Apple mobile USB
parent has `libusb0` in `UpperFilters`), `AppleUsbDevicePresent` (native PnP
count), `LibusbSeesAppleDevice`, `ExistingRuntimeVersion`,
`BoundAppleParentInstanceIds`, `Summary`, `CanInstallNow`.

| State | Meaning | Suggested Settings UI |
|---|---|---|
| `Installed` | runtime + service + a filter bound to an Apple parent | “Driver ready” (if no phone: “ready — connect iPhone”; after fresh install ask to replug) |
| `NeedsInstall` | Apple USB device present but stack not complete | Enable **Install driver** (elevated) |
| `DeviceNotAttached` | libusb0 runtime/service present, nothing bound yet, no Apple device present | “Connect and unlock iPhone via USB to install the driver” |
| `Incomplete` | partial stack (some files/service/binding) | Enable Install/repair with the phone attached; `-ForcePayload` if runtime files are odd |
| `Missing` | nothing found | Explain driver needed → connect phone, Install |
| `Unknown` | registry unreadable | Show generic driver error |

**State of the development machine** (recorded in `smoke/evidence.txt`):
`GetDriverStatus() == DeviceNotAttached` — an existing **libusb-win32 1.4.0.0**
runtime is in System32 (`libusb0.dll` SHA256 `ae3b2f27…`, `libusb0.sys`
`2e73f53a…`) and the `libusb0` kernel service is registered (STOPPED, demand),
but **no Apple parent has the filter bound** (historical VID_05AC entries exist
from earlier connections) and **no phone is attached**. So no install was
performed or needed yet. `libusb 1.0.29.11953` is loadable; Apple Mobile Device
Service installed/running; usbmux standard 27015 open, capture-mode 37015 closed.

Caveat: `GetDriverStatus` treats a binding on *any* Apple parent as installed.
With multiple iPhones/iPads, a filter bound to a different device may report
`Installed` while the newly plugged device still needs the binding. After a
phone is attached, `IsLibusb0DeviceAvailable(udid)` is the authoritative
read-only per-device probe; the installer always binds the exact currently
present parent.

### One-click install path (elevation required)

Assets: `driver/amd64/install-filter.exe` (44,544 bytes),
`driver/amd64/libusb0.dll` (76,384), `driver/amd64/libusb0.sys` (52,832) —
libusb-win32 **1.2.6.0**, copied from Mirract's
`src/DriverInstaller/Assets/libusb-win32-1.2.6.0/amd64` (upstream's driver
manager). Hashes are pinned to upstream's `DriverConstants.cs` and the script
refuses to run on mismatch:

| File | SHA256 |
|---|---|
| `install-filter.exe` | `DF2ABF387893332F28C4DF68B10A6B176DC9706142055DCCCCF447F5A9CEDE2D` |
| `libusb0.dll` | `4F18B5D2C28AA66B648C8683C6D09B52B92CBBEE85984BBEFAD5F38A64BC2A14` |
| `libusb0.sys` | `8058F2AFE6EF96A7D2DED432997FD8655970C9EA75A938EE4557D6A2CB4CC989` |

The installation command sequence is the same as upstream's driver manager:
create/copy `System32\drivers\libusb0.sys` + `System32\libusb0.dll` (only if the
runtime/service is not already present, or with `-ForcePayload`), then run
`install-filter.exe i -di=<USB\VID_05AC&PID_xxxx\serial>`; rollback uses
`install-filter.exe u -di=<…>`. The x86 DLL is not shipped (our engine is
x64-only); `install-filter.exe` is amd64.

Launch from the WinUI Settings page (UAC prompt appears; the script cannot
elevate itself):

```csharp
var script = Path.Combine(AppContext.BaseDirectory, "driver", "Install-WiredAudioFilter.ps1");
var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe")
{
    UseShellExecute = true,
    Verb = "runas",                         // UAC prompt; requires interactive desktop
    Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\"",
};
var p = System.Diagnostics.Process.Start(psi);
p?.WaitForExit();                           // run off the UI thread / await exit
int exit = p?.ExitCode ?? -1;
```

`powershell.exe` (Windows PowerShell 5.1) is used because `Get-PnpDevice` is
available there; the scripts parse-check with 0 errors under 5.1. The script:

1. verifies the 3 payload hashes;
2. finds present Apple mobile USB parents (PID allow-list) — exactly one is
   required unless `-DeviceInstanceId <USB\…\serial>` is supplied;
3. reuses an existing, complete libusb0 runtime/service by default (this
   machine: 1.4.0.0); otherwise backs up and deploys the pinned 1.2.6.0 files
   (backup: `%ProgramData%\PhoneAudioBridge\backup\<utc-stamp>\`);
4. runs `install-filter.exe i -di=<parent>`, verifies `UpperFilters` contains
   `libusb0` and the kernel service exists;
5. on failure rolls back the filter and any files it deployed; on success asks
   the user to **unplug/replug the iPhone**;
6. logs to `%ProgramData%\PhoneAudioBridge\wired-driver.log`.

Exit codes: `0` installed / already installed; `3` no Apple mobile device
present (`NO_DEVICE`); `4` multiple devices present, pass `-DeviceInstanceId`;
`5` not elevated; `1` failed (rolled back as far as possible). `-WhatIf`
previews the exact plan without elevation or changes. **`Get-PnpDevice` took
~9 s** on this machine inside the script; run the launch from a background
thread or show a progress state.

**Reuse vs ForcePayload:** the script reuses whatever complete libusb0 runtime
is already installed (here 1.4.0.0, the maintained `mcuee/libusb-win32` fork,
which also owns the existing service). Upstream Mirract pins and tests
1.2.6.0; if you want maximum alignment with upstream's validated stack, pass
`-ForcePayload` (it backs up the existing files; `Uninstall` won't remove the
shared runtime). The filter-install command is the same either way. Neither
path was exercised with a phone here.

App-side flow suggestion:

1. `GetDriverStatus()` → show status.
2. **Install driver** button enabled when `CanInstallNow` (Apple device
   present, not installed); otherwise show the state-specific hint. Also offer
   a “Recheck” button (re-run `GetDriverStatus`, then `GetEnvironment`).
3. On click: run the elevated script (above), then tell the user to replug;
   after replugging, `EnumerateDevices()` should list the iPhone.
4. If `Start` fails with `-4` and `backend_attempts` mentions `libusb0:begin;
   libusb0:target_not_found`, re-check driver state / the `-di=` binding.

### Uninstall / rollback

`driver/Uninstall-WiredAudioFilter.ps1` (elevated; `-WhatIf` for preview) runs
`install-filter.exe u -di=<id>` for every Apple parent currently listing
`libusb0` in `UpperFilters` (or one `-DeviceInstanceId`), verifies removal and
asks for a replug. It **does not delete** `System32\libusb0.dll`,
`System32\drivers\libusb0.sys`, `SysWOW64\libusb0.dll`, or the `libusb0` service:
they are a shared runtime, other libusb-win32 users may exist, and the service
is present machine-wide even before our app (here 1.4.0.0). The Apple parent
driver was never changed.

If you need a completely clean machine **and** nothing else uses libusb-win32
(check first; after removing all Apple filter bindings and replugging):

```powershell
# elevated
sc.exe stop libusb0
sc.exe delete libusb0
Remove-Item "$env:SystemRoot\System32\drivers\libusb0.sys" -Force
Remove-Item "$env:SystemRoot\System32\libusb0.dll" -Force
Remove-Item "$env:SystemRoot\SysWOW64\libusb0.dll" -Force   # only if present
# replug the iPhone; Device Manager → Apple Mobile Device USB Driver should be intact
```

If installation left a device unusable, remove `libusb0` from the parent's
UpperFilters in Device Manager (Properties → Details → UpperFilters), or run
`install-filter.exe u -di=<USB\…\serial>` from `driver\amd64`, then replug.
`driver/licenses/` holds libusb-win32's GPL/LGPL texts and README; source
archive: `licenses/source/libusb-win32-src-1.2.6.0.zip`.

### What was actually tested for the driver

Only non-mutating paths (`smoke/driver-preview.txt`): both scripts parse under
PowerShell 5.1; payload hashes verify; `Install … -WhatIf` returns **3
(NO_DEVICE)** with no phone; `-WhatIf -DeviceInstanceId <historical Apple
parent>` returns **0** and prints the exact plan (reusing 1.4.0.0, running
`install-filter i -di=…`, replug); non-elevated install refuses with **5** and
changes nothing; `Uninstall -WhatIf` reports NOTHING_TO_DO; System32 hashes and
filter bindings unchanged afterwards. **The real elevated install/uninstall was
not run** (no iPhone present; per instruction no driver install without a
device).

---

## 6. Building from source

Prerequisites: Windows 10/11 x64; Visual Studio 2022 Build Tools with the C++
workload (`MSVC v143`, Windows SDK ≥ 10.0.22000); CMake ≥ 3.25 (the shipped
build used CMake 4.5.1 via `pip install cmake`; CMake was not preinstalled);
.NET 10 SDK for the wrapper/smoke only (not needed by the native engine).

```powershell
# from engine\WiredCapture\
powershell -NoProfile -ExecutionPolicy Bypass -File native\build.ps1 `
    -CMake "C:\path\to\cmake.exe" -Stage
```

`build.ps1` configures with the “Visual Studio 17 2022” x64 generator into
`%TEMP%\PhoneAudioBridge-build\native` (outside the deliverable), builds
`WiredAudioEngine.dll` and `WiredAudioSmoke.exe`, and with `-Stage` copies the
DLL + `libusb-1.0.dll` into `runtime\`, `WiredAudioSmoke.exe` into `smoke\bin\`,
and regenerates `runtime\manifest.json` via `Update-RuntimeManifest.ps1`.

Manual equivalent:

```powershell
cmake -S native -B $env:TEMP\PhoneAudioBridge-build\native -G "Visual Studio 17 2022" -A x64
cmake --build $env:TEMP\PhoneAudioBridge-build\native --config Release --parallel
# outputs: ...\Release\WiredAudioEngine.dll, ...\Release\WiredAudioSmoke.exe
```

Used: MSVC 14.43.34808 (VS 2022 BuildTools 17.13.9), Windows SDK 10.0.22000.0,
CMake 4.5.1. Build flags mirror upstream: C++20, `/W4 /permissive- /utf-8 /EHsc`,
static CRT (`/MT`), `/DELAYLOAD:libusb0.dll`; link set identical to upstream
`src/Core/CMakeLists.txt`. The two SDK-compat tweaks (see `native/UPSTREAM.md`)
only exist because the newest SDK on this build machine is 10.0.22000; they are
equivalent on a newer SDK.

Running the smoke tests (rebuilds C# harness, runs both, rewrites evidence):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File smoke\run-smoke.ps1 `
    -Dotnet "C:\path\to\dotnet.exe"
# add -RebuildNative -CMake <cmake> to rebuild/stage the engine first
# add -SkipBuild to run the previously built harness
```

`.NET 10.0.405` SDK was used (in a temp folder, not installed).

Note on reproducibility: a fresh build produces the same file sizes and the same
code, but MSVC embeds timestamps/PDB paths, so the DLL is not byte-identical to
the shipped one. The SHA256 values in `runtime/manifest.json` always describe the
**currently staged** binaries; after any rebuild run
`native\Update-RuntimeManifest.ps1` (or `build.ps1 -Stage`) and re-run the smoke
before shipping.

---

## 7. Test evidence (actual, no phone)

Full transcript: `smoke/evidence.txt`; raw logs: `smoke/evidence/`.

**Environment:** Windows 11 build 26300 x64; no Apple device present
(`Get-PnpDevice -PresentOnly`, native `PhysicalAppleUsbDevices = 0`); Apple
Mobile Device Service installed+running; standard usbmux open; `capture` mux
closed; default WASAPI endpoint = virtual low-latency device (96-frame engine
period, 210-frame buffer).

**A. Native synthetic PCM → WASAPI** (`WiredAudioSmoke.exe`): feeds a generated
48 kHz/stereo/S16 440 Hz tone (72,000 frames = 1.5 s, 1024-frame packets) into
the same `WasapiRenderer.cpp` compiled into the engine DLL → default endpoint.
Result: `startup active=yes wait_ms≈312–339`; `sent_frames=72000`;
`rendered_frames=72000 queued_frames=0 dropped_frames=0 underruns=0–4`
(tail only, after the source ends); **PASS**. Endpoint log: `wasapi initialized
mode=IAudioClient3 period_frames=96 buffer_frames=210`, `playback_started
… startup_frames=3072 high_water_frames=4096 packet_max=1024`. Process peak
working set ≈ **12.5 MB**, ≈ **63 ms CPU** over the run.

**B. C# harness** (`WiredSmoke.exe`): the original no-phone run passed **18/18**
checks (all items below). In the current post-fix evidence run an iPhone is
attached, so the Start-negative block is skipped: **13 passed / 1 skipped**,
`GetDriverStatus` = `Installed` (filter bound), `device_count=1`. Detach the
phone and re-run to reproduce the full 18/18 negative-path set. Checks:
manifest SHA256+size for both runtime DLLs; `GetNativeApiVersion()==18`; DLL
load; ABI validation in `Initialize`; `GetEnvironment`; `GetDriverStatus`
(`DeviceNotAttached` in the original no-phone run; `Installed` now with the
filter bound and the phone attached; runtime 1.4.0.0, service=true);
`EnumerateDevices()==0` without a phone / `==1` with it attached; `Start("0000…0000")` → `WiredException` `ResultCode=-4`
with native detail
`USB 后端无法打开所选 iPhone：libusb0 cannot find the selected iPhone; backend_attempts=libusb1:begin; libusb1:target_not_found; usbdk:begin; usbdk:target_not_found; libusb0:begin; libusb0:target_not_found`,
after which `GetStatus()` is `Idle`, 0 audio/video packets, no phantom session;
`Start("   ")` → `ArgumentException`; `IsLibusb0DeviceAvailable(fake)==false`;
idle `Stop()==0`; `Volume=0.35` readback; `Muted` true/false accepted by native;
`Volume=NaN` rejected; `LogMessage` writes; `Dispose()` clean. Process peak
working set ≈ **35.2 MB** (includes .NET runtime + harness), ≈ **172 ms CPU**.

**C. Driver previews** (`smoke/driver-preview.txt`): parser clean; hash pin
verified; exit codes 3 / 0 / 5 / 0 as described in §5; no state changed.

**D. Real-device verification (2026-12-17; iPhone18,3, iOS 27.3, UDID
`00008150-001878e81161401c`, attached, libusb0 filter bound)**

* **Read-only live probe** (`smoke/bin/WiredLiveProbe.exe`, no capture start):
  `usbmux_device_count=1`; `im_is_libusb0_device_available rc=0 available=1`;
  `usbdk_helper_file_present=true` (unrelated software). PASS.
* **Backend selection (live)** after the fix: `usb_backend_order safety=unsafe
  … order=libusb1,libusb0,usbdk`; libusb1 `target_not_found`; libusb0 selected
  (`topology=bus-0:00000000:\\.\libusb0-0001--0x05ac-0x12a8`,
  `active_configuration=4`, `quicktime_descriptor=false`);
  `capture_run begin … backend=libusb0`; **no UsbDk attempt**.
* **USB activation helper (live)**: `usb_configuration_helper operation=activate
  exit_code=0`; `usb_reenumeration … source=configuration_helper
  pnp_stable=true`; `libusb0_quicktime_open claim=success
  configuration_initialized=true configuration=5 interface=2 exact_serial=true`.
* **Handshake**: reached `Handshaking` (`已连接 QuickTime 端点，等待 PING`), but
  the iPhone sent **no PING and no packets** for 40 s in run 1; run 2 saw
  `quicktime_handshake recovery_error=QuickTime bulk write: libusb0 error -116`
  → `Error` at failure_stage 5. Upstream documents this state as “iPhone sent no
  PING; keep the device unlocked”; the bulk-write timeout is consistent with a
  locked/asleep device. **Audio is therefore not yet confirmed on hardware.**
  This must be retried with the iPhone unlocked and awake (see §12).
* **Teardown/restore (live)**: `im_stop_capture=0`;
  `usb_configuration_helper operation=restore exit_code=0`; phone returned to
  normal Apple config (MI_00/01/02), `UpperFilters=[libusb0]`,
  `LowerFilters=[AppleLowerFilter]`, service `usbccgp`; no process left behind.
* Evidence files: `smoke/evidence/live-capture-output{,-retry}.txt`,
  `smoke/evidence/live-capture-native{,-retry}.log`,
  `smoke/evidence-backend-fix.txt`.

**E. Still not tested**

* Real audio (`EAT!` PCM / `AudioPackets > 0`) — blocked on the phone being
  locked/asleep during agent tests; retest with the app/phone awake.
* The real (elevated) driver install/uninstall (the filter was already installed
  on the user's machine; uninstall was only preview-tested).
* Multi-device, multi-iOS matrix, cable replug during a session.

---

## 8. Resource measurements

| Metric | Value |
|---|---|
| Runtime payload | **2.03 MiB** (2,126,848 bytes): engine DLL 1,452,544 + libusb-1.0.dll 158,720 + iPhoneMirror.UsbConfigurationSwitch.exe 515,584 (+ manifest ~2.4 KB) |
| Helper executable | 515,584 bytes; static CRT; imports CFGMGR32/SETUPAPI/ADVAPI32/libusb0.dll/KERNEL32 only |
| Native DLL static imports | OS DLLs only (no VC redist, no extra third-party DLL beyond libusb-1.0) |
| Driver payload (optional) | 173,760 bytes (3 files); source archive for compliance 762,961 bytes |
| Synthetic playback process | peak working set ≈ 12.5 MB, ≈ 63 ms CPU for 1.5 s of 48 kHz stereo audio (≈4 % of one core) — sampled on a virtual endpoint |
| No-phone C# harness process | peak working set ≈ 35.2 MB incl. .NET 10 runtime; ≈ 172 ms CPU; completes in ~1.4 s |
| Engine wait-state while idle/not streaming | no worker spin: session worker blocks on a 250 ms USB read timeout; no video worker; polling timer 4 Hz. Not measured as a long idle WSet (no phone session). |
| Disk footprint of deliverable | sources ≈ 2 MB; licenses/sources ≈ 2.4 MB; driver ≈ 1.1 MB; smoke prebuilt ≈ 1.3 MB; total ≈ 6.2 MB |

No resident service, no background process, no auto-start entry, no network
listener is created by the backend.

---

## 9. iOS / platform compatibility caveats and known limitations

1. **Real-device validation is partial** — see §7D/§12. Backend selection,
   libusb0 USB activation helper, QuickTime interface claim, and teardown/restore
   were exercised on a real iPhone18,3 (iOS 27.3). **Real audio has not been
   captured yet**: the agent's runs reached `Handshaking` while the phone sent no
   PING (likely locked/asleep). Retest with the phone unlocked and awake before
   claiming capture works.
2. **Reverse-engineered QuickTime path.** Upstream states iOS updates may
   affect USB/AirPlay compatibility; no public Apple API is used. It is not
   claimed for every iOS version. Upstream's “iOS 17.4+” requirement applies to
   touch control, not plain mirroring. Supported host: Windows 10 1809+/11 x64;
   ARM64 unsupported.
3. **Prerequisites on the phone/PC:** iPhone or iPad, unlocked, “Trust This
   Computer” accepted; Apple Devices (MS Store) or iTunes / Apple Mobile Device
   Support installed with AMDS running; first pairing done. Without AMDS /
   pairing, `EnumerateDevices` stays empty or the device lacks a UDID.
4. **Audio is only available while iOS keeps the QuickTime mirroring session
   alive, and the iPhone must be unlocked/awake.** A locked/screen-off phone is
   the observed cause of “QuickTime endpoint opened but no PING” and of
   `-116 QuickTime bulk write` timeouts at `Handshaking`; the engine then reports
   `Error` (failure_stage QuickTimeHandshake). Unlock the device and keep it
   awake (or raise Auto-Lock) while capturing. See #5 for silence handling.
5. **Idle/silence semantics (fork change):** the upstream 10 s media-silence
   failure is disabled while the Apple USB parent remains; an idle phone may
   legitimately send no PCM. `Streaming` therefore does not prove sound is
   flowing — use `AudioPackets` growth. A phone that ends mirroring while still
   USB-attached may leave the state `Streaming` until the user presses Stop or
   unplugs; USB unplug/read failure still errors. This has not been tuned on
   hardware.
6. **Video still traverses USB.** Only decode/render/parse-for-decoder are
   removed. CPU for USB reads/packet framing remains; a mirroring session is
   still negotiated (`HPD1`). There is no “audio-only QuickTime protocol”
   known to us; do not expect zero video USB bandwidth.
7. **Startup transient on slow WASAPI init:** the renderer needs ~300 ms on
   this machine's virtual endpoint to initialize; the live capture path (unlike
   the smoke) enqueues from the first packet and upstream's overflow policy
   (startup 3072 frames / high-water 4096) dropped ~9.8k frames (~0.2 s) in a
   live-paced synthetic run here. Playback still starts and then runs cleanly
   (the smoke preloads the startup quantum, waits for active, then paces → 0
   drops). Expect the first ~0.1–0.2 s of audio to be skipped on such endpoints;
   tune via upstream's audio buffer preference if it matters (not exposed by
   this wrapper/legacy API).
8. **Single legacy session per process/engine**; no concurrent wired sessions,
   no multi-device mixing, no per-session handles. One `WiredEngine` per app.
9. **Output routing:** default render endpoint only (`eRender`/`eMultimedia`);
   no device picker, no exclusive mode, no capture/recording, no microphone
   fallback, no virtual audio cable, no audio file output. Changing the default
   endpoint mid-stream is not handled specially (upstream renderer keeps its
   endpoint).
10. **Audio format:** upstream negotiates 48 kHz stereo S16 PCM with QuickTime;
    other ASBDs go through the WASAPI autoconvert fallback. DTS/AC-3 passthrough
    is not supported (descriptor advertises EDIDAC3Support=0).
11. **Error text:** native `message` strings are largely Simplified Chinese;
    the wrapper provides English enum glosses/`ErrorSummary`. Map codes to your
    localization.
12. **Logs:** `%TEMP%\iPhoneMirror-capture.log` (or `IPHONE_MIRROR_LOG_FILE`),
    rotated by upstream; identifiers are salted fingerprints per run.
    `WiredEngine(logFilePath:)` redirects it. Smoke logs are in
    `smoke/evidence/`.
13. **Driver status heuristic** (§5) may report `Installed` from a binding to a
    *different* previously seen Apple device when several are used; use
    `IsLibusb0DeviceAvailable(udid)` after enumeration for per-device truth.
14. **Existing libusb-win32 1.4.0.0** on this machine vs the pinned 1.2.6.0
    payload; the helper reuses the existing runtime unless `-ForcePayload`.
    Behavior of the upstream transport with 1.4.0.0 was not validated with a
    phone. If unsure, use `-ForcePayload` to match upstream.
15. **Fork patches have limited hardware coverage** (audio-only patch +
    backend-selection fix; 8 modified + 1 new file, +219/−41 lines). On hardware
    we exercised selection/activation/claim/teardown. If audio timing misbehaves,
    first check whether iOS requires different NEED pacing when no decoder
    consumes video (we kept `NEED` credits + `HPD1` intentionally).
16. **The libusb0 helper is mandatory**: `iPhoneMirror.UsbConfigurationSwitch.exe`
    must be next to `WiredAudioEngine.dll`. Missing it gives `-2102` at device
    re-enumeration. Do not rename it.
17. **UsbDk is optional and must never be required.** This machine has UsbDk
    installed by unrelated software; before the fix the engine selected it and
    failed at activation. The fixed engine uses libusb0 first on a
    libusb0-filtered stack and only tries UsbDk when it is installed *and* the
    device is already in QuickTime configuration. No UsbDk install is needed or
    recommended.
18. **GPL-3.0-only**: the DLL and the helper executable are derivatives of
    Mirract; see §10.

---

## 10. Licensing (decision needed)

* `WiredAudioEngine.dll` and `iPhoneMirror.UsbConfigurationSwitch.exe` are
  **GPL-3.0-only** (fork / unchanged upstream copy from Mirract) with
  corresponding source included in `native/` (+ `audio-only.patch`; helper
  sources in `native/src/Core/tools/`). Distributing the WinUI app
  together with this DLL is very likely to make the **combined app** a GPL-3.0
  work: ship/offer the app's Corresponding Source under GPL-3.0, include the
  license texts, and do not add restrictions. **The product owner should
  explicitly accept GPL-3.0 or choose a different core before shipping.**
* If GPL is unacceptable for the product: the older MIT-licensed
  `chotgpt/quicktime_video_hack_windows` (v1.0.0 binaries are in
  `v1.0.0/`) has an audio callback; using it would require writing the audio
  sink/session management ourselves and validating its bundled usbmuxd.exe and
  older driver path — more work and risk, but no copyleft. Source: upstream
  README (GBK) + `QuickTime.h` callbacks (`audio_init`, `audio_process`) and
  recent `fix/qt-audio-playback`; the Qt demo only previews video. We evaluated
  it and kept Mirract Core as primary because it is actively maintained, has
  its own USB activation/restore + error handling + tested WASAPI renderer
  (upstream reports 98 s wired audio, 0 underruns), and does not depend on a
  separately bundled `usbmuxd.exe`.
* libusb (LGPL-2.1, dynamically linked DLL + source included), libusb-win32
  (LGPL-3.0/GPL-3.0, optional driver payload + source included), onnxruntime
  headers (MIT, no binary/model shipped) are covered in `licenses/README.md`
  and `licenses/SOURCE_AVAILABILITY.md`.
* Apple, iPhone, iPad, iOS and QuickTime are trademarks of Apple Inc. This
  project is not affiliated with or endorsed by Apple, RayrenSX, or the libusb
  projects.

---

## 11. Handy paths / commands

* Copy to app output (same folder): `runtime\WiredAudioEngine.dll`,
  `runtime\libusb-1.0.dll`, `runtime\iPhoneMirror.UsbConfigurationSwitch.exe`
  (+ `WiredAudioEngine.cs` as source in the app project; optionally
  `runtime\manifest.json`). Optionally ship `driver\` next to the app for the
  Settings install button.
* Re-run evidence: `powershell -File smoke\run-smoke.ps1 -Dotnet <dotnet.exe>`.
  It runs the C# harness, synthetic PCM→WASAPI, the pure backend-order
  regression test and the read-only live probe (safe with a phone attached).
* **Opt-in real-device capture test** (not part of run-smoke; switches the
  attached iPhone to QuickTime and always restores on Stop):
  `smoke\bin\WiredLiveCaptureTest.exe --dll runtime\WiredAudioEngine.dll --log smoke\evidence\live-capture-native.log --volume 0.5 --timeout 30`
  (exit 0 = real audio packets received; 4 = started but no audio; 1 = start
  error; 5 = stop/restore warning).
* Verify hashes: `Get-FileHash runtime\*.dll -Algorithm SHA256` vs
  `runtime\manifest.json` (or just run the smoke; it checks all 3 files).
* Native log: `%TEMP%\iPhoneMirror-capture.log`; driver log:
  `%ProgramData%\PhoneAudioBridge\wired-driver.log`.
* Wrapper entry point: `engine\WiredCapture\WiredAudioEngine.cs`
  (`PhoneAudioBridge.Wired.WiredEngine`).

---

## 12. Real-device fix log and current status (2026-12-17)

The first app test on a real **iPhone18,3 (iOS 27.3)**, UDID
`00008150-001878e81161401c`, attached through the existing **libusb0** filter
(UpperFilters=libusb0, LowerFilters=AppleLowerFilter, service usbccgp,
libusb-win32 1.4.0.0 runtime) failed. Two root causes were isolated and fixed
in `engine/WiredCapture/`; no driver change, replug or UsbDk change was made.

### 12.1 Failure 1 — UsbDk selected ahead of libusb0 → `-2101`

Symptoms (app log): `usb_backend_order safety=unsafe … order=libusb1_or_usbdk_then_fallback`;
libusb1 `target_not_found`; **`usbdk selected topology=3:2
quicktime_descriptor=false usbdk=true`**; `capture_run … backend=usbdk`;
then `capture_run exception … Apple USB device not found by serial or physical
port`, error code `-2101` at USB activation.

Root cause: unrelated software installs **UsbDk** on this PC
(`C:\Windows\System32\UsbDkHelper.dll`, service `UsbDk` Running/Manual,
`UsbDk.sys`; not installed by PhoneAudioBridge). Because `UsbDkHelper.dll`
exists, `libusb_set_option(LIBUSB_OPTION_USE_USBDK)` succeeds and UsbDk
enumerates the **normal-configuration** Apple composite parent
(`quicktime_descriptor=false`). Upstream's unsafe-stack order tried UsbDk
before libusb0, so UsbDk won the preflight; after the QuickTime configuration
transition through the libusb0 filter, UsbDk's namespace no longer contained
the device and the worker failed — with no cross-backend retry.

Fix (source in `native/`, patch `native/audio-only.patch`):

* new `Capture/UsbBackendSelection.h` — pure `plan_usb_backend_order()`:
  unsafe/libusb0-filtered stack → **libusb1, libusb0, usbdk** (was libusb1,
  usbdk, [active], libusb0); safe stack keeps upstream order
  (active, libusb0, libusb1/usbdk). Same change is in
  `CaptureSession::start()` with an explicit order log.
* preflight guard `backend_needs_quicktime_activation_skip()`: on a
  libusb0-filtered stack, a non-libusb0 candidate that is still in the normal
  configuration is **rejected** (`target_found_normal_config_requires_activation_skipped_on_libusb0_stack`)
  so libusb0 owns the activation; non-libusb0 backends may still be used if the
  device is already in QuickTime configuration.
* `transport::usbdk_available()` (QtUsbTransport.h/.cpp, wraps upstream's
  `UsbDkHelper.dll` check) — UsbDk is only attempted when installed.
* `WiredBackendSelectionTests.exe` — pure regression test, **14/14 PASS**
  incl. the explicit case “libusb0 precedes UsbDk on a libusb0-filtered stack”.

### 12.2 Failure 2 — missing `iPhoneMirror.UsbConfigurationSwitch.exe` → `-2102`

With the ordering fixed, the next app test selected libusb0 correctly and then
failed at device re-enumeration: `USB configuration helper is missing`
(`-2102`). Root cause: the fork omitted upstream `src/Core/tools`, so the
libusb0 path had no helper. `LibUsb0Transport.cpp` resolves
`<dir of WiredAudioEngine.dll>\iPhoneMirror.UsbConfigurationSwitch.exe` and
invokes `activate|restore <serial> <expected_qt_config> <topology>`
(+ `reconnect … <deadline>` for the elevated fallback).

Fix:

* copied upstream (commit 641c55bc, unchanged) `src/Core/tools/UsbConfigurationSwitch.cpp`,
  `UsbDeviceReconnect.cpp`, `UsbDeviceReconnect.h` into `native/src/Core/tools/`;
* added the upstream helper target to `native/CMakeLists.txt` (exact output name,
  static CRT, links cfgmgr32/setupapi/advapi32/libusb0-dynamic.lib);
* shipped **`runtime/iPhoneMirror.UsbConfigurationSwitch.exe`** (515,584 bytes,
  SHA256 `239addf32a4431fccc62368cdd560c43a6f02bb047686bb1e5aad2816e2dbbcb`)
  next to the DLL; `runtime/manifest.json`, `native/build.ps1` (`-Stage`) and
  `native/Update-RuntimeManifest.ps1` updated; helper source is part of the
  GPL corresponding source.

### 12.3 Live verification after both fixes

Tools: `WiredLiveProbe.exe` (read-only) and `WiredLiveCaptureTest.exe` (opt-in
capture; always stops/restores). App was closed; the phone was attached and the
user had unlocked it earlier.

* **Selection**: `usb_backend_order safety=unsafe safety_diagnostic="legacy
  libusb0 is stacked with AppleLowerFilter/AppleKmdfFilter" preferred=libusb1_then_libusb0_then_usbdk
  active_backend=none order=libusb1,libusb0,usbdk`; libusb1 `target_not_found`;
  **libusb0 selected** (`topology=bus-0:00000000:\\.\libusb0-0001--0x05ac-0x12a8`,
  `active_configuration=4`, `quicktime_descriptor=false`); no usbdk attempt.
* **Helper**: `usb_configuration_helper operation=activate exit_code=0`;
  `usb_reenumeration … source=configuration_helper pnp_stable=true`;
  `libusb0_quicktime_open claim=success configuration_initialized=true
  configuration=5 interface=2 exact_serial=true`; state → `Handshaking`.
* **No PING / no audio (both attempts)**: run 1 waited 40 s with empty USB reads
  (`video_frames=0 audio_packets=0`); run 2 logged
  `quicktime_handshake recovery_error=QuickTime bulk write: libusb0 error -116
  control_kick=true` and went to `Error` (failure_kind=3, failure_stage=5,
  error_code=-116). Upstream's documented meaning of this state is “iPhone sent
  no PING; keep the device unlocked”; a bulk-write timeout is consistent with a
  locked/asleep screen. **Audio capture is not yet confirmed.**
* **Restore**: `im_stop_capture=0`; `usb_configuration_helper operation=restore
  exit_code=0`; final state `Stopped` (or Error) with the phone back in normal
  Apple config (MI_00/01/02), `UpperFilters=[libusb0]`,
  `LowerFilters=[AppleLowerFilter]`, `usbccgp`; no process left behind.

### 12.4 Next steps

1. **Unlock the iPhone and keep the screen awake** (temporarily set Auto-Lock to
   Never / tap periodically). Deploy the **3-file runtime** (same folder):
   `WiredAudioEngine.dll` `e83fc939…715be`, `libusb-1.0.dll` `5072054c…f7251`,
   `iPhoneMirror.UsbConfigurationSwitch.exe` `239addf3…dbbcb` (+ manifest).
2. Press Start in the app (or ask the agent to rerun `WiredLiveCaptureTest.exe`).
   Success = state `Streaming` and `AudioPackets` increasing; expect the
   `usb_backend_order … order=libusb1,libusb0,usbdk` log, libusb0 selected, and
   `usb_configuration_helper operation=activate exit_code=0`.
3. If Handshaking still produces no PING with the phone definitely awake:
   capture wired.log and check (a) “Trust This Computer”/pairing (replug + Trust
   on an unlocked phone), (b) whether upstream Mirract's own build gets PING on
   iOS 27.3, (c) the libusb0 helper's `inspect` output (`active_configuration`
   should become 5 after activation). Do not install/alter UsbDk; it is not used.

Current runtime SHA256 (shipped 2026-12-17): engine
`e83fc939fb7873c6cf928660e3829fd6778ceb49daad539162c84c7469b715be` (1,452,544 B);
libusb-1.0 `5072054cb3002ae071f382ad5c2c2b0092d9451c537d0c13444c2b6f968f7251`
(158,720 B); helper
`239addf32a4431fccc62368cdd560c43a6f02bb047686bb1e5aad2816e2dbbcb` (515,584 B).
