"""Regenerate native/audio-only.patch for the PhoneAudioBridge fork (post UsbDk +
USB configuration helper fixes). Compares upstream Mirract at commit 641c55bc
(reconstructed under %TEMP%/PhoneAudioBridge-upstream/641c55bc) with the fork."""
import difflib
import os
import sys

upstream = os.path.join(os.environ.get("TEMP", r"C:\Users\Administrator\AppData\Local\Temp"),
                        "PhoneAudioBridge-upstream", "641c55bc")
fork = r"D:\coding\iPhoneAudio\new\engine\WiredCapture\native"
out = os.path.join(fork, "audio-only.patch")

MODIFIED = [
    "src/Core/src/Capture/CaptureSession.cpp",
    "src/Core/src/Capture/CaptureSession.h",
    "src/Core/src/Protocol/QuickTimeSession.h",
    "src/Core/src/Protocol/QuickTimeSession.cpp",
    "src/Core/src/Media/MediaFoundationDecoder.cpp",
    "src/WirelessHost/HostCommon.h",
    "src/Core/src/Transport/QtUsbTransport.h",
    "src/Core/src/Transport/QtUsbTransport.cpp",
]
NEW_FILES = [
    "src/Core/src/Capture/UsbBackendSelection.h",
]

def read(path):
    with open(path, "r", encoding="utf-8", newline="") as fh:
        return fh.read().splitlines(keepends=True)

chunks = []
stats = []
for rel in MODIFIED:
    a = read(os.path.join(upstream, rel.replace("/", os.sep)))
    b = read(os.path.join(fork, rel.replace("/", os.sep)))
    diff = list(difflib.unified_diff(a, b, fromfile="a/" + rel, tofile="b/" + rel, n=3))
    added = sum(1 for l in diff if l.startswith("+") and not l.startswith("+++"))
    removed = sum(1 for l in diff if l.startswith("-") and not l.startswith("---"))
    stats.append((rel, added, removed))
    if diff:
        chunks.append("".join(diff))
    else:
        print("UNCHANGED:", rel)
for rel in NEW_FILES:
    b = read(os.path.join(fork, rel.replace("/", os.sep)))
    diff = list(difflib.unified_diff([], b, fromfile="/dev/null", tofile="b/" + rel, n=3))
    added = sum(1 for l in diff if l.startswith("+") and not l.startswith("+++"))
    stats.append((rel + " (NEW)", added, 0))
    chunks.append("".join(diff))

total_added = sum(s[1] for s in stats)
total_removed = sum(s[2] for s in stats)
header = (
    "# PhoneAudioBridge wired audio-only fork of Mirract C++ Core\n"
    "# Upstream: https://github.com/RayrenSX/iPhoneMirror\n"
    "# Base revision: 641c55bc5a90fbe3d0e895b2188ec8e2823bde42 (v1.8.6-pre2)\n"
    "# Apply with: git apply --directory=. audio-only.patch  (from a clean upstream checkout root)\n"
    "# License: GPL-3.0-only (the fork is a derivative work of Mirract)\n"
    "#\n"
    "# Includes: audio-only capture patch, build-SDK compatibility fallbacks,\n"
    "# PhoneAudioBridge USB backend selection fix (libusb0 before UsbDk on a\n"
    "# libusb0-filtered Apple stack + activation guard), and usbdk_available().\n"
    "# Upstream tools/UsbConfigurationSwitch.cpp, UsbDeviceReconnect.{cpp,h} are\n"
    "# copied unchanged (see native/UPSTREAM.md); they are not part of this diff.\n"
    "#\n"
)
with open(out, "w", encoding="utf-8", newline="\n") as fh:
    fh.write(header)
    fh.write("\n".join(chunks))
print(f"wrote {out}: {os.path.getsize(out)} bytes")
for name, added, removed in stats:
    print(f"  {name}: +{added} -{removed}")
print(f"TOTAL: +{total_added} -{total_removed} across {len(MODIFIED)} modified + {len(NEW_FILES)} new")
