# Upstream provenance and fork notes — WiredAudioEngine

## Base

| | |
|---|---|
| Upstream project | [RayrenSX/iPhoneMirror](https://github.com/RayrenSX/iPhoneMirror) (“Mirract”) |
| Base revision | `641c55bc5a90fbe3d0e895b2188ec8e2823bde42` — commit 2026-12-16, tag `v1.8.6-pre2` |
| Upstream license | **GPL-3.0-only** (`LICENSE`, copied to `../licenses/LICENSE-GPL-3.0-Mirract.txt`) |
| Upstream C ABI | `iPhoneMirror/CoreApi.h`, `ApiVersion = 18` (unchanged) |
| Fork build definition | `CMakeLists.txt` in this directory (the upstream root CMake project is **not** used) |
| Fork version string | `1.8.6-pre2+phoneaudiobridge.1` (`IPHONEMIRROR_CORE_VERSION`) |
| Binary name | `WiredAudioEngine.dll` (fork build; exports the same `im_*` C ABI) |

The machine-readable list of runtime files and hashes is
`../runtime/manifest.json`; the smoke harness verifies it on every run.

## Files copied from upstream (byte-identical unless listed as modified)

| Upstream path | Copy in this fork | Notes |
|---|---|---|
| `src/Core/src/**` | `src/Core/src/**` | 23 Core `.cpp` + headers; `tests/` is **not** copied; one new fork header is added (`Capture/UsbBackendSelection.h`) |
| `src/Core/tools/{UsbConfigurationSwitch.cpp,UsbDeviceReconnect.cpp,UsbDeviceReconnect.h}` | `src/Core/tools/` | **copied unchanged (2026-12-17 fix)**; built as `iPhoneMirror.UsbConfigurationSwitch.exe` and shipped in `runtime/` (required by the libusb0 path). Other upstream tools (`LibUsb0Probe.cpp`, `PipelineSwitchProbe.cpp`, `UsbConfigurationSwitch`'s dangerous siblings) are not copied/built |
| `src/Core/include/**` | `src/Core/include/**` | public C ABI header |
| `src/Core/resources/iPhoneMirror.Core.rc.in` | not copied; fork has `resources/WiredAudioEngine.rc.in` | version resource rewritten for fork name/notice |
| `src/Shared/Devices/WirelessDisplayCapability.h`, `AppleDisplayCatalog.generated.h` | `src/Shared/Devices/` | headers required by CoreApi/DeviceManager |
| `src/WirelessHost/*.h` (headers only) | `src/WirelessHost/` | CoreApi includes HostCommon/HttpUrl/IpcProtocol etc.; the WirelessHost `.cpp` programs are not built |
| `src/FrameProviders/FrameProvider.h` | `src/FrameProviders/FrameProvider.h` | included by Core renderer code |
| `third_party/libusb/**` | `third_party/libusb/**` | libusb 1.0.29 headers/import lib/x64 DLL/COPYING |
| `third_party/libusb-win32/**` (include, lib, COPYING_LGPL, libusb0.def) | `third_party/libusb-win32/**` | import library for the delay-loaded `libusb0.dll`; the DLL/sys/installer used by the optional driver helper live under `../driver/` |
| `third_party/onnxruntime/{dml_provider_factory.h,onnxruntime_c_api.h,onnxruntime_ep_c_api.h,LICENSE,RIFE-LICENSE.txt}` | `third_party/onnxruntime/` | headers only; no onnxruntime binary/model is shipped or used in audio-only mode |
| `LICENSE` | `LICENSE` | GPL-3.0-only |
| `THIRD_PARTY_NOTICES.md` | `THIRD_PARTY_NOTICES.upstream.md` | reference only |

Upstream directories **not** copied: `src/App*`, `src/DriverInstaller`,
`src/FrameProviders` implementation, `src/SharedUI`, `src/UxPlayHost`,
`src/VirtualCamera`, `src/WirelessHost/*.cpp`, `src/Core/tests`,
other `src/Core/tools` files, `config/`, `docs/`, `installer/`, `scripts/`,
`third_party/airplay-server` and other AirPlay/MediaCast sources, all image and
localization assets. Those belong to the full Mirract GUI/wireless product and
are not part of this backend.

## Fork modifications

The exact diff against the base revision is `audio-only.patch` (apply with
`git apply` in a clean upstream checkout root; verified with `git apply --check`
+ content equality). **+219 / −41 lines across 8 modified + 1 new file** (the
original audio-only patch plus the 2026-12-17 USB-selection fix):

| File | Change |
|---|---|
| `src/Core/src/Protocol/QuickTimeSession.h` | add `SessionOptions::audio_only` (default `false`) |
| `src/Core/src/Protocol/QuickTimeSession.cpp` | when `audio_only`: keep video packet counting, `NEED` credits and the `Streaming` transition, but do **not** parse or retain the H.264 sample (no decoder input, no allocations for the video payload); `event.video_sample` is an empty marker used only for watchdog/state bookkeeping |
| `src/Core/src/Capture/CaptureSession.cpp` | compile-time `WIRED_AUDIO_ONLY`: set `audio_only` on the protocol session; **do not start the video decoder worker** (`if constexpr (!kAudioOnly)`); skip the “no decoded video frame in 12 s” watchdog; disable the frame-rate/timeout fast-reconnect path; keep an idle session alive while the Apple USB parent is still present instead of enforcing the 10 s media-silence limit; allow AirPlay-projection mode without requiring the native H.264 444 runtime (not used by the wrapper); status message `音频串流中` in audio-only mode. **2026-12-17:** `start()` uses `plan_usb_backend_order()` (libusb1 → libusb0 → usbdk on a libusb0-filtered stack), logs the full order + safety diagnostic, skips UsbDk when `usbdk_available()` is false, and rejects non-libusb0 normal-config candidates on that stack (`backend_needs_quicktime_activation_skip`). Stop/teardown, USB activation/restore, WASAPI path and failure classification are unchanged |
| `src/Core/src/Capture/UsbBackendSelection.h` | **new (fork)**: `enum class UsbBackend`, pure `plan_usb_backend_order()` and `backend_needs_quicktime_activation_skip()`; covered by `WiredBackendSelectionTests` (14 checks) |
| `src/Core/src/Capture/CaptureSession.h` | include `UsbBackendSelection.h`; `UsbBackend` moved from the private class scope to `iPhoneMirror::capture` (same values) |
| `src/Core/src/Transport/QtUsbTransport.h/.cpp` | **new (fork)** `usbdk_available()` — exposes upstream's existing `UsbDkHelper.dll` check so the preflight only tries UsbDk when it is actually installed |
| `src/Core/src/Media/MediaFoundationDecoder.cpp` | build compatibility for Windows SDK 10.0.22000: use numeric `13` for `MFVideoPrimaries_Display_P3` (added to `mfobjects.h` after that SDK; value per Microsoft docs). Video decoding is never reached in the audio-only build |
| `src/WirelessHost/HostCommon.h` | build compatibility for SDK 10.0.22000: guarded fallback definitions for `ERROR_SYSTEM_INTEGRITY_REPUTATION_UNFRIENDLY_FILE` (4580) and `ERROR_SYSTEM_INTEGRITY_WHQL_NOT_SATISFIED` (4583), from Microsoft's winerror.h / win32metadata. Only used by the unused wireless-host code path |

No protocol code was written: the QuickTime packet parser, session protocol
(including HPD1, HPA1, NEED, clock replies, teardown), libusb transports,
Apple USB activation/restore and WASAPI renderer are upstream code, used as-is
aside from the audio-only guards above.

### Real-device fixes (2026-12-17)

The first hardware test (iPhone18,3 / iOS 27.3, libusb0 filter + unrelated
UsbDk installed) exposed two gaps; both are fixed as summarised above and in
`../INTEGRATION.md` §12:

1. **UsbDk won the preflight on the libusb0-filtered stack** (upstream order
   libusb1 → UsbDk → libusb0; UsbDk enumerated the normal-config Apple parent,
   then failed with -2101 after the QuickTime transition). The fork moves
   libusb0 before UsbDk and rejects non-libusb0 candidates that still need
   configuration activation on that stack.
2. **Helper executable missing** — upstream `src/Core/tools/UsbConfigurationSwitch.cpp`
   + `UsbDeviceReconnect.cpp/.h` are now copied (unchanged), built as
   `iPhoneMirror.UsbConfigurationSwitch.exe` and staged next to the DLL.

Live result: libusb1 target_not_found → libusb0 selected → helper
`activate exit_code=0` → QuickTime interface claimed (`configuration=5`,
`interface=2`, `exact_serial=true`) → `Handshaking`. The iPhone sent no PING
during the agent runs (likely locked/asleep; a retry saw the upstream bulk-write
`-116` timeout); Stop restored the normal Apple configuration via helper
`restore exit_code=0`. Audio capture is not yet confirmed on hardware.

### Why the video packets still cross USB

Upstream's QuickTime capture is a screen-mirroring session: iOS starts the
system-audio stream (EAT!) only as part of that session, and it expects a NEED
credit per video packet (FEED). Removing the display request/video credits
would risk stalls and is not validated. The audio-only fork therefore keeps the
transport handshake identical and drops video **before parsing for the
decoder**: no `MediaFoundationVideoDecoder` object is created, the decoder
worker thread is never started, no frame is decoded, no D3D11/D3D12 preview
surface exists, and no video pixels are copied. USB bandwidth for the video
transport is still consumed (that is inherent to the reused QuickTime path);
audio decode/render work is independent.

## Build differences from upstream

* Upstream `src/Core/CMakeLists.txt` compiles the same 23 sources + RC into
  `iPhoneMirror.Core.dll` with the same libraries, defines and `/DELAYLOAD:libusb0.dll`.
  This fork's `CMakeLists.txt` reproduces that target and adds
  `WIRED_AUDIO_ONLY=1`, the forked RC, and an optional `WiredAudioSmoke` test
  executable.
* **2026-12-17:** the upstream helper target
  `iPhoneMirror.UsbConfigurationSwitch` (tools/UsbConfigurationSwitch.cpp +
  tools/UsbDeviceReconnect.cpp, upstream's include dirs/defines/libs) is added
  and installed next to `WiredAudioEngine.dll`. The fork also builds
  `WiredBackendSelectionTests`, `WiredLiveProbe` (read-only) and
  `WiredLiveCaptureTest` (opt-in real-device capture test; never part of
  `run-smoke.ps1`).
* Upstream CMake sets `CMAKE_MSVC_RUNTIME_LIBRARY` to static (`/MT`), so the DLL
  needs no VC++ redistributable. The fork keeps that.
* Upstream also builds `WirelessHost`, `UxPlayHost`, `VirtualCamera` and the
  test suite; those are excluded here.
* The fork was built with MSVC 14.43.34808 (VS 2022 Build Tools 17.13.9),
  Windows SDK 10.0.22000.0 and CMake 4.5.1. The two SDK compatibility tweaks above
  become no-ops on a newer Windows SDK.
* The upstream post-build copies Go/FFmpeg DLLs into a `Wireless/` subfolder for
  the wireless B-mode. This fork never starts wireless capture; those DLLs are
  intentionally not shipped or needed.

## Reproducing / updating

Rebuild: `powershell -File native\build.ps1 -Stage` (needs VS 2022 C++ build
tools, CMake ≥ 3.25). To move to a newer upstream revision: extract the same
source subset, review the delta, try applying `audio-only.patch` (the guards are
small and localised), rebuild, then run `smoke\run-smoke.ps1 -RebuildNative`
which stages a new DLL and regenerates `runtime\manifest.json`. Record the new
revision here and in `runtime\manifest.json`.
`-Stage` also copies the helper to `runtime\` and the test/probe executables to
`smoke\bin\`; `Update-RuntimeManifest.ps1` now requires all three runtime files.

Upstream authors: see the upstream repository's `README`, `THIRD_PARTY_NOTICES`
and git history. This fork is not affiliated with or endorsed by RayrenSX,
Apple Inc., or libusb/libusb-win32.
