param(
    [string]$Configuration = 'Release',
    [string]$Version = '202612201740 beta',
    [string]$FileVersion = '',
    [string]$SevenZip = 'C:\Program Files\7-Zip\7z.exe',
    [string]$Iscc = ''
)
$ErrorActionPreference = 'Stop'
if (-not $FileVersion) {
    if ($Version -match '^(\d{4})(\d{2})(\d{2})(\d{2})(\d{2})') {
        $FileVersion = "$($Matches[1]).$($Matches[2]).$($Matches[3]).$($Matches[4])$($Matches[5])"
    } else {
        throw 'FileVersion is required when Version is not a yyyyMMddHHmm timestamp'
    }
}
if (-not $Iscc) {
    $candidates = @(
        'C:\Program Files\Inno Setup 7\ISCC.exe',
        'C:\Program Files (x86)\Inno Setup 7\ISCC.exe',
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    )
    $Iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $Iscc) { throw 'ISCC.exe not found; install Inno Setup first' }
}
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'artifacts\dist'
$portableDir = Join-Path $dist 'DesktopOps-Portable-win-x64'
$zipPath = Join-Path $dist 'DesktopOps-Portable-win-x64.zip'
$setupPath = Join-Path $dist 'DesktopOps-Setup-win-x64.exe'

New-Item -ItemType Directory -Force -Path $dist | Out-Null
foreach ($p in @($portableDir, $zipPath, $setupPath)) {
    if (Test-Path $p) { Remove-Item $p -Recurse -Force }
}

Write-Host '[1/3] dotnet publish (self-contained)'
& dotnet publish (Join-Path $root 'src\DesktopOps.App\DesktopOps.App.csproj') -c $Configuration -r win-x64 --self-contained true -p:WindowsAppSDKSelfContained=true -o $portableDir
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }

Write-Host '[2/3] zip portable'
Push-Location $dist
try { & $SevenZip a -tzip $zipPath 'DesktopOps-Portable-win-x64' | Out-Null } finally { Pop-Location }
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $zipPath)) { throw 'zip failed' }

Write-Host '[3/3] Inno Setup compile'
& $Iscc (Join-Path $root 'scripts\installer.iss') "/DAppVersion=$Version" "/DFileVersion=$FileVersion"
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $setupPath)) { throw 'iscc failed' }

Get-Item $zipPath, $setupPath | Select-Object FullName, Length
