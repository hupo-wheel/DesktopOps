#Requires -Version 5.1
<#
.SYNOPSIS
    DesktopOps 开发机引导（Phase 0）。

.DESCRIPTION
    检测/安装 .NET 10 SDK，启用开发人员模式，准备 NuGet 离线配置，可选安装 Git。
    脚本幂等，支持 -Offline 完全离线运行；git 不是本脚本或构建的依赖。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\bootstrap.ps1 -Offline
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$Offline,
    [string]$PackagesRoot,
    [string]$NuGetSource,
    [switch]$InstallGit,
    [string]$LogDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (-not $PackagesRoot) { $PackagesRoot = Join-Path $PSScriptRoot '..\packages' }
if (-not $LogDir) { $LogDir = Join-Path $PSScriptRoot '..\artifacts\logs' }
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$PackagesRoot = [IO.Path]::GetFullPath($PackagesRoot)
$LogDir = [IO.Path]::GetFullPath($LogDir)
$script:results = New-Object 'System.Collections.Generic.List[object]'
$script:transcriptStarted = $false
$script:invocationParameters = $PSBoundParameters
$exitCode = 0

function Add-Result {
    param([string]$Item, [string]$State, [string]$Detail = '')
    $script:results.Add([pscustomobject]@{ Item = $Item; State = $State; Detail = $Detail })
    $color = 'White'
    switch ($State) {
        '已存在' { $color = 'Gray' }
        '已安装' { $color = 'Green' }
        '已跳过' { $color = 'DarkGray' }
        '需人工' { $color = 'Yellow' }
        '失败' { $color = 'Red' }
    }
    if ($Detail) { $Detail = ' - ' + $Detail }
    Write-Host ("[{0}] {1}{2}" -f $State, $Item, $Detail) -ForegroundColor $color
}

