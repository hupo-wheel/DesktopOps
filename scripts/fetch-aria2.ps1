#Requires -Version 5.1
<#
.SYNOPSIS
    下载并校验 Aria2 Next（原生 ED2K/Kad 下载引擎）与公共 Kad nodes.dat。

.DESCRIPTION
    从固定版本的官方 GitHub Release 下载 Windows x64 可执行文件，按固定 SHA256 校验后放入 assets\aria2。
    同时下载公共 nodes.dat 用于 Kad 引导（下载失败不影响可执行文件就绪）。
    脚本幂等，支持 -Offline 完全离线运行（复用已校验的文件）。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\fetch-aria2.ps1
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$Offline,
    [string]$Destination
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $Destination) { $Destination = Join-Path $repoRoot 'assets\aria2' }
$Destination = [IO.Path]::GetFullPath($Destination)

$version = '3.1.5'
$assetName = "aria2-next-$version-windows-x86_64.exe"
$exePath = Join-Path $Destination 'aria2-next.exe'
$expectedSha256 = 'd75ad2c0df54f55bfbbac368b891328e4d5cedafce2b7f78ce58663474b5b9ca'
$urls = @(
    "https://ghfast.top/https://github.com/AnInsomniacy/aria2-next/releases/download/v$version/$assetName",
    "https://github.com/AnInsomniacy/aria2-next/releases/download/v$version/$assetName"
)
$nodesUrl = 'https://upd.emule-security.org/nodes.dat'
$nodesPath = Join-Path $Destination 'nodes.dat'

function Get-Sha256Lower {
    param([string]$Path)
    return (Get-FileHash -Path $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Invoke-DownloadWithFallback {
    param([string[]]$Urls, [string]$OutFile)
    $tempFile = $OutFile + '.download'
    foreach ($url in $Urls) {
        try {
            if (Test-Path -LiteralPath $tempFile) { Remove-Item -LiteralPath $tempFile -Force }
            Write-Host ("下载 {0}" -f $url)
            $client = New-Object System.Net.WebClient
            try {
                $client.DownloadFile($url, $tempFile)
            }
            finally {
                $client.Dispose()
            }

            if ((Get-Item -LiteralPath $tempFile).Length -gt 0) {
                Move-Item -LiteralPath $tempFile -Destination $OutFile -Force
                return $true
            }
        }
        catch {
            Write-Host ("下载失败：{0} - {1}" -f $url, $_.Exception.Message) -ForegroundColor Yellow
        }
        finally {
            if (Test-Path -LiteralPath $tempFile) { Remove-Item -LiteralPath $tempFile -Force -ErrorAction SilentlyContinue }
        }
    }

    return $false
}

if (-not (Test-Path -LiteralPath $Destination)) {
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
}

$exeReady = $false
if (Test-Path -LiteralPath $exePath) {
    $actual = Get-Sha256Lower -Path $exePath
    if ($actual -eq $expectedSha256) {
        Write-Host ("[已存在] {0}（SHA256 校验通过）" -f $exePath) -ForegroundColor Gray
        $exeReady = $true
    }
    elseif ($Offline) {
        throw "离线模式下现有文件 SHA256 不匹配：$exePath"
    }
}

if (-not $exeReady) {
    if ($Offline) {
        throw "离线模式缺少已校验的 aria2-next.exe：$exePath"
    }

    $tempExe = Join-Path $Destination 'aria2-next.exe.tmp'
    if (-not (Invoke-DownloadWithFallback -Urls $urls -OutFile $tempExe)) {
        throw "Aria2 Next 下载失败，请检查网络后重试。"
    }

    $actual = Get-Sha256Lower -Path $tempExe
    if ($actual -ne $expectedSha256) {
        Remove-Item -LiteralPath $tempExe -Force -ErrorAction SilentlyContinue
        throw "Aria2 Next SHA256 校验失败：期望 $expectedSha256，实际 $actual"
    }

    Move-Item -LiteralPath $tempExe -Destination $exePath -Force
    Write-Host ("[已安装] {0}" -f $exePath) -ForegroundColor Green
}

if (-not $Offline) {
    try {
        $nodesTemp = $nodesPath + '.tmp'
        if (Invoke-DownloadWithFallback -Urls @($nodesUrl) -OutFile $nodesTemp) {
            Move-Item -LiteralPath $nodesTemp -Destination $nodesPath -Force
            Write-Host ("[已更新] {0}（Kad 引导节点）" -f $nodesPath) -ForegroundColor Green
        }
        else {
            Write-Host "Kad nodes.dat 下载失败，将仅使用 ED2K 服务器模式。" -ForegroundColor Yellow
        }
    }
    catch {
        Write-Host ("Kad nodes.dat 下载失败：{0}" -f $_.Exception.Message) -ForegroundColor Yellow
    }
}
elseif (Test-Path -LiteralPath $nodesPath) {
    Write-Host ("[已存在] {0}" -f $nodesPath) -ForegroundColor Gray
}

Write-Host "Aria2 Next $version 已就绪。"
