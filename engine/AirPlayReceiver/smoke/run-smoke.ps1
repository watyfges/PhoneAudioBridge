<#
.SYNOPSIS
    Builds and runs the AirPlay receiver smoke harness.

.DESCRIPTION
    Produces engine\AirPlayReceiver\smoke\evidence.txt. The harness needs a DNS-SD
    responder on 127.0.0.1:5354; normally that is Apple's "Bonjour Service".
    If the service is stopped and nothing is listening on 5354, this script can start
    the TEST-ONLY user-mode copy of Apple's mDNSResponder.exe kept under
    research\airplay\mdns-user (created during development because the service could
    not be started non-elevated). That copy is NOT part of the product and is NOT
    shipped; the script stops it again when it started it itself. Use -NoUserModeMdns
    to run strictly against the installed Bonjour service.

.PARAMETER Dotnet
    Path to dotnet.exe. Defaults to $env:DOTNET_EXE, then PATH, then the SDK used
    during development (%TEMP%\dotnet-sdk\dotnet.exe).

.PARAMETER Evidence
    Where the harness writes its report. Default: smoke\evidence.txt.

.PARAMETER IdleSeconds
    Length of the idle resource-sampling window. Default: 3.

.PARAMETER NoRename
    Skip the live receiver-name change check.

.PARAMETER NoRestart
    Skip the second Start/Stop cycle.

.PARAMETER NoUserModeMdns
    Never start the test-only user-mode mDNS responder.

.PARAMETER NoBuild
    Run the already built harness without building.

.PARAMETER VisibleHost
    Show the host window on purpose (--visible-host) to verify that AirPlayCore's
    own video child stays hidden even when the host window is visible.

.EXAMPLE
    powershell -NoProfile -File .\run-smoke.ps1
#>
[CmdletBinding()]
param(
    [string]$Dotnet = '',
    [string]$Evidence = '',
    [int]$IdleSeconds = 3,
    [switch]$NoRename,
    [switch]$NoRestart,
    [switch]$NoUserModeMdns,
    [switch]$NoBuild,
    [switch]$VisibleHost
)

$ErrorActionPreference = 'Stop'

# Windows PowerShell 5.1 does not populate $PSScriptRoot in parameter defaults.
if (-not $Evidence) { $Evidence = Join-Path $PSScriptRoot 'evidence.txt' }

$root = Split-Path -Parent $PSScriptRoot
$runtime = Join-Path $root 'runtime'
$project = Join-Path $PSScriptRoot 'Smoke.csproj'
$exe = Join-Path $PSScriptRoot 'bin\Release\net10.0\AirPlaySmoke.exe'

function Test-DnsSdIpc {
    $listener = Get-NetTCPConnection -LocalPort 5354 -State Listen -ErrorAction SilentlyContinue
    return [bool]$listener
}

# --- 1. locate the .NET 10 SDK -------------------------------------------------
if (-not $Dotnet) {
    if ($env:DOTNET_EXE) {
        $Dotnet = $env:DOTNET_EXE
    }
    else {
        # SDK used while developing this backend. The machine also has a runtime-only
        # dotnet on PATH, so the known working SDK is preferred when it exists.
        if ($env:TEMP) {
            $candidate = Join-Path $env:TEMP 'dotnet-sdk\dotnet.exe'
            if (Test-Path $candidate) { $Dotnet = $candidate }
        }
        if (-not $Dotnet -and (Get-Command dotnet -ErrorAction SilentlyContinue)) {
            $Dotnet = (Get-Command dotnet).Source
        }
    }
}
if (-not $Dotnet -or -not (Test-Path $Dotnet)) {
    throw 'A .NET 10 SDK was not found. Pass -Dotnet <path-to-dotnet.exe> or set DOTNET_EXE.'
}

if (-not (Test-Path (Join-Path $runtime 'AirPlayCore.dll'))) {
    throw "Runtime not found at $runtime"
}

# --- 2. build ----------------------------------------------------------------
if (-not $NoBuild) {
    Write-Host "Building $project ..."
    & $Dotnet build $project -c Release --nologo -v m
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
if (-not (Test-Path $exe)) {
    throw "Harness binary not found at $exe (run without -NoBuild)."
}

# --- 3. make sure a DNS-SD responder is available -----------------------------
$service = Get-Service -Name 'Bonjour Service' -ErrorAction SilentlyContinue
$serviceRunning = $service -and ($service.Status -eq 'Running')
$startedDaemon = $null

if (-not $serviceRunning -and -not (Test-DnsSdIpc)) {
    if ($NoUserModeMdns) {
        Write-Warning "'Bonjour Service' is stopped and nothing listens on 127.0.0.1:5354. The harness is expected to fail with ServerError=Bonjour."
    }
    else {
        $daemon = [System.IO.Path]::GetFullPath((Join-Path $root '..\..\research\airplay\mdns-user\mDNSResponder.exe'))
        if (Test-Path $daemon) {
            Write-Host "Bonjour Service is stopped; starting the TEST-ONLY user-mode mDNSResponder (-server) for this run..." -ForegroundColor Yellow
            $startedDaemon = Start-Process -FilePath $daemon -ArgumentList '-server' -PassThru -WindowStyle Hidden
            for ($i = 0; $i -lt 30 -and -not (Test-DnsSdIpc); $i++) { Start-Sleep -Milliseconds 200 }
            if (-not (Test-DnsSdIpc)) {
                Write-Warning 'The test-only mDNSResponder did not open 127.0.0.1:5354; the harness is expected to report ServerError=Bonjour.'
            }
        }
        else {
            Write-Warning "'Bonjour Service' is stopped and no test-only mDNSResponder exists at $daemon. Start the service (elevated) or the harness will report ServerError=Bonjour."
        }
    }
}
elseif (-not $serviceRunning) {
    Write-Host 'Bonjour Service is stopped, but a DNS-SD responder is already listening on 127.0.0.1:5354; using it.' -ForegroundColor Yellow
}

# --- 4. run ------------------------------------------------------------------
$harnessArgs = @('--runtime', $runtime, '--evidence', $Evidence, '--idle-seconds', "$IdleSeconds")
if ($NoRename) { $harnessArgs += '--no-rename' }
if ($NoRestart) { $harnessArgs += '--no-restart' }
if ($VisibleHost) { $harnessArgs += '--visible-host' }

$harnessExit = 1
try {
    & $exe @harnessArgs
    $harnessExit = $LASTEXITCODE
}
finally {
    if ($startedDaemon -and -not $startedDaemon.HasExited) {
        Stop-Process -Id $startedDaemon.Id -Force -ErrorAction SilentlyContinue
    }
}

Write-Host ''
if ($harnessExit -eq 0) {
    Write-Host "SMOKE PASS. Evidence: $Evidence" -ForegroundColor Green
}
else {
    Write-Host "SMOKE FAILED (exit $harnessExit). Evidence: $Evidence" -ForegroundColor Red
}
exit $harnessExit