function Test-IsAdmin {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Test-WinPe { return Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Control\MiniNT' }

function Invoke-ElevatedSelf {
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"{0}"' -f $PSCommandPath))
    if ($Offline) { $arguments += '-Offline' }
    if ($InstallGit) { $arguments += '-InstallGit' }
    if ($NuGetSource) { $arguments += @('-NuGetSource', ('"{0}"' -f $NuGetSource)) }
    if ($script:invocationParameters.ContainsKey('PackagesRoot')) { $arguments += @('-PackagesRoot', ('"{0}"' -f $PackagesRoot)) }
    if ($script:invocationParameters.ContainsKey('LogDir')) { $arguments += @('-LogDir', ('"{0}"' -f $LogDir)) }
    Write-Host '需要管理员权限，正在重新启动...' -ForegroundColor Yellow
    try {
        $process = Start-Process powershell.exe -Verb RunAs -ArgumentList ($arguments -join ' ') -Wait -PassThru
        return $process.ExitCode
    }
    catch {
        Write-Host ('权限提升失败：' + $_.Exception.Message) -ForegroundColor Red
        return 2
    }
}

function Get-DotnetPath {
    $command = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    $standard = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    if (Test-Path $standard) { return $standard }
    return $null
}

function Get-SdkVersion {
    param([string]$DotnetPath)
    if (-not $DotnetPath) { return $null }
    try {
        foreach ($line in (& $DotnetPath --list-sdks 2>$null)) {
            if ($line -match '^10\.') { return $line.Trim() }
        }
    }
    catch { }
    return $null
}

function Install-DotNetSdk {
    $sdk = Get-SdkVersion -DotnetPath (Get-DotnetPath)
    if ($sdk) { Add-Result '.NET 10 SDK' '已存在' $sdk; return }

    if ($Offline) {
        $payloadDir = Join-Path $PackagesRoot 'dotnet'
        $installer = $null
        if (Test-Path $payloadDir) {
            $installer = Get-ChildItem $payloadDir -File -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -like 'dotnet-sdk-10*' -and $_.Extension -in @('.exe', '.msi') } |
                Sort-Object Name -Descending | Select-Object -First 1
        }
        if (-not $installer) {
            Add-Result '.NET 10 SDK' '需人工' ('缺少 ' + (Join-Path $payloadDir 'dotnet-sdk-10.x-win-x64.exe'))
            return
        }
        if ($WhatIfPreference) { Add-Result '.NET 10 SDK' '已跳过' ('WhatIf：运行 ' + $installer.Name); return }
        Write-Host ('安装 ' + $installer.Name + ' ...')
        if ($installer.Extension -eq '.msi') {
            $process = Start-Process msiexec.exe -ArgumentList @('/i', ('"{0}"' -f $installer.FullName), '/qn', '/norestart') -Wait -PassThru
        }
        else {
            $process = Start-Process $installer.FullName -ArgumentList @('/install', '/quiet', '/norestart') -Wait -PassThru
        }
        if ($process.ExitCode -notin @(0, 3010)) { Add-Result '.NET 10 SDK' '失败' ('安装退出码 ' + $process.ExitCode); return }
        $env:Path = (Join-Path $env:ProgramFiles 'dotnet') + ';' + $env:Path
        $sdk = Get-SdkVersion -DotnetPath (Get-DotnetPath)
        if ($sdk) { Add-Result '.NET 10 SDK' '已安装' $sdk } else { Add-Result '.NET 10 SDK' '失败' '安装后未检测到 SDK 10' }
        return
    }

    if ($WhatIfPreference) { Add-Result '.NET 10 SDK' '已跳过' 'WhatIf：通过 winget/dotnet-install 安装 SDK 10'; return }
    $winget = Get-Command winget.exe -ErrorAction SilentlyContinue
    if ($winget) {
        Write-Host '通过 winget 安装 .NET 10 SDK ...'
        try {
            & $winget.Source install --id Microsoft.DotNet.SDK.10 --exact --silent `
                --accept-package-agreements --accept-source-agreements --disable-interactivity
        }
        catch { Write-Warning ('winget 失败：' + $_.Exception.Message) }
    }
    $env:Path = (Join-Path $env:ProgramFiles 'dotnet') + ';' + $env:Path
    $sdk = Get-SdkVersion -DotnetPath (Get-DotnetPath)
    if (-not $sdk) {
        Write-Host '回退官方 dotnet-install.ps1 ...'
        try {
            $installerScript = Join-Path $env:TEMP 'dotnet-install.ps1'
            Invoke-WebRequest -UseBasicParsing 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installerScript
            & $installerScript -Channel '10.0' -Quality 'GA' -InstallDir (Join-Path $env:ProgramFiles 'dotnet')
        }
        catch { Write-Warning ('dotnet-install 失败：' + $_.Exception.Message) }
        $env:Path = (Join-Path $env:ProgramFiles 'dotnet') + ';' + $env:Path
        $sdk = Get-SdkVersion -DotnetPath (Get-DotnetPath)
    }
    if ($sdk) { Add-Result '.NET 10 SDK' '已安装' $sdk } else { Add-Result '.NET 10 SDK' '失败' '未检测到 SDK 10，请检查网络或重开终端' }
}

function Enable-DeveloperMode {
    $key = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock'
    $current = $null
    if (Test-Path $key) {
        $properties = Get-ItemProperty $key -ErrorAction SilentlyContinue
        if ($properties -and $properties.PSObject.Properties.Name -contains 'AllowDevelopmentWithoutDevLicense') {
            $current = $properties.AllowDevelopmentWithoutDevLicense
        }
    }
    if ($current -eq 1) { Add-Result '开发人员模式' '已存在'; return }
    if ($WhatIfPreference) { Add-Result '开发人员模式' '已跳过' 'WhatIf：写入 AllowDevelopmentWithoutDevLicense=1'; return }
    try {
        if (-not (Test-Path $key)) { New-Item $key -Force | Out-Null }
        New-ItemProperty $key -Name AllowDevelopmentWithoutDevLicense -Value 1 -PropertyType DWord -Force | Out-Null
        Add-Result '开发人员模式' '已安装'
    }
    catch { Add-Result '开发人员模式' '需人工' ('写入失败：' + $_.Exception.Message) }
}

function Test-VisualStudio {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $vsPath = $null
    if (Test-Path $vswhere) {
        try { $vsPath = @(& $vswhere -latest -version '[18.0,19.0)' -property installationPath 2>$null)[0] } catch { }
    }
    if ($vsPath) { Add-Result 'Visual Studio 2026' '已存在' ([string]$vsPath).Trim() }
    else { Add-Result 'Visual Studio 2026' '需人工' '未检测到 VS 18.x；需要 MSIX/设计器时安装「Windows 应用程序开发」工作负载' }
}

function Ensure-NuGet {
    $feedDir = Join-Path $PackagesRoot 'NuGetOffline'
    $cacheDir = Join-Path $PackagesRoot 'NuGetCache'
    foreach ($directory in @($feedDir, $cacheDir)) {
        if (Test-Path $directory) { Add-Result 'NuGet 目录' '已存在' $directory }
        elseif ($WhatIfPreference) { Add-Result 'NuGet 目录' '已跳过' ('WhatIf：创建 ' + $directory) }
        else { New-Item -ItemType Directory $directory -Force | Out-Null; Add-Result 'NuGet 目录' '已安装' $directory }
    }

    $configPath = Join-Path $repoRoot 'nuget.config'
    if (-not (Test-Path $configPath)) { Add-Result 'nuget.config' '失败' '仓库根缺少 nuget.config'; return }
    Add-Result 'nuget.config' '已存在'

    if ($NuGetSource) {
        if ($WhatIfPreference) { Add-Result 'NuGet 内网源' '已跳过' ('WhatIf：' + $NuGetSource) }
        else {
            try {
                [xml]$document = Get-Content $configPath -Raw
                $sources = $document.configuration.packageSources
                if (-not $sources) {
                    $sources = $document.CreateElement('packageSources')
                    $document.configuration.AppendChild($sources) | Out-Null
                }
                $mirror = $null
                foreach ($node in @($sources.ChildNodes)) {
                    if ($node.Name -eq 'add' -and $node.GetAttribute('key') -eq 'internal-mirror') { $mirror = $node }
                }
                if (-not $mirror) {
                    $mirror = $document.CreateElement('add')
                    $mirror.SetAttribute('key', 'internal-mirror')
                    $sources.AppendChild($mirror) | Out-Null
                }
                $mirror.SetAttribute('value', $NuGetSource)
                $document.Save($configPath)
                Add-Result 'NuGet 内网源' '已安装' $NuGetSource
            }
            catch { Add-Result 'NuGet 内网源' '失败' $_.Exception.Message }
        }
    }

    if ($Offline) {
        $feedCount = @(Get-ChildItem $feedDir -Filter *.nupkg -File -ErrorAction SilentlyContinue).Count
        $cacheCount = @(Get-ChildItem $cacheDir -Recurse -Filter *.nupkg -File -ErrorAction SilentlyContinue).Count
        if ($feedCount -eq 0 -and $cacheCount -eq 0) {
            Add-Result 'NuGet 离线包' '需人工' 'NuGetOffline 与 NuGetCache 均为空，请按 README-ENVIRONMENT.md 准备'
        }
        else { Add-Result 'NuGet 离线包' '已存在' ("feed={0}, cache={1}" -f $feedCount, $cacheCount) }
    }
}

function Install-Git {
    if (-not $InstallGit) { Add-Result 'Git（可选）' '已跳过' '未指定 -InstallGit'; return }
    if (Get-Command git.exe -ErrorAction SilentlyContinue) { Add-Result 'Git（可选）' '已存在'; return }
    if ($WhatIfPreference) { Add-Result 'Git（可选）' '已跳过' 'WhatIf'; return }

    if ($Offline) {
        $payloadDir = Join-Path $PackagesRoot 'git'
        $installer = $null
        if (Test-Path $payloadDir) {
            $installer = Get-ChildItem $payloadDir -File -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -like 'Git-*.exe' } |
                Sort-Object Name -Descending | Select-Object -First 1
        }
        if (-not $installer) { Add-Result 'Git（可选）' '需人工' '缺少 packages\git\Git-*.exe'; return }
        $process = Start-Process $installer.FullName -ArgumentList @('/VERYSILENT', '/NORESTART') -Wait -PassThru
        if ($process.ExitCode -in @(0, 3010)) { Add-Result 'Git（可选）' '已安装' }
        else { Add-Result 'Git（可选）' '失败' ('退出码 ' + $process.ExitCode) }
        return
    }

    $winget = Get-Command winget.exe -ErrorAction SilentlyContinue
    if (-not $winget) { Add-Result 'Git（可选）' '需人工' 'winget 不可用'; return }
    try {
        & $winget.Source install --id Git.Git --exact --silent `
            --accept-package-agreements --accept-source-agreements --disable-interactivity
        Add-Result 'Git（可选）' '已安装'
    }
    catch { Add-Result 'Git（可选）' '失败' $_.Exception.Message }
}

if (Test-WinPe) {
    Write-Host '当前处于 WinPE，bootstrap 仅用于开发机，已中止。' -ForegroundColor Red
    exit 2
}

if (-not (Test-IsAdmin) -and -not $WhatIfPreference) {
    $elevatedExitCode = Invoke-ElevatedSelf
    exit $elevatedExitCode
}

try {
    New-Item -ItemType Directory $LogDir -Force | Out-Null
    $logPath = Join-Path $LogDir ('bootstrap-{0}.log' -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
    Start-Transcript -Path $logPath -Force | Out-Null
    $script:transcriptStarted = $true
}
catch {
    Write-Warning ('日志初始化失败：' + $_.Exception.Message)
    $logPath = '（未生成）'
}

try {
    Write-Host 'DesktopOps Bootstrap (Phase 0)' -ForegroundColor Cyan
    Write-Host ('模式：{0}；仓库：{1}' -f $(if ($Offline) { '离线' } else { '在线' }), $repoRoot) -ForegroundColor Cyan
    Add-Result 'Windows 版本' '已存在' ([Environment]::OSVersion.VersionString)
    if ([Environment]::OSVersion.Version.Build -lt 19045) { Add-Result '系统版本要求' '需人工' '建议 Windows 10 22H2（19045）或更高' }
    else { Add-Result '系统版本要求' '已存在' 'Windows 10 22H2+' }

    Install-DotNetSdk
    Enable-DeveloperMode
    Test-VisualStudio
    Ensure-NuGet
    Install-Git
    Add-Result 'Windows App SDK 运行时' '已跳过' '使用 WindowsAppSDKSelfContained，不依赖系统级运行时'

    $failedCount = @($script:results | Where-Object { $_.State -eq '失败' }).Count
    $manualCount = @($script:results | Where-Object { $_.State -eq '需人工' }).Count
    Write-Host ''
    $script:results | Format-Table -AutoSize | Out-String -Width 220 | Write-Host
    Write-Host ('汇总：失败 {0} 项，需人工 {1} 项；日志：{2}' -f $failedCount, $manualCount, $logPath) -ForegroundColor Cyan

    if ($failedCount -gt 0) { $exitCode = 3 }
    elseif ($manualCount -gt 0) { $exitCode = 2 }

    if ($exitCode -eq 0) { Write-Host '下一步：dotnet build DesktopOps.sln -c Debug' -ForegroundColor Green }
    else { Write-Host '请按 README-ENVIRONMENT.md 处理「需人工」项后重新运行。' -ForegroundColor Yellow }
}
finally {
    if ($script:transcriptStarted) {
        try { Stop-Transcript | Out-Null } catch { }
    }
}

exit $exitCode
