# Source availability — WiredAudioEngine (GPL-3.0-only) and bundled LGPL components

`engine/WiredCapture/runtime/WiredAudioEngine.dll` is a modified version of
**Mirract / iPhoneMirror.Core**; `runtime/iPhoneMirror.UsbConfigurationSwitch.exe`
is built from unchanged upstream `src/Core/tools` sources (same GPL-3.0-only
tree, same base revision):

* Upstream project: https://github.com/RayrenSX/iPhoneMirror
* Base revision: `641c55bc5a90fbe3d0e895b2188ec8e2823bde42` (tag `v1.8.6-pre2`)
* Upstream license: GPL-3.0-only (`LICENSE-GPL-3.0-Mirract.txt`)
* Modification: audio-only fork (“PhoneAudioBridge”), version string
  `1.8.6-pre2+phoneaudiobridge.1`, built with `WIRED_AUDIO_ONLY=1`.

## Complete corresponding source for the DLL

Everything needed to rebuild `WiredAudioEngine.dll` is part of this repository:

| Item | Path |
|---|---|
| Upstream Core source subset (unmodified upstream files) | `../native/src/Core/`, `../native/src/Shared/`, `../native/src/WirelessHost/*.h`, `../native/src/FrameProviders/FrameProvider.h` |
| Helper executable source (upstream unchanged) | `../native/src/Core/tools/{UsbConfigurationSwitch.cpp, UsbDeviceReconnect.cpp, UsbDeviceReconnect.h}` |
| Fork modifications (exact unified diff, applies to the base revision) | `../native/audio-only.patch` |
| Build definition (source list, defines, libraries, version resource) | `../native/CMakeLists.txt`, `../native/resources/WiredAudioEngine.rc.in` |
| Reproducible build script | `../native/build.ps1`; output staging + manifest regeneration `../native/Update-RuntimeManifest.ps1` |
| Vendored upstream dependencies used to build it | `../native/third_party/libusb/`, `../native/third_party/libusb-win32/`, `../native/third_party/onnxruntime/` (headers) |
| License texts | this folder |

The four upstream `CMakeLists.txt` files used as the source-of-truth list are
recorded in `../native/UPSTREAM.md`; they are not needed at build time because
`../native/CMakeLists.txt` reproduces the exact `iPhoneMirror.Core` target
source list.

## Written offer (GPL-3.0 §6 / LGPL-3.0 §4)

Whoever conveys a binary of this backend (for example inside the WinUI app) must
also convey the Corresponding Source. For this repository the source is
included in-tree; when distributing installers or builds outside the repository,
include the `engine/WiredCapture/native/` tree (or a written offer valid for at
least three years to provide it for no more than the cost of physically
performing source distribution). The distributor of the app is responsible for
that offer and for the app's own GPL-3.0 obligations when this DLL is part of a
combined work.

## Bundled LGPL components

| Component | Shipped binary | Corresponding source included | Notes |
|---|---|---|---|
| libusb 1.0.29 | `runtime/libusb-1.0.dll` | `source/libusb-1.0.29.tar.bz2` (LGPL-2.1, dynamic linking) | The DLL is dynamically linked and can be replaced by any compatible build of libusb-1.0; no static relink of the app is required. Official source: https://github.com/libusb/libusb/releases/tag/v1.0.29 |
| libusb-win32 1.2.6.0 | `driver/amd64/libusb0.dll`, `driver/amd64/libusb0.sys`, `driver/amd64/install-filter.exe` | `source/libusb-win32-src-1.2.6.0.zip` (upstream's vendored source archive; SHA256 `f3faf094c9b3415ede42eeb5032feda2e71945f13f0ca3da58ca10dcb439bfee`) | Mixed LGPL-3.0 / GPL-3.0 parts; both texts in this folder. Only needed for the optional per-device filter install. |

## Vendored dependency notes

* `native/third_party/libusb/` and `native/third_party/libusb-win32/` are copied
  byte-for-byte from the upstream revision and keep their COPYING files.
* `native/third_party/onnxruntime/` contains three MIT-licensed header files
  only. No onnxruntime DLL, no RIFE model and no model weights are shipped, and
  the audio-only build never initializes that code path.
* The Windows SDK, MSVC runtime, Direct3D/Media Foundation/MMDevice libraries are
  operating-system components and are not redistributed.
* The driver payload is the same libusb-win32 1.2.6.0 payload Mirract's GPL
  driver manager embeds, with SHA256 values pinned by upstream
  (`DriverConstants.cs`).

## No warranty

The software and binaries are provided “AS IS”, without warranty of any kind, to
the extent permitted by applicable law (GPL-3.0 §§15–16, LGPL-2.1/3.0).
