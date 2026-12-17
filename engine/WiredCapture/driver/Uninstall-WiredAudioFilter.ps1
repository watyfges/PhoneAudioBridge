#Requires -Version 5.1
<#
.SYNOPSIS
    Removes the libusb0 upper filter from wired Apple mobile USB parent(s).

.DESCRIPTION
    Counterpart to Install-WiredAudioFilter.ps1. Reuses the bundled libusb-win32
    1.2.6.0 install-filter.exe with `u -di=<instance id>` (the same rollback
    sequence Mirract's driver manager uses). Only the UpperFilters binding is
    removed; the Apple parent driver was never replaced.

    Targets:
      * -DeviceInstanceId given  -> only that Apple USB parent;
      * otherwise                -> every Apple mobile USB parent in the device
                                    registry that currently lists libusb0 in
                                    UpperFilters (works even if the iPhone is
                                    not attached right now).

    The system runtime files (%SystemRoot%\System32\libusb0.dll,
    ...\drivers\libusb0.sys) and the `libusb0` kernel service are deliberately
    NOT deleted: other libusb-win32 users may share them, and deleting a loaded
    kernel driver while an Apple stream is active is unsafe. After removing the
    filter, replug the iPhone. If you want a completely clean machine, see the
    manual cleanup commands in INTEGRATION.md (only when nothing else uses
    libusb-win32).

    Requires an elevated (Administrator) PowerShell unless -WhatIf is used.
    Use -WhatIf to preview without changing anything.

.PARAMETER DeviceInstanceId
    Exact Apple USB parent instance id, e.g. USB\VID_05AC&PID_12A8\00008110...

.PARAMETER WhatIf
    Print the plan and exit without making any change. Works without elevation.

.PARAMETER LogPath
    Optional log file. Default: %ProgramData%\PhoneAudioBridge\wired-driver.log
#>
[CmdletBinding()]
param(
    [string]$DeviceInstanceId,
    [switch]$WhatIf,
    [string]$LogPath = (Join-Path $env:ProgramData 'PhoneAudioBridge\wired-driver.log')
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$InstallerHash = 'DF2ABF387893332F28C4DF68B10A6B176DC9706142055DCCCCF447F5A9CEDE2D'
$ApplePidPattern = '1290|1291|1292|1293|1294|1297|1299|129A|129C|129D|129E|129F|12A0|12A1|12A2|12A3|12A4|12A5|12A6|12A8|12A9|12AA|12AB|12AC'
$AppleParentPattern = '^USB\\VID_05AC&PID_(' + $ApplePidPattern + ')\\[A-Za-z0-9][A-Za-z0-9-]{6,39}$'
$installer = Join-Path $PSScriptRoot 'amd64\install-filter.exe'

function Write-Log {
    param([string]$Message)
    $line = '[{0}] {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Message
    Write-Host $line
    if (-not $WhatIf) {
        try {
            $dir = Split-Path -Parent $LogPath
            if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
            Add-Content -LiteralPath $LogPath -Value $line -Encoding UTF8
        } catch { }
    }
}

function Test-Admin {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    return ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Test-AllowedAppleParent {
    param([string]$InstanceId)
    return ($InstanceId -match $AppleParentPattern) -and ($InstanceId -notmatch '&MI_')
}

function Get-UpperFilters {
    param([string]$InstanceId)
    $key = Join-Path 'HKLM:\SYSTEM\CurrentControlSet\Enum' $InstanceId
    try {
        $props = Get-ItemProperty -LiteralPath $key -ErrorAction Stop
        if ($null -eq $props.UpperFilters) { return @() }
        return @($props.UpperFilters | Where-Object { $_ })
    } catch { return @() }
}

function Get-BoundAppleParents {
    $result = @()
    $usbRoot = 'HKLM:\SYSTEM\CurrentControlSet\Enum\USB'
    foreach ($vendor in @(Get-ChildItem -LiteralPath $usbRoot -ErrorAction SilentlyContinue)) {
        if ($vendor.PSChildName -notmatch '^VID_05AC&PID_[0-9A-Fa-f]{4}$') { continue }
        foreach ($instance in @(Get-ChildItem -LiteralPath $vendor.PSPath -ErrorAction SilentlyContinue)) {
            $full = 'USB\' + $vendor.PSChildName + '\' + $instance.PSChildName
            if (-not (Test-AllowedAppleParent $full)) { continue }
            if (@(Get-UpperFilters $full) -contains 'libusb0') { $result += $full }
        }
    }
    return @($result | Sort-Object -Unique)
}

Write-Log 'PhoneAudioBridge wired-audio libusb0 filter uninstaller'
Write-Log "script=$PSCommandPath whatif=$([bool]$WhatIf) admin=$(Test-Admin)"

if (-not (Test-Path -LiteralPath $installer)) { throw "Bundled install-filter.exe is missing: $installer" }
$actualHash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToUpperInvariant()
if ($actualHash -ne $InstallerHash) { throw "Bundled install-filter.exe hash mismatch: expected $InstallerHash actual $actualHash" }
Write-Log 'install-filter.exe hash verified'

if (-not $WhatIf -and -not (Test-Admin)) {
    Write-Log 'ERROR: Administrator rights are required. Re-run from an elevated PowerShell (UAC). No change was made.'
    exit 5
}

$bound = @(Get-BoundAppleParents)
Write-Log ("filter_bound_apple_parents={0}" -f $bound.Count)

$targets = @()
if ($DeviceInstanceId) {
    $DeviceInstanceId = $DeviceInstanceId.Trim()
    if (-not (Test-AllowedAppleParent $DeviceInstanceId)) { throw "Not an allowed Apple mobile USB parent instance id: $DeviceInstanceId" }
    $targets = @($DeviceInstanceId)
} elseif ($bound.Count -eq 0) {
    Write-Log 'NOTHING_TO_DO: No Apple mobile USB parent currently has libusb0 in UpperFilters. The Apple USB stack is untouched.'
    exit 0
} else {
    $targets = $bound
}

$failed = 0
foreach ($target in $targets) {
    $before = @(Get-UpperFilters $target)
    if ($before -notcontains 'libusb0') {
        Write-Log "skip $target (no libusb0 filter bound)"
        continue
    }
    if ($WhatIf) {
        Write-Log "WHATIF would run: `"$installer`" u `"-di=$target`" (currently UpperFilters=$($before -join ','))"
        continue
    }
    Write-Log "running: install-filter.exe u -di=$target (UpperFilters before: $($before -join ','))"
    Push-Location (Join-Path $PSScriptRoot 'amd64')
    try {
        $output = & $installer 'u' "-di=$target" 2>&1
        $code = $LASTEXITCODE
    } finally {
        Pop-Location
    }
    foreach ($line in @($output)) { if ($null -ne $line -and "$line".Trim()) { Write-Log ("install-filter: " + "$line".Trim()) } }
    $after = @(Get-UpperFilters $target)
    Write-Log ("UpperFilters after: " + ($after -join ','))
    if ($code -ne 0 -or ($after -contains 'libusb0')) {
        Write-Log "ERROR: could not remove libusb0 filter from $target (install-filter exit=$code)"
        $failed++
    } else {
        Write-Log "OK: libusb0 filter removed from $target"
    }
}

if ($WhatIf) {
    Write-Log 'WHATIF complete. No change made.'
    exit 0
}
if ($failed -ne 0) {
    Write-Log "FAILED: $failed target(s) still have the libusb0 filter. Replug the iPhone and retry, or remove 'libusb0' manually from the parent device UpperFilters value in Device Manager."
    exit 1
}
Write-Log 'SUCCESS: libusb0 upper filter removed. Replug the iPhone so Apple''s normal USB stack binds again.'
Write-Log 'NOTE: System32\libusb0.dll, System32\drivers\libusb0.sys and the libusb0 kernel service were left in place (shared runtime). Manual cleanup is documented in INTEGRATION.md.'
exit 0
