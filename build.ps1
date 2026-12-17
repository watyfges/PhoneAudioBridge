[CmdletBinding()]
param(
    [ValidateSet('Slim', 'Portable', 'Both')]
    [string]$Mode = 'Both',

    [string]$DotnetPath,

    [switch]$NoZip,

    [switch]$NoLaunchCheck,

    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$version = '1.0.0'
$project = Join-Path $root 'src\PhoneAudioBridge\PhoneAudioBridge.csproj'
$distRoot = Join-Path $root 'dist'

function Resolve-DotnetSdk {
    param([string]$Explicit)

    $candidates = New-Object System.Collections.Generic.List[string]
    if ($Explicit) { $candidates.Add($Explicit) }
    if ($env:DOTNET_ROOT) { $candidates.Add((Join-Path $env:DOTNET_ROOT 'dotnet.exe')) }
    $command = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($command) { $candidates.Add($command.Source) }
    $candidates.Add((Join-Path $root '.tools\dotnet\dotnet.exe'))
    $candidates.Add((Join-Path $env:TEMP 'dotnet-sdk\dotnet.exe'))

    foreach ($candidate in ($candidates | Select-Object -Unique)) {
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) { continue }
        $sdks = & $candidate --list-sdks 2>$null
        if ($LASTEXITCODE -eq 0 -and ($sdks -match '(?m)^10\.')) {
            return $candidate
        }
    }

    throw '需要 .NET 10 SDK。请先安装 .NET 10 SDK，或通过 -DotnetPath 指向 dotnet.exe；也可把便携 SDK 放到 .tools\dotnet\。'
}

function Assert-File {
    param([string]$Path, [string]$Label)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "发布产物缺少 $Label：$Path"
    }
}

function Get-FolderSize {
    param([string]$Path)
    $sum = (Get-ChildItem -LiteralPath $Path -Recurse -File | Measure-Object Length -Sum).Sum
    if ($null -eq $sum) { $sum = 0 }
    return [int64]$sum
}

