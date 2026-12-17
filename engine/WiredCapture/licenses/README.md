# Third-party licenses and notices — wired USB audio backend

This folder contains the license texts and source-availability material for
everything shipped under `engine/WiredCapture/`. Read this together with
`../INTEGRATION.md` and `../native/UPSTREAM.md`.

## What is in the shipped app payload

| Component | Shipped as | Version / revision | License | License text |
|---|---|---|---|---|
| Mirract Core (iPhoneMirror) — audio-only fork | `runtime/WiredAudioEngine.dll` | upstream `641c55bc5a90fbe3d0e895b2188ec8e2823bde42` (v1.8.6-pre2) + fork patch | **GPL-3.0-only** | `LICENSE-GPL-3.0-Mirract.txt` |
| Mirract Core helper (`src/Core/tools/UsbConfigurationSwitch.cpp` + `UsbDeviceReconnect.cpp/.h`, upstream unchanged) | `runtime/iPhoneMirror.UsbConfigurationSwitch.exe` | upstream `641c55bc…` | **GPL-3.0-only** | `LICENSE-GPL-3.0-Mirract.txt` |
| libusb | `runtime/libusb-1.0.dll` | 1.0.29 | **LGPL-2.1-or-later** | `libusb-COPYING-LGPL-2.1.txt`; source in `source/libusb-1.0.29.tar.bz2` |
| libusb-win32 (user-mode DLL + kernel filter, optional driver install) | `driver/amd64/libusb0.dll`, `driver/amd64/libusb0.sys`, `driver/amd64/install-filter.exe` | 1.2.6.0 | **LGPL-3.0 + GPL-3.0** (mixed; both texts provided) | `libusb-win32-COPYING_LGPL.txt`, `libusb-win32-COPYING_GPL.txt`; source in `source/libusb-win32-src-1.2.6.0.zip` |
| ONNX Runtime headers | compiled into the engine translation unit (no onnxruntime binary or model is shipped) | headers pinned by upstream | MIT | `onnxruntime-LICENSE.txt` |
| RIFE frame-interpolation model | **not shipped / not used** (`WIRED_AUDIO_ONLY` never invokes it) | — | upstream RIFE license retained for completeness | `onnxruntime-RIFE-LICENSE.txt` |
| Microsoft Windows SDK / MSVC runtime | **not redistributed** (static CRT `/MT`; Windows DLLs are OS components) | VS 2022 17.13, SDK 10.0.22000 | Microsoft terms | n/a |
| Upstream Mirract third-party notices | reference | as of base revision | various | `THIRD_PARTY_NOTICES-upstream.md` |

The upstream notice file lists many components used by the full Mirract GUI /
AirPlay host (FFmpeg, UxPlay, AirPlayServer, WPF-UI, Markdig, onnxruntime
binaries, …). **Those components are not included in this backend**: this
deliverable ships only `WiredAudioEngine.dll`,
`iPhoneMirror.UsbConfigurationSwitch.exe`, `libusb-1.0.dll`, and the
optional libusb-win32 amd64 driver payload. The upstream notice is included for
provenance, not as a claim that those binaries are present.

## GPL-3.0-only — important product decision

`WiredAudioEngine.dll` is a **derivative work** of Mirract's GPL-3.0-only
`iPhoneMirror.Core`. The helper executable is an unchanged upstream copy from
the same GPL-3.0-only source tree. Both are published under GPL-3.0-only.

* The complete corresponding source needed to rebuild both binaries is included
  in `../native/` (upstream source subset including `src/Core/tools/` + the
  exact fork patch), so shipping them inside this repository is
  license-compliant.
* If the WinUI application is distributed to third parties as a combined
  product with this DLL, treat the combined work as subject to GPL-3.0: you
  must convey the Corresponding Source (this `native/` tree and the app source)
  and cannot impose additional restrictions that contradict GPL-3.0. Get a
  licensing decision from the product owner before shipping a proprietary app
  with this DLL. The alternative MIT core
  (`chotgpt/quicktime_video_hack_windows`) avoids this but is older and was not
  integrated here — see `../INTEGRATION.md` §“Why Mirract Core”.
* Unless someone adds a separate written exception, **there is no warranty**,
  as stated in GPL-3.0 §§15–16.

See `SOURCE_AVAILABILITY.md` for the exact source-offer wording and file map.
