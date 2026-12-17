#Requires -Version 5.1
<#
.SYNOPSIS
    Builds WiredAudioEngine.dll (audio-only fork of Mirract Core) and the native
    synthetic WASAPI smoke executable from engine/WiredCapture/native.

.DESCRIPTION
    Requirements:
      * Visual Studio 2022 with the "Desktop development with C++" workload
        (MSVC v143 + Windows SDK 10.0.22000 or newer; the VS 2022 generator is used),
      * CMake >= 3.25 on PATH or passed via -CMake (e.g. from `pip install cmake`).
        CMake 4.5.1 was used for the shipped build.
      * Windows PowerShell 5.1+ (the scripts were validated with 5.1).

    The CMake build recreates an audio-only WIRED_AUDIO_ONLY=1 build of the
    patched Mirract Core. It does not build the Mirract GUI, the wireless
    hosts, the virtual camera, or the upstream test suite.

.PARAMETER CMake
    Path to cmake.exe. Defaults to `cmake` from PATH.

.PARAMETER BuildDir
    Out-of-tree build directory. Defaults to %TEMP%\PhoneAudioBridge-build\native
    so no build tree is left inside engine/WiredCapture.

.PARAMETER Stage
    Copy WiredAudioEngine.dll and third_party\libusb\bin\x64\libusb-1.0.dll into
    ..\runtime\ and regenerate ..\runtime\manifest.json (SHA256 + size). Also
    copies WiredAudioSmoke.exe to ..\smoke\bin\. Without -Stage only the build
    directory is populated.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File native\build.ps1 -Stage
.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File native\build.ps1 -CMake "C:\tools\cmake\bin\cmake.exe" -Stage
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$CMake = 'cmake',
    [string]$BuildDir = (Join-Path $env:TEMP 'PhoneAudioBridge-build\native'),
    [switch]$Stage
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$nativeDir = $PSScriptRoot
$engineRoot = Split-Path -Parent $nativeDir
$runtimeDir = Join-Path $engineRoot 'runtime'
$smokeBin = Join-Path $engineRoot 'smoke\bin'

function Invoke-Native {
    param([string]$FilePath, [string[]]$Arguments)
    Write-Host "> $FilePath $($Arguments -join ' ')"
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Command failed with exit code ${LASTEXITCODE}: $FilePath" }
}

if (-not (Get-Command $CMake -ErrorAction SilentlyContinue) -and -not (Test-Path -LiteralPath $CMake)) {
    throw "cmake was not found ('$CMake'). Install CMake >= 3.25 (e.g. 'python -m pip install cmake') or pass -CMake <path-to-cmake.exe>."
}
if (-not (Get-Command cl.exe -ErrorAction SilentlyContinue)) {
    # CMake's Visual Studio generator finds MSVC by itself, so this is only a hint.
    Write-Host 'NOTE: cl.exe is not on PATH; the Visual Studio generator will locate MSVC using vswhere.'
}

$vsGenerator = 'Visual Studio 17 2022'
$cache = Join-Path $BuildDir 'CMakeCache.txt'
if (-not (Test-Path -LiteralPath $cache)) {
    Invoke-Native $CMake @('-S', $nativeDir, '-B', $BuildDir, '-G', $vsGenerator, '-A', 'x64')
} else {
    Write-Host "Reusing existing CMake build directory: $BuildDir"
}

Invoke-Native $CMake @('--build', $BuildDir, '--config', $Configuration, '--parallel')

$outDir = Join-Path $BuildDir $Configuration
$dll = Join-Path $outDir 'WiredAudioEngine.dll'
$smokeExe = Join-Path $outDir 'WiredAudioSmoke.exe'
$selectionExe = Join-Path $outDir 'WiredBackendSelectionTests.exe'
$probeExe = Join-Path $outDir 'WiredLiveProbe.exe'
$helperExe = Join-Path $outDir 'iPhoneMirror.UsbConfigurationSwitch.exe'
$liveCaptureExe = Join-Path $outDir 'WiredLiveCaptureTest.exe'
if (-not (Test-Path -LiteralPath $dll)) { throw "Build did not produce $dll" }
if (-not (Test-Path -LiteralPath $smokeExe)) { throw "Build did not produce $smokeExe" }
if (-not (Test-Path -LiteralPath $selectionExe)) { throw "Build did not produce $selectionExe" }
if (-not (Test-Path -LiteralPath $probeExe)) { throw "Build did not produce $probeExe" }
if (-not (Test-Path -LiteralPath $helperExe)) { throw "Build did not produce $helperExe" }
if (-not (Test-Path -LiteralPath $liveCaptureExe)) { throw "Build did not produce $liveCaptureExe" }

Write-Host "built: $dll ($((Get-Item -LiteralPath $dll).Length) bytes)"
Write-Host "built: $smokeExe ($((Get-Item -LiteralPath $smokeExe).Length) bytes)"
Write-Host "built: $selectionExe ($((Get-Item -LiteralPath $selectionExe).Length) bytes)"
Write-Host "built: $probeExe ($((Get-Item -LiteralPath $probeExe).Length) bytes)"
Write-Host "built: $helperExe ($((Get-Item -LiteralPath $helperExe).Length) bytes)"
Write-Host "built: $liveCaptureExe ($((Get-Item -LiteralPath $liveCaptureExe).Length) bytes)"

if ($Stage) {
    New-Item -ItemType Directory -Force -Path $runtimeDir, $smokeBin | Out-Null
    Copy-Item -LiteralPath $dll -Destination (Join-Path $runtimeDir 'WiredAudioEngine.dll') -Force
    Copy-Item -LiteralPath (Join-Path $nativeDir 'third_party\libusb\bin\x64\libusb-1.0.dll') -Destination (Join-Path $runtimeDir 'libusb-1.0.dll') -Force
    Copy-Item -LiteralPath $smokeExe -Destination (Join-Path $smokeBin 'WiredAudioSmoke.exe') -Force
    Copy-Item -LiteralPath $selectionExe -Destination (Join-Path $smokeBin 'WiredBackendSelectionTests.exe') -Force
    Copy-Item -LiteralPath $probeExe -Destination (Join-Path $smokeBin 'WiredLiveProbe.exe') -Force
    Copy-Item -LiteralPath $helperExe -Destination (Join-Path $runtimeDir 'iPhoneMirror.UsbConfigurationSwitch.exe') -Force
    Copy-Item -LiteralPath $liveCaptureExe -Destination (Join-Path $smokeBin 'WiredLiveCaptureTest.exe') -Force
    & (Join-Path $nativeDir 'Update-RuntimeManifest.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'Update-RuntimeManifest.ps1 failed' }
    Write-Host "staged runtime into: $runtimeDir"
    Write-Host "staged native smoke into: $smokeBin"
} else {
    Write-Host 'No -Stage requested: runtime/ and manifest were not touched.'
}