if (-not $SkipBuild) {
    $dotnet = Resolve-DotnetSdk -Explicit $DotnetPath
    Write-Host "使用 .NET SDK: $dotnet"
    Write-Host "项目: $project"

    $targets = switch ($Mode) {
        'Slim' { @('Slim') }
        'Portable' { @('Portable') }
        default { @('Slim', 'Portable') }
    }

    New-Item -ItemType Directory -Force -Path $distRoot | Out-Null

    foreach ($target in $targets) {
        $name = "PhoneAudioBridge-$version-$target"
        $out = Join-Path $distRoot $name
        $zip = Join-Path $distRoot "$name.zip"

        $resolvedOut = [IO.Path]::GetFullPath($out)
        if (-not $resolvedOut.StartsWith([IO.Path]::GetFullPath($distRoot), [StringComparison]::OrdinalIgnoreCase)) {
            throw "拒绝清理不在 dist 下的路径：$resolvedOut"
        }
        if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }
        if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }

        Write-Host "==> 发布 $target 到 $out"
        & $dotnet publish $project -c Release -p:PublishProfile=$target -p:Platform=x64 -o $out --nologo -v:minimal
        if ($LASTEXITCODE -ne 0) { throw "$target 发布失败（exit $LASTEXITCODE）" }

        # WinUI unpackaged publish must carry these; missing them causes a
        # fail-fast before any window appears.
        Assert-File (Join-Path $out 'PhoneAudioBridge.exe') 'PhoneAudioBridge.exe'
        Assert-File (Join-Path $out 'PhoneAudioBridge.pri') 'PhoneAudioBridge.pri'
        Assert-File (Join-Path $out 'App.xbf') 'App.xbf'
        Assert-File (Join-Path $out 'MainWindow.xbf') 'MainWindow.xbf'
        Assert-File (Join-Path $out 'WiredAudioEngine.dll') 'WiredAudioEngine.dll'
        Assert-File (Join-Path $out 'libusb-1.0.dll') 'libusb-1.0.dll'
        Assert-File (Join-Path $out 'iPhoneMirror.UsbConfigurationSwitch.exe') 'iPhoneMirror.UsbConfigurationSwitch.exe'
        Assert-File (Join-Path $out 'AirPlayCore.dll') 'AirPlayCore.dll'
        Assert-File (Join-Path $out 'airplay2dll.dll') 'airplay2dll.dll'
        Assert-File (Join-Path $out 'SDL2.dll') 'SDL2.dll'
        Assert-File (Join-Path $out 'driver\Install-WiredAudioFilter.ps1') 'driver\Install-WiredAudioFilter.ps1'
        Assert-File (Join-Path $out 'driver\amd64\install-filter.exe') 'driver\amd64\install-filter.exe'

        # Documentation, licences and screenshots travel with the binary.
        foreach ($file in @('README.md', '使用说明.md', 'LICENSE', 'NOTICE', 'THIRD_PARTY_NOTICES.md')) {
            $source = Join-Path $root $file
            if (Test-Path -LiteralPath $source -PathType Leaf) {
                Copy-Item -LiteralPath $source -Destination (Join-Path $out $file) -Force
            }
        }
        $licensesSource = Join-Path $root 'licenses'
        if (Test-Path -LiteralPath $licensesSource) {
            Copy-Item -LiteralPath $licensesSource -Destination (Join-Path $out 'licenses') -Recurse -Force
        }
        $docsSource = Join-Path $root 'docs'
        if (Test-Path -LiteralPath $docsSource) {
            Copy-Item -LiteralPath $docsSource -Destination (Join-Path $out 'docs') -Recurse -Force
        }

        # Debug symbols only add weight and local build paths.
        Get-ChildItem -LiteralPath $out -Filter '*.pdb' -File -Recurse -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue

        # A clean portable folder must not carry data/logs from a dev run.
        $dataFolder = Join-Path $out 'data'
        if (Test-Path -LiteralPath $dataFolder) { Remove-Item -LiteralPath $dataFolder -Recurse -Force }

        if (-not $NoLaunchCheck) {
            Write-Host "==> 启动校验 $name"
            $exe = Join-Path $out 'PhoneAudioBridge.exe'
            $process = Start-Process -FilePath $exe -WorkingDirectory $out -PassThru
            $windowFound = $false
            $deadline = (Get-Date).AddSeconds(18)
            do {
                Start-Sleep -Milliseconds 400
                $process.Refresh()
                if ($process.HasExited) { break }
                if ($process.MainWindowHandle -ne [IntPtr]::Zero -and $process.MainWindowTitle -like '*声桥*') {
                    $windowFound = $true
                    break
                }
            } while ((Get-Date) -lt $deadline)

            if ($process.HasExited -or -not $windowFound) {
                $exit = if ($process.HasExited) { $process.ExitCode } else { '<still running but no window>' }
                if (-not $process.HasExited) { try { $process.Kill() } catch {} }
                throw "$name 启动校验失败（exit=$exit）。"
            }

            $process.CloseMainWindow() | Out-Null
            if (-not $process.WaitForExit(6000)) {
                try { $process.Kill() } catch {}
            }
            Start-Sleep -Milliseconds 700

            # Launch check creates data\; keep the package pristine.
            $createdData = Join-Path $out 'data'
            if (Test-Path -LiteralPath $createdData) { Remove-Item -LiteralPath $createdData -Recurse -Force }
            Write-Host "    [PASS] $name 启动出窗并正常退出"
        }

        $sizeBytes = Get-FolderSize -Path $out
        Write-Host ("    folder: {0:N2} MB ({1} files)" -f ($sizeBytes / 1MB), (Get-ChildItem -LiteralPath $out -Recurse -File).Count)

        if (-not $NoZip) {
            Write-Host "==> 压缩 $name.zip"
            Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip -CompressionLevel Optimal -Force
            $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
            Set-Content -LiteralPath "$zip.sha256" -Value "$hash  $name.zip" -Encoding ASCII
            Write-Host ("    zip: {0:N2} MB  sha256={1}" -f ((Get-Item -LiteralPath $zip).Length / 1MB), $hash)
        }
    }

    Write-Host ''
    Write-Host '构建完成。发行包位于 dist\ 。'
}
