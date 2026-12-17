#Requires -Version 5.1
<#
.SYNOPSIS
    Regenerates runtime\manifest.json (SHA256, size, source revision) from the
    files currently present in engine\WiredCapture\runtime.

.DESCRIPTION
    Run this after rebuilding/staging WiredAudioEngine.dll so the manifest
    matches the shipped binaries. The no-phone smoke harness verifies every
    file listed here before loading the DLL.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$engineRoot = Split-Path -Parent $PSScriptRoot
$runtimeDir = Join-Path $engineRoot 'runtime'
$dll = Join-Path $runtimeDir 'WiredAudioEngine.dll'
$libusb = Join-Path $runtimeDir 'libusb-1.0.dll'
$helper = Join-Path $runtimeDir 'iPhoneMirror.UsbConfigurationSwitch.exe'
if (-not (Test-Path -LiteralPath $dll)) { throw "Missing $dll" }
if (-not (Test-Path -LiteralPath $libusb)) { throw "Missing $libusb; copy native\third_party\libusb\bin\x64\libusb-1.0.dll here." }
if (-not (Test-Path -LiteralPath $helper)) { throw "Missing $helper; copy it from the native build output (required next to WiredAudioEngine.dll for the libusb0 USB configuration switch)." }

$files = @()
foreach ($name in 'WiredAudioEngine.dll', 'libusb-1.0.dll', 'iPhoneMirror.UsbConfigurationSwitch.exe') {
    $path = Join-Path $runtimeDir $name
    $license = switch ($name) {
        'WiredAudioEngine.dll' { 'GPL-3.0-only (derived from Mirract iPhoneMirror.Core)' }
        'iPhoneMirror.UsbConfigurationSwitch.exe' { 'GPL-3.0-only (derived from Mirract Core tools)' }
        default { 'LGPL-2.1-or-later / see third_party/libusb/COPYING' }
    }
    $files += [ordered]@{
        name    = $name
        bytes   = (Get-Item -LiteralPath $path).Length
        sha256  = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
        license = $license
    }
}

$manifest = [ordered]@{
    schema             = 1
    product            = 'PhoneAudioBridge Wired Audio Engine'
    engine             = 'WiredAudioEngine.dll'
    nativeApiVersion   = 18
    version            = '1.8.6-pre2+phoneaudiobridge.1'
    builtUtc           = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    architecture       = 'x64'
    sourceRepository   = 'https://github.com/RayrenSX/iPhoneMirror'
    sourceRevision     = '641c55bc5a90fbe3d0e895b2188ec8e2823bde42'
    sourceTag          = 'v1.8.6-pre2'
    sourceLicense      = 'GPL-3.0-only'
    fork               = 'Audio-only fork of Mirract C++ Core; patch in native/audio-only.patch; sources in native/'
    helper             = 'iPhoneMirror.UsbConfigurationSwitch.exe must sit next to WiredAudioEngine.dll (LibUsb0Transport resolves it from the DLL directory); used for libusb0 QuickTime activate/restore/reconnect.'
    builtWith          = 'MSVC 14.43.34808 (VS 2022 BuildTools), Windows SDK 10.0.22000.0, CMake 4.5.1'
    files              = $files
    runtimeDependenciesNotShipped = @(
        [ordered]@{
            name   = 'libusb0.dll'
            path   = '%SystemRoot%\System32\libusb0.dll'
            reason = 'Installed with the libusb-win32 filter driver; WiredAudioEngine delay-loads it, so the engine loads and initializes without it.'
        }
    )
    companionFiles = @('WiredAudioEngine.cs', 'smoke/evidence.txt', 'licenses/', 'INTEGRATION.md')
}

$json = $manifest | ConvertTo-Json -Depth 8
$manifestPath = Join-Path $runtimeDir 'manifest.json'
[System.IO.File]::WriteAllText($manifestPath, $json, (New-Object System.Text.UTF8Encoding($false)))
Write-Host "wrote $manifestPath"
foreach ($file in $files) { Write-Host ("  {0} bytes={1} sha256={2}" -f $file.name, $file.bytes, $file.sha256) }
