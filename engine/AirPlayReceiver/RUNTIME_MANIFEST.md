# Runtime manifest — AirPlay wireless receiver (`runtime/`)

A machine-readable copy of this manifest is in [`runtime-manifest.json`](runtime-manifest.json).

## Source

| Item | Value |
|---|---|
| Upstream project | [xenos1337/AirPlayServer](https://github.com/xenos1337/AirPlayServer) (fork of fingergit/airplay2-win) |
| Version / tag | **v1.4.0**, published 2026-12-15 |
| Commit | `12238199f1b277415e481b6264619ee1ced05c32` |
| Release page | <https://github.com/xenos1337/AirPlayServer/releases/tag/v1.4.0> |
| Asset used | `AirPlayServer-Portable-x64.zip` — 4,000,888 bytes, SHA-256 `5c7a5b28c6e131ff501cf2f528ce338eb235cc98a73e1291fcdd106762d7f9e5` |
| Checksum | Matches the publisher's `AirPlayServer-Portable-x64.sha256` (`5c7a5b28…f9e5`) |
| Build identity check | `AirPlayServer.exe` ProductVersion = `1.4.0+12238199f1b277415e481b6264619ee1ced05c32` |
| Download URL | <https://github.com/xenos1337/AirPlayServer/releases/download/v1.4.0/AirPlayServer-Portable-x64.zip> |
| License | Project MIT; bundled third-party licenses include **GPL-3.0** (PlayFair), LGPL-2.1-or-later (FFmpeg, libplist, shairport), Apache-2.0 (ALAC), BSD-3-Clause (mDNSResponder, axTLS, curve25519), MIT (http_parser), zlib (SDL2, ed25519). See [`licenses/README.md`](licenses/README.md). |

The release ZIP was downloaded from the official GitHub release, its SHA-256 was verified
against the published `.sha256` asset, extracted into `research/airplay/portable/`, and
inspected with `dumpbin /dependents` and loaded-module inspection. The six files below are
byte-identical, unmodified copies from that archive.

## Files in `runtime/` — 6 files, 5,047,296 bytes (4.81 MiB)

| File | Size (bytes) | SHA-256 | Role |
|---|---:|---|---|
| `AirPlayCore.dll` | 102,400 | `85cf64e98a2303bdb031438775d9f353a278ea30af3f28191df1327b7cbe561a` | C API receiver core: AirPlay server, SDL video/audio, D3D11 renderer (the wrapper's P/Invoke target) |
| `airplay2dll.dll` | 440,320 | `6d1e821c69c55277e1441bc4678b77e77e747da54be7732a559df919dfff3639` | AirPlay/RAOP protocol, ALAC/AAC/H.264 decode, Bonjour registration (links avcodec/avutil) |
| `dnssd.dll` | 51,200 | `577e63a2b3fc6bafea834b40a830753653edc61bdd03a6818ef25f9956f3ed83` | Apple mDNSResponder DNS-SD client built by AirPlayServer (TCP loopback to 127.0.0.1:5354) |
| `SDL2.dll` | 1,599,488 | `32ef4501d8c81b7f34e700da215f14ec52d61d11c7c18756d9c38d6e4f24ec1a` | Audio output device + Direct3D 11 hidden renderer |
| `avcodec-62.dll` | 1,845,248 | `447d9ed7cf6d8e83f533eafff5c34cc6f787af87e05287d63bcac8168e89d97f` | FFmpeg 8.1.2 minimal build: H.264 + AAC decoders only |
| `avutil-60.dll` | 1,008,640 | `961001274b82ad2949e408782f3fcddae2aa079344ae11d60db28a5b3df70401` | FFmpeg support library |

Timestamps of the copied files were not preserved; their contents match by SHA-256.

## Why only these six

* `AirPlayCore.dll` imports only `airplay2dll.dll`, `SDL2.dll` and OS DLLs. `airplay2dll.dll`
  imports `avcodec-62.dll` and `avutil-60.dll`; `dnssd.dll` is loaded dynamically by
  `airplay2dll.dll` from its own directory. That is the complete dependency closure
  (`dumpbin /dependents`).
* A running receiver was inspected with `Process.Modules`: exactly these six DLLs were loaded
  from `runtime/`. From the official archive the extra `swscale-9.dll` (1,067,008 bytes) and
  `msys-2.0.dll` (3,510,519 bytes) were **not loaded** and are not needed (no shipped DLL
  imports `msys-2.0.dll`; `swscale` is never called by AirPlayCore). They were trimmed.
* The WPF UI, updater, installer, `.deps.json` / `.runtimeconfig.json` and the `App` managed
  binaries are not needed to receive AirPlay and were excluded.
* **Not bundled:** Microsoft Visual C++ runtime (`MSVCP140.dll`, `VCRUNTIME140.dll`,
  `VCRUNTIME140_1.dll`). It is a prerequisite (see `INTEGRATION.md`). Tested working:
  system-installed **14.51.36247.0**; an app-local 14.42.34433 copy crashed the native core
  immediately after `ap_start`, so do **not** bundle the older redistributable.
* **Not bundled:** Apple Bonjour. `dnssd.dll` is only the DNS-SD client; the pre-existing
  `Bonjour Service` (`C:\Program Files\Bonjour\mDNSResponder.exe`) must be running for the
  receiver to advertise itself. On the test machine an equivalent user-mode test daemon was
  used because the service could not be started without elevation (see `INTEGRATION.md`).
* **Not bundled:** .NET runtime (the host WinUI app supplies it).

## Verify the copy

```powershell
Get-ChildItem .\runtime\*.dll | Get-FileHash -Algorithm SHA256
Get-Content .\runtime-manifest.json | ConvertFrom-Json | Select-Object totalBytes
```

The smoke harness prints the same size/SHA-256 table at the top of `smoke/evidence.txt`.
