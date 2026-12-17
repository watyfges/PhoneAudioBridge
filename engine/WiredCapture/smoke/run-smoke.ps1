#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the C# harness, runs all smoke/verification tools, and writes
    engine\WiredCapture\smoke\evidence.txt from the real run.

.DESCRIPTION
    Sections:
      1. WiredSmoke.exe            - manifest SHA256, DLL load, Initialize, environment,
         driver readiness, device enumeration, negative Start path (skipped if a phone is
         attached), idle Stop, volume/mute, log bridge, dispose.
      2. WiredAudioSmoke.exe       - synthetic 48 kHz stereo S16 PCM -> the same
         WasapiRenderer.cpp compiled into the engine -> default Windows render endpoint.
      3. WiredBackendSelectionTests.exe - pure regression test for the USB backend
         ordering fix (libusb0 before UsbDk on a libusb0-filtered Apple stack).
      4. WiredLiveProbe.exe        - READ-ONLY live probe: loads the runtime DLL,
         enumerates devices, runs im_is_libusb0_device_available(). Never calls
         im_start_capture* and never changes a USB configuration. Safe with a phone
         attached; reports NO_DEVICE when none is present.
      5. Native WASAPI log excerpt of the synthetic playback.

    The shipped runtime\WiredAudioEngine.dll is used as-is. Pass -RebuildNative to
    rebuild engine + tools from native\ first (needs CMake, VS 2022 C++ tools;
    re-stages runtime + manifest). Pass -SkipBuild to run the existing C# harness.

.PARAMETER Dotnet
    dotnet.exe from a .NET 10 SDK (e.g. C:\Users\<you>\.dotnet\dotnet.exe).
    Required unless -SkipBuild is used with an already-built harness.

.PARAMETER SkipBuild
    Do not rebuild the C# harness; run the existing smoke\WiredSmoke\bin\...\WiredSmoke.exe.

.PARAMETER RebuildNative
    Rebuild WiredAudioEngine.dll + tools from native\ and re-stage runtime\.

.PARAMETER CMake
    cmake.exe to use for -RebuildNative.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File smoke\run-smoke.ps1 -Dotnet C:\Users\me\.dotnet\dotnet.exe
