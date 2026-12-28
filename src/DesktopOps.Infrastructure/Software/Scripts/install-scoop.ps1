# DesktopOps Scoop 引导脚本（随程序集嵌入，不硬编码任何镜像 URL）：
# 1) 由启动方传入「官方 install.ps1 + 镜像测速选优结果」；
# 2) dot-source 官方 install.ps1（只加载函数与变量，不触发安装）；
# 3) 覆盖四个下载源变量后显式调用 Install-Scoop（已安装时官方脚本以退出码 0 结束，天然幂等）。
param(
  [Parameter(Mandatory = $true)][string]$InstallScript,
  [string]$ScoopDir = '',
  [string]$PackageGitRepo = '',
  [string]$PackageZipUrl = '',
  [string]$MainBucketGitRepo = '',
  [string]$MainBucketZipUrl = ''
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $InstallScript)) {
  Write-Error "未找到 Scoop 官方安装脚本：$InstallScript"
  exit 2
}

# 阻止官方脚本在 dot-source 时自动执行（含 CI 环境变量场景）
$env:SCOOP_NOINSTALL = 'true'

$installerArgs = @{ RunAsAdmin = $true }
if (-not [string]::IsNullOrWhiteSpace($ScoopDir)) { $installerArgs['ScoopDir'] = $ScoopDir }
. $InstallScript @installerArgs

if (-not [string]::IsNullOrWhiteSpace($PackageGitRepo)) { $SCOOP_PACKAGE_GIT_REPO = $PackageGitRepo }
if (-not [string]::IsNullOrWhiteSpace($PackageZipUrl)) { $SCOOP_PACKAGE_REPO = $PackageZipUrl }
if (-not [string]::IsNullOrWhiteSpace($MainBucketGitRepo)) { $SCOOP_MAIN_BUCKET_GIT_REPO = $MainBucketGitRepo }
if (-not [string]::IsNullOrWhiteSpace($MainBucketZipUrl)) { $SCOOP_MAIN_BUCKET_REPO = $MainBucketZipUrl }

Install-Scoop
