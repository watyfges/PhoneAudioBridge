#Requires -Version 5.1
<#
.SYNOPSIS
    Installs the libusb-win32 1.2.6.0 upper-filter on ONE wired Apple mobile USB
    parent so WiredAudioEngine.dll can open the QuickTime USB interface.

.DESCRIPTION
    PhoneAudioBridge wired-audio backend helper. This is NOT a custom driver: it
    deploys the same libusb-win32 1.2.6.0 payload and the same `install-filter`
    command sequence used by Mirract's driver manager (RayrenSX/iPhoneMirror,
    GPL-3.0-only). The Apple USB parent driver is left in place; libusb0 is only
    added as an upper filter on the selected composite parent.

    Flow:
      1. verify the bundled payload hashes (pinned to upstream's constants);
      2. pick exactly one present Apple mobile USB parent (VID_05AC + known
         capture PID, never an &MI_ child, never AirPods/Watch/etc.);
      3. reuse an already-installed libusb0 runtime/service when present,
         otherwise deploy amd64\libusb0.dll + amd64\libusb0.sys (with backup);
         -ForcePayload replaces an existing runtime with the pinned 1.2.6.0 files;
      4. run `install-filter.exe i -di=<instance id>`;
      5. verify UpperFilters contains libusb0 and the kernel service exists;
      6. ask the user to replug the iPhone so the new stack binds.

    Requires an elevated (Administrator) PowerShell. UAC is unavoidable: files are
    written to System32 and a device UpperFilters value is changed.
    Use -WhatIf to preview without changing anything (no elevation needed).

.PARAMETER DeviceInstanceId
    Exact Apple USB parent instance id, e.g. USB\VID_05AC&PID_12A8\00008110...
    Optional when exactly one eligible present iPhone/iPad is attached.

.PARAMETER ForcePayload
    Replace an existing libusb0 runtime (any version) with the bundled, hash-
    pinned 1.2.6.0 files. By default an existing runtime service is reused.

.PARAMETER WhatIf
    Print the plan and exit without making any change. Works without elevation.

.PARAMETER LogPath
    Optional log file. Default: %ProgramData%\PhoneAudioBridge\wired-driver.log

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File Install-WiredAudioFilter.ps1
.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File Install-WiredAudioFilter.ps1 -WhatIf
#>
[CmdletBinding()]
param(
    [string]$DeviceInstanceId,
    [switch]$ForcePayload,
    [switch]$WhatIf,
    [string]$LogPath = (Join-Path $env:ProgramData 'PhoneAudioBridge\wired-driver.log')
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

# SHA256 values pinned by upstream Mirract (DriverConstants.cs) for libusb-win32
# 1.2.6.0 amd64. The x86 DLL is intentionally not shipped: WiredAudioEngine.dll
# is x64-only, so the SysWOW64 copy affects nothing in this app.
$PayloadHashes = [ordered]@{
    'amd64\install-filter.exe' = 'DF2ABF387893332F28C4DF68B10A6B176DC9706142055DCCCCF447F5A9CEDE2D'
    'amd64\libusb0.dll'        = '4F18B5D2C28AA66B648C8683C6D09B52B92CBBEE85984BBEFAD5F38A64BC2A14'
    'amd64\libusb0.sys'        = '8058F2AFE6EF96A7D2DED432997FD8655970C9EA75A938EE4557D6A2CB4CC989'
}

# Mirract's Apple mobile capture PIDs (config/apple-mobile-capture-pids.txt).
$ApplePidPattern = '1290|1291|1292|1293|1294|1297|1299|129A|129C|129D|129E|129F|12A0|12A1|12A2|12A3|12A4|12A5|12A6|12A8|12A9|12AA|12AB|12AC'
$AppleParentPattern = '^USB\\VID_05AC&PID_(' + $ApplePidPattern + ')\\[A-Za-z0-9][A-Za-z0-9-]{6,39}$'
$System32 = Join-Path $env:SystemRoot 'System32'
$RuntimeDllDest = Join-Path $System32 'libusb0.dll'
$RuntimeSysDest = Join-Path $System32 'drivers\libusb0.sys'
$ServiceKey = 'HKLM:\SYSTEM\CurrentControlSet\Services\libusb0'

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

function Get-PresentAppleParents {
    $result = @()
    try {
        $devices = @(Get-PnpDevice -PresentOnly -ErrorAction Stop)
    } catch {
        Write-Log "WARN: Get-PnpDevice unavailable ($($_.Exception.Message)); cannot auto-detect a present iPhone."
        return @()
    }
    foreach ($d in $devices) {
        if ($d.InstanceId -and (Test-AllowedAppleParent $d.InstanceId)) { $result += $d.InstanceId }
    }
    return @($result | Sort-Object -Unique)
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

function Get-Sha256 {
    param([string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant()
}

function Test-Payload {
    foreach ($relative in $PayloadHashes.Keys) {
        $path = Join-Path $PSScriptRoot $relative
        if (-not (Test-Path -LiteralPath $path)) { throw "Bundled driver payload is missing: $relative" }
        $actual = Get-Sha256 $path
        if ($actual -ne $PayloadHashes[$relative]) { throw "Bundled driver payload hash mismatch for ${relative}: expected $($PayloadHashes[$relative]) actual $actual" }
    }
}

# ---------------------------------------------------------------------------
Write-Log 'PhoneAudioBridge wired-audio libusb0 filter installer'
Write-Log "script=$PSCommandPath whatif=$([bool]$WhatIf) force_payload=$([bool]$ForcePayload) admin=$(Test-Admin)"

Test-Payload
Write-Log 'payload hashes verified (install-filter.exe 1.2.6.0, libusb0.dll 1.2.6.0, libusb0.sys 1.2.6.0)'
$installer = Join-Path $PSScriptRoot 'amd64\install-filter.exe'

if (-not $WhatIf -and -not (Test-Admin)) {
    Write-Log 'ERROR: Administrator rights are required. Re-run from an elevated PowerShell (UAC). No change was made.'
    exit 5
}

# ----- target selection -----------------------------------------------------
$present = @(Get-PresentAppleParents)
$bound = @(Get-BoundAppleParents)
Write-Log ("present_apple_parents={0} filter_bound_apple_parents={1}" -f $present.Count, $bound.Count)

$target = $null
if ($DeviceInstanceId) {
    $DeviceInstanceId = $DeviceInstanceId.Trim()
    if (-not (Test-AllowedAppleParent $DeviceInstanceId)) { throw "Not an allowed Apple mobile USB parent instance id: $DeviceInstanceId" }
    $target = $DeviceInstanceId
    if ($present -notcontains $target) { Write-Log "WARN: $target is not present right now; binding will apply when Windows next enumerates it." }
} else {
    $needing = @($present | Where-Object { $bound -notcontains $_ })
    if ($present.Count -eq 0) {
        Write-Log 'NO_DEVICE: No Apple iPhone/iPad USB parent is currently present. Connect and unlock the iPhone with a data cable (and tap Trust if prompted), then run this installer again.'
        exit 3
    }
    if ($needing.Count -eq 0) {
        Write-Log 'ALREADY_INSTALLED: Every present Apple mobile USB parent already has the libusb0 filter. If capture still fails, unplug and replug the iPhone.'
        exit 0
    }
    if ($needing.Count -gt 1) {
        Write-Log ('MULTIPLE_DEVICES: More than one Apple mobile device is present. Re-run with -DeviceInstanceId set to one of: ' + ($needing -join '; '))
        exit 4
    }
    $target = $needing[0]
}

if ($bound -contains $target) {
    Write-Log "ALREADY_INSTALLED: $target already has libusb0 in its UpperFilters. No change needed. Replug the iPhone if capture still fails."
    exit 0
}

# ----- runtime files / service ---------------------------------------------
$haveDll = Test-Path -LiteralPath $RuntimeDllDest
$haveSys = Test-Path -LiteralPath $RuntimeSysDest
$haveService = Test-Path -LiteralPath $ServiceKey
$runtimeReady = $haveDll -and $haveSys -and $haveService
$existingVersion = ''
if ($haveDll) { try { $existingVersion = (Get-Item -LiteralPath $RuntimeDllDest).VersionInfo.FileVersion } catch { } }
Write-Log ("runtime: libusb0.dll={0} libusb0.sys={1} service={2} existing_dll_version='{3}'" -f $haveDll, $haveSys, $haveService, $existingVersion)

if ($runtimeReady -and -not $ForcePayload) {
    Write-Log 'reusing the existing libusb0 kernel runtime/service; only the per-device filter will be bound'
} else {
    Write-Log 'deploying bundled libusb-win32 1.2.6.0 amd64 runtime files (existing files, if any, are backed up first)'
}

Write-Log "target_apple_parent=$target"
if ($WhatIf) {
    if (-not ($runtimeReady -and -not $ForcePayload)) {
        Write-Log "WHATIF would back up and copy: amd64\libusb0.dll -> $RuntimeDllDest ; amd64\libusb0.sys -> $RuntimeSysDest"
    }
    Write-Log "WHATIF would run: `"$installer`" i `"-di=$target`" (working directory: $(Join-Path $PSScriptRoot 'amd64'))"
    Write-Log 'WHATIF would verify UpperFilters contains libusb0 + Services\libusb0 exists, then ask for an iPhone replug. No change made.'
    exit 0
}

$backupDir = $null
$dllBackup = $null
$sysBackup = $null
$deployedDll = $false
$deployedSys = $false
$filterAdded = $false

function Restore-RuntimeFile {
    param([string]$Destination, [string]$Backup)
    if ($Backup -and (Test-Path -LiteralPath $Backup)) {
        Copy-Item -LiteralPath $Backup -Destination $Destination -Force
        Write-Log "restored $Destination from $Backup"
    } elseif (($Destination -eq $RuntimeDllDest -and $deployedDll) -or ($Destination -eq $RuntimeSysDest -and $deployedSys)) {
        Remove-Item -LiteralPath $Destination -Force -ErrorAction SilentlyContinue
        Write-Log "removed newly deployed $Destination"
    }
}

try {
    # 1. Deploy payload runtime files when needed.
    if (-not ($runtimeReady -and -not $ForcePayload)) {
        $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
        $backupDir = Join-Path $env:ProgramData "PhoneAudioBridge\backup\$stamp"
        New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
        if (Test-Path -LiteralPath $RuntimeDllDest) {
            $dllBackup = Join-Path $backupDir 'libusb0.dll'
            Copy-Item -LiteralPath $RuntimeDllDest -Destination $dllBackup -Force
        }
        if (Test-Path -LiteralPath $RuntimeSysDest) {
            $sysBackup = Join-Path $backupDir 'libusb0.sys'
            Copy-Item -LiteralPath $RuntimeSysDest -Destination $sysBackup -Force
        }
        $driverDir = Split-Path -Parent $RuntimeSysDest
        if (-not (Test-Path -LiteralPath $driverDir)) { New-Item -ItemType Directory -Force -Path $driverDir | Out-Null }
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'amd64\libusb0.dll') -Destination $RuntimeDllDest -Force
        $deployedDll = $true
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'amd64\libusb0.sys') -Destination $RuntimeSysDest -Force
        $deployedSys = $true
        if ((Get-Sha256 $RuntimeDllDest) -ne $PayloadHashes['amd64\libusb0.dll']) { throw 'deployed libusb0.dll hash mismatch' }
        if ((Get-Sha256 $RuntimeSysDest) -ne $PayloadHashes['amd64\libusb0.sys']) { throw 'deployed libusb0.sys hash mismatch' }
        Write-Log "deployed libusb0.dll + libusb0.sys; backup=$backupDir"
    }

    # 2. Bind the upper filter to the exact parent instance.
    Write-Log "running: install-filter.exe i -di=$target"
    Push-Location (Join-Path $PSScriptRoot 'amd64')
    try {
        $output = & $installer 'i' "-di=$target" 2>&1
        $code = $LASTEXITCODE
    } finally {
        Pop-Location
    }
    foreach ($line in @($output)) { if ($null -ne $line -and "$line".Trim()) { Write-Log ("install-filter: " + "$line".Trim()) } }
    if ($code -ne 0) { throw "install-filter.exe i failed with exit code $code" }
    $filterAdded = $true

    # 3. Verify the binding and kernel service.
    $after = @(Get-UpperFilters $target)
    Write-Log ("UpperFilters after install: " + ($after -join ','))
    if ($after -notcontains 'libusb0') { throw "UpperFilters for $target does not contain libusb0 after install" }
    if (-not (Test-Path -LiteralPath $ServiceKey)) { throw 'Services\libusb0 kernel service is missing after install' }
    $service = Get-ItemProperty -LiteralPath $ServiceKey
    Write-Log ("service: type=$($service.Type) image=$($service.ImagePath) display='$($service.DisplayName)'")

    Write-Log 'SUCCESS: libusb0 upper filter is installed on the selected Apple USB parent.'
    Write-Log 'ACTION: unplug and replug the iPhone (keep it unlocked; tap Trust if asked), then start wired audio in the app.'
    exit 0
} catch {
    Write-Log ("ERROR: " + $_.Exception.Message + " - rolling back this operation")
    try {
        if ($filterAdded) {
            Push-Location (Join-Path $PSScriptRoot 'amd64')
            try { & $installer 'u' "-di=$target" 2>&1 | ForEach-Object { Write-Log ("rollback install-filter: " + "$_".Trim()) }; $rollbackCode = $LASTEXITCODE } finally { Pop-Location }
            Write-Log "rollback install-filter u exit=$rollbackCode"
        }
        if ($dllBackup) { Restore-RuntimeFile -Destination $RuntimeDllDest -Backup $dllBackup }
        if ($sysBackup) { Restore-RuntimeFile -Destination $RuntimeSysDest -Backup $sysBackup }
    } catch {
        Write-Log ("ROLLBACK WARNING: " + $_.Exception.Message)
        Write-Log 'Rollback was incomplete. Run Uninstall-WiredAudioFilter.ps1 -DeviceInstanceId <id>, then review the driver state before retrying.'
    }
    exit 1
}