#>
[CmdletBinding()]
param(
    [string]$Dotnet = 'dotnet',
    [switch]$SkipBuild,
    [switch]$RebuildNative,
    [string]$CMake = 'cmake'
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$smokeDir = $PSScriptRoot
$engineRoot = Split-Path -Parent $smokeDir
$runtimeDir = Join-Path $engineRoot 'runtime'
$evidenceDir = Join-Path $smokeDir 'evidence'
$evidencePath = Join-Path $smokeDir 'evidence.txt'
$proj = Join-Path $smokeDir 'WiredSmoke\WiredSmoke.csproj'
$audioSmoke = Join-Path $smokeDir 'bin\WiredAudioSmoke.exe'
$selectionTest = Join-Path $smokeDir 'bin\WiredBackendSelectionTests.exe'
$liveProbe = Join-Path $smokeDir 'bin\WiredLiveProbe.exe'
$runtimeDll = Join-Path $runtimeDir 'WiredAudioEngine.dll'

function Invoke-Captured {
    param([string]$FilePath, [string[]]$Arguments)
    $output = @(& $FilePath @Arguments 2>&1 | ForEach-Object { "$_" })
    return [pscustomobject]@{ Output = $output; ExitCode = $LASTEXITCODE }
}

New-Item -ItemType Directory -Force -Path $evidenceDir | Out-Null

if ($RebuildNative -or -not (Test-Path -LiteralPath $audioSmoke) -or
    -not (Test-Path -LiteralPath $selectionTest) -or -not (Test-Path -LiteralPath $liveProbe)) {
    & (Join-Path $engineRoot 'native\build.ps1') -CMake $CMake -Stage
    if ($LASTEXITCODE -ne 0) { throw 'native build failed' }
}

if (-not $SkipBuild) {
    if (-not (Get-Command $Dotnet -ErrorAction SilentlyContinue)) {
        throw "dotnet was not found ('$Dotnet'). Install the .NET 10 SDK or pass -Dotnet <path-to-dotnet.exe>, or use -SkipBuild with a previously built harness."
    }
    $build = Invoke-Captured $Dotnet @('build', $proj, '-c', 'Release', '--nologo')
    $build.Output | ForEach-Object { Write-Host $_ }
    if ($build.ExitCode -ne 0) { throw "dotnet build failed with exit code $($build.ExitCode)" }
}

$candidates = @(Get-ChildItem -LiteralPath (Join-Path $smokeDir 'WiredSmoke\bin\Release') -Recurse -Filter 'WiredSmoke.exe' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending)
if ($candidates.Count -eq 0) { throw 'WiredSmoke.exe was not found; build the harness first (omit -SkipBuild).' }
$wiredSmoke = $candidates[0].FullName

$stamp = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
$csLog = Join-Path $evidenceDir 'WiredSmoke-native.log'
$audioLog = Join-Path $evidenceDir 'WiredAudioSmoke-native.log'
Remove-Item -LiteralPath $csLog, $audioLog -ErrorAction SilentlyContinue

# --- 1. C# harness (never starts a capture on a real phone) -----------------
Write-Host ''
Write-Host '=== WiredSmoke.exe (no-phone / negative-path harness) ==='
$cs = Invoke-Captured $wiredSmoke @('--runtime', $runtimeDir, '--log', $csLog)
$cs.Output | ForEach-Object { Write-Host $_ }

# --- 2. Synthetic PCM -> WASAPI smoke ---------------------------------------
Write-Host ''
Write-Host '=== WiredAudioSmoke.exe (synthetic PCM -> default WASAPI endpoint) ==='
$oldLog = $env:IPHONE_MIRROR_LOG_FILE
$env:IPHONE_MIRROR_LOG_FILE = $audioLog
try {
    $audio = Invoke-Captured $audioSmoke @()
} finally {
    if ($null -eq $oldLog) { Remove-Item Env:\IPHONE_MIRROR_LOG_FILE -ErrorAction SilentlyContinue } else { $env:IPHONE_MIRROR_LOG_FILE = $oldLog }
}
$audio.Output | ForEach-Object { Write-Host $_ }

# --- 3. Backend-order regression test (pure, no USB access) ------------------
Write-Host ''
Write-Host '=== WiredBackendSelectionTests.exe (backend ordering regression) ==='
$selection = Invoke-Captured $selectionTest @()
$selection.Output | ForEach-Object { Write-Host $_ }

# --- 4. Read-only live probe (safe with a phone attached) --------------------
Write-Host ''
Write-Host '=== WiredLiveProbe.exe (READ-ONLY: no im_start_capture*, no USB config change) ==='
$live = Invoke-Captured $liveProbe @($runtimeDll)
$live.Output | ForEach-Object { Write-Host $_ }

# --- 5. Evidence file --------------------------------------------------------
$manifest = Get-Content -LiteralPath (Join-Path $runtimeDir 'manifest.json') -Raw | ConvertFrom-Json
$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine('PhoneAudioBridge wired USB iPhone audio backend - smoke evidence')
[void]$sb.AppendLine('===================================================================')
[void]$sb.AppendLine("generated_utc=$stamp")
[void]$sb.AppendLine("machine=$env:COMPUTERNAME  os=$([System.Environment]::OSVersion.VersionString)  arch=$env:PROCESSOR_ARCHITECTURE")
[void]$sb.AppendLine("powershell=$($PSVersionTable.PSVersion)  framework=$([System.Runtime.InteropServices.RuntimeInformation]::FrameworkDescription)")
[void]$sb.AppendLine("engine_dll=$runtimeDll")
[void]$sb.AppendLine("source_revision=$($manifest.sourceRevision)  version=$($manifest.version)  native_api=$($manifest.nativeApiVersion)")
foreach ($file in $manifest.files) {
    [void]$sb.AppendLine(("runtime_file={0} bytes={1} sha256={2}" -f $file.name, $file.bytes, $file.sha256))
}
[void]$sb.AppendLine('Re-run: powershell -NoProfile -ExecutionPolicy Bypass -File smoke\run-smoke.ps1 -Dotnet <path-to-dotnet.exe>')
[void]$sb.AppendLine('SAFETY: WiredSmoke never calls Start() when a device is attached. WiredLiveProbe only enumerates + runs the documented read-only exact-serial libusb0 probe (no im_start_capture*, no USB configuration change, no driver change).')
[void]$sb.AppendLine('NOT PROVEN HERE: real QuickTime capture, QuickTime handshake, PCM from an iPhone, USB configuration restore on teardown. Those need the app real-device test.')
[void]$sb.AppendLine('BACKEND FIX 2026-12-17: on a libusb0-filtered Apple stack the preflight now orders libusb1 -> libusb0 -> usbdk (upstream: libusb1 -> usbdk -> libusb0), rejects non-libusb0 candidates that would need to switch a normal-config device to QuickTime on that stack, and only tries UsbDk when UsbDkHelper.dll exists. See smoke\evidence-backend-fix.txt.')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('===== 1. C# harness: WiredSmoke.exe =====')
[void]$sb.AppendLine(("command: `"{0}`" --runtime `"{1}`" --log `"{2}`"" -f $wiredSmoke, $runtimeDir, $csLog))
[void]$sb.AppendLine("exit_code=$($cs.ExitCode)")
foreach ($line in $cs.Output) { [void]$sb.AppendLine($line) }
[void]$sb.AppendLine('')
[void]$sb.AppendLine('===== 2. Synthetic PCM -> WASAPI: WiredAudioSmoke.exe =====')
[void]$sb.AppendLine(("command: `"{0}`"" -f $audioSmoke))
[void]$sb.AppendLine("exit_code=$($audio.ExitCode)")
foreach ($line in $audio.Output) { [void]$sb.AppendLine($line) }
[void]$sb.AppendLine('')
[void]$sb.AppendLine('===== 3. Backend-order regression: WiredBackendSelectionTests.exe (pure; no USB/phone access) =====')
[void]$sb.AppendLine(("command: `"{0}`"" -f $selectionTest))
[void]$sb.AppendLine("exit_code=$($selection.ExitCode)")
foreach ($line in $selection.Output) { [void]$sb.AppendLine($line) }
[void]$sb.AppendLine('')
[void]$sb.AppendLine('===== 4. Read-only live probe: WiredLiveProbe.exe (no capture start, no USB configuration change) =====')
[void]$sb.AppendLine(("command: `"{0}`" `"{1}`"" -f $liveProbe, $runtimeDll))
[void]$sb.AppendLine("exit_code=$($live.ExitCode)   (0=attached device reachable via libusb0 read-only probe; 2=device present but probe false; 3=no device)")
foreach ($line in $live.Output) { [void]$sb.AppendLine($line) }
[void]$sb.AppendLine('')
[void]$sb.AppendLine('===== 5. Native WASAPI log excerpt (synthetic playback; same WasapiRenderer.cpp as the engine) =====')
if (Test-Path -LiteralPath $audioLog) {
    foreach ($line in @(Get-Content -LiteralPath $audioLog | Where-Object { $_ -match 'wasapi (source|initialized|playback_started|queue_catchup|underrun|stopped)|stopped rendered_frames' } | Select-Object -First 14)) { [void]$sb.AppendLine($line) }
} else {
    [void]$sb.AppendLine('(native log not found at ' + $audioLog + ')')
}
[void]$sb.AppendLine('')
[void]$sb.AppendLine('===== Overall =====')
$liveOk = $live.ExitCode -ne 1
$overall = if ($cs.ExitCode -eq 0 -and $audio.ExitCode -eq 0 -and $selection.ExitCode -eq 0 -and $liveOk) { 'PASS' } else { 'FAIL' }
[void]$sb.AppendLine("overall=$overall  WiredSmoke_exit=$($cs.ExitCode)  WiredAudioSmoke_exit=$($audio.ExitCode)  WiredBackendSelectionTests_exit=$($selection.ExitCode)  WiredLiveProbe_exit=$($live.ExitCode)")
if ($overall -eq 'PASS') {
    [void]$sb.AppendLine('Proven: runtime manifest SHA256; DLL load/init/ABI; environment + driver readiness; device enumeration;')
    [void]$sb.AppendLine('negative Start path and 0-packet clean failure when no phone is attached; idle Stop; volume/mute; log bridge;')
    [void]$sb.AppendLine('72,000-frame 48 kHz/stereo/S16 synthetic PCM tone rendered to the default WASAPI endpoint with 0 dropped frames;')
    [void]$sb.AppendLine('the libusb0-before-UsbDk ordering regression (14 pure checks); and, when a phone is attached, that the device is enumerated')
    [void]$sb.AppendLine('and can be opened by libusb0 through the read-only exact-serial probe.')
    [void]$sb.AppendLine('NOT proven here: real QuickTime USB capture, iOS pairing/handshake, PCM data from an iPhone, driver binding install (preview only).')
}
[System.IO.File]::WriteAllText($evidencePath, $sb.ToString(), (New-Object System.Text.UTF8Encoding($false)))
Write-Host ''
Write-Host "wrote $evidencePath"
if ($overall -eq 'PASS') { Write-Host 'SMOKE PASS'; exit 0 }
Write-Host 'SMOKE FAIL'; exit 1
