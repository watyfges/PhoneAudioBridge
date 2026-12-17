# Third-party notices and licenses — wireless AirPlay runtime

The six DLLs in `../runtime/` are byte-identical, unmodified copies of files from the
official **AirPlayServer v1.4.0** portable release:

- Release: <https://github.com/xenos1337/AirPlayServer/releases/tag/v1.4.0>
- Asset: `AirPlayServer-Portable-x64.zip` (4,000,888 bytes, SHA-256
  `5c7a5b28c6e131ff501cf2f528ce338eb235cc98a73e1291fcdd106762d7f9e5`, matches the
  publisher's `.sha256` asset)
- Built from commit `12238199f1b277415e481b6264619ee1ced05c32` (2026-12-15)

Only the receive-side native DLLs are redistributed: `AirPlayCore.dll`,
`airplay2dll.dll`, `dnssd.dll`, `SDL2.dll`, `avcodec-62.dll`, `avutil-60.dll`.
The WPF app, installer, updater and the release's `swscale-9.dll` / `msys-2.0.dll`
(not loaded at runtime — see `../RUNTIME_MANIFEST.md`) are not included.
`AirPlayEngine.cs`, `smoke/` and the documentation in this folder are project code
and are not part of the upstream release.

License texts for the components below are included in this folder. Some license
texts were not shipped inside the portable archive; they are reproduced in
`additional-notices.txt` from the corresponding upstream source headers so that the
distribution is self-contained.

| Component | In runtime | License | Text / source |
|---|---|---|---|
| AirPlayServer (AirPlayCore, airplay2dll) | `AirPlayCore.dll`, `airplay2dll.dll`, `dnssd.dll` | MIT (project); GPL-3.0, LGPL-2.1+, Apache-2.0 and BSD-3-Clause parts — see rows below | `AirPlayServer-LICENSE.txt`, `THIRD_PARTY_NOTICES.md`; source: <https://github.com/xenos1337/AirPlayServer/tree/12238199f1b277415e481b6264619ee1ced05c32> |
| FFmpeg 8.1.2 (minimal build: H.264/AAC decoders, avcodec, avutil, swscale) | `avcodec-62.dll`, `avutil-60.dll` | LGPL-2.1-or-later | `ffmpeg/LICENSE.md`, `ffmpeg/COPYING.LGPLv2.1`, `ffmpeg/FFMPEG_BUILD_INFO-x64.txt`; source <https://ffmpeg.org/releases/ffmpeg-8.1.2.tar.xz> (SHA-256 `464beb5e7bf0c311e68b45ae2f04e9cc2af88851abb4082231742a74d97b524c`); release source copy <https://github.com/xenos1337/AirPlayServer/releases/download/v1.2.5/ffmpeg-8.1.2.tar.xz> |
| libplist | inside `airplay2dll.dll` | LGPL-2.1-or-later | `libplist/COPYING.LGPLv2.1`; <https://github.com/libimobiledevice/libplist> |
| PlayFair interoperability code | inside `airplay2dll.dll` | **GPL-3.0** | `playfair/COPYING.GPLv3.md`; source `AirPlayServerLib/lib/playfair` in the upstream repo |
| Apple Lossless Audio Codec (ALAC) decoder | inside `airplay2dll.dll` | Apache-2.0 | `alac-LICENSE.txt`; <https://github.com/macosforge/alac> @ `c38887c` |
| SDL 2 | `SDL2.dll` | zlib | `SDL2.txt`; <https://github.com/libsdl-org/SDL> |
| Apple mDNSResponder / DNS-SD client (`dnssd.dll` project) | `dnssd.dll` | BSD-3-Clause (most files); Apache-2.0 (`dnssd.def`, `dllmain.c`) | `additional-notices.txt`; Apache-2.0 full text in `alac-LICENSE.txt`; <https://github.com/apple-oss-distributions/mDNSResponder> |
| shairport/airplay receiver library (Juho Vähä-Herttua) | inside `airplay2dll.dll` (`raop.c`, `airplay.c`, `dnssd.c`, …) | LGPL-2.1-or-later | `libplist/COPYING.LGPLv2.1`; upstream project AirPlayServerLib |
| axTLS crypto (Cameron Rich) | inside `airplay2dll.dll` (`crypto/`) | BSD-3-Clause | `additional-notices.txt` |
| curve25519-donna (Google / Adam Langley) | inside `airplay2dll.dll` (`curve25519/`) | BSD-3-Clause | `additional-notices.txt` |
| http_parser (Joyent / Node contributors) | inside `airplay2dll.dll` | MIT | `additional-notices.txt`; <https://github.com/nodejs/http-parser> |
| ed25519 (Orson Peters) | inside `airplay2dll.dll` (`ed25519/`) | zlib | `additional-notices.txt`; <https://github.com/orlp/ed25519> |

The upstream `THIRD_PARTY_NOTICES.md` (included) is the authoritative summary written
by the AirPlayServer authors; notes above follow its "other vendored source" section
and the license headers in the upstream repository.

## Important: GPL-3.0 (PlayFair) and LGPL source-availability obligations

`airplay2dll.dll` contains PlayFair interoperability code licensed **GPL-3.0**.
The AirPlayServer repository itself is MIT, but the bundled `airplay2dll.dll` is a
combined work that includes GPL-3.0 code. If this runtime is redistributed (inside or
alongside the app), GPL-3.0 requires that recipients receive the corresponding source
of the GPL-covered work and the license text, and that the GPL-3.0 terms are not
restricted. For a public distribution, publish or offer the matching AirPlayServer
source (commit `12238199f1b277415e481b6264619ee1ced05c32`, plus any modifications) and
keep `playfair/COPYING.GPLv3.md` with the distribution. LGPL-2.1+ components
(libplist, shairport, FFmpeg) likewise require the corresponding source and license
notice; the FFmpeg and upstream source URLs above satisfy that for the unmodified
binaries. `dnssd.dll` is built from Apple's open-source mDNSResponder code.

This directory is an engineering notice, not legal advice. Internal use on the user's
own PC still benefits from keeping these files together with the app; public
distribution should be reviewed against GPL-3.0/LGPL-2.1+ before release.

## Not bundled

- **Microsoft Visual C++ runtime** (`MSVCP140.dll`, `VCRUNTIME140.dll`,
  `VCRUNTIME140_1.dll`) — loaded from `System32` (14.51.36247.0 on the test machine)
  and **not** redistributed here. It is a prerequisite (see `../INTEGRATION.md`).
  Do not ship the older 14.42 redistributable app-locally: it crashed the native core
  immediately after `ap_start` on this machine.
- **Apple Bonjour for Windows** — pre-existing prerequisite. `dnssd.dll` is only the
  DNS-SD client; the service (`mDNSResponder.exe`) is not part of this folder.
- **.NET runtime** — not bundled; the app supplies its own .NET 10 runtime.
