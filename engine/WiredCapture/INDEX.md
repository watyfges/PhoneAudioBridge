# engine/WiredCapture — quick index

Audio-only wired (USB/QuickTime) iPhone capture backend for the PhoneAudioBridge
WinUI app. Built by reusing Mirract's mature C++ core; see `INTEGRATION.md` for
the full integration guide.

**Start here:** [`INTEGRATION.md`](INTEGRATION.md).

| I need… | Path |
|---|---|
| Device/capture API for the app | `WiredAudioEngine.cs` (`PhoneAudioBridge.Wired.WiredEngine`) |
| Files to copy next to the app exe (same folder) | `runtime/WiredAudioEngine.dll`, `runtime/libusb-1.0.dll`, `runtime/iPhoneMirror.UsbConfigurationSwitch.exe` (hashes in `runtime/manifest.json`) |
| USB backend / real-device fixes | `INTEGRATION.md` §12; helper source `native/src/Core/tools/`; ordering tests `smoke/bin/WiredBackendSelectionTests.exe` |
| Native ABI / P/Invoke contract | wrapper file above + `native/src/Core/include/iPhoneMirror/CoreApi.h` |
| Driver status + one-click install | `WiredEngine.GetDriverStatus()`; `driver/Install-WiredAudioFilter.ps1` (elevated, reuses Mirract's libusb-win32 payload/approach) |
| Driver removal / rollback | `driver/Uninstall-WiredAudioFilter.ps1`; see `INTEGRATION.md` §5 |
| Proof / evidence | `smoke/evidence.txt` (post-fix run), `smoke/evidence-backend-fix.txt`, `smoke/driver-preview.txt`, `smoke/evidence/*.log`; re-run `smoke/run-smoke.ps1` |
| Opt-in real-device capture test | `smoke/bin/WiredLiveCaptureTest.exe` (switches the attached iPhone to QuickTime and always restores on Stop; not part of run-smoke) |
| Rebuild the DLL | `native/build.ps1 -Stage`; provenance/build notes in `native/UPSTREAM.md` |
| Licenses / GPL source availability | `licenses/README.md`, `licenses/SOURCE_AVAILABILITY.md` |

Current status (2026-12-17): the backend, wrapper, smoke harnesses and driver
tooling are built and the **synthetic 72,000-frame PCM tone plays through the
default WASAPI endpoint with 0 dropped frames**. A real-device test exposed and
fixed two blockers: **UsbDk was selected before libusb0** on the libusb0-filtered
stack, and the **libusb0 configuration helper was missing**. After the fixes, a
live run reaches **libusb0 activation via the helper → QuickTime interface claimed
→ Handshaking**; **real audio is not confirmed yet** because the phone sent no
PING during the agent runs (likely locked — retest with it awake). See
`INTEGRATION.md` §7D/§12. `WiredAudioEngine.dll` and the helper are
**GPL-3.0-only** — a product licensing decision is required before shipping a
proprietary app (`INTEGRATION.md` §10).
