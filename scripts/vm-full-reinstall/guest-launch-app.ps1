param([string]$ZipPath = 'C:\dops\app.zip', [string]$AppDir = 'C:\dops\app', [string]$UserName = '')
$ErrorActionPreference = 'Stop'
Get-Process -Name 'DesktopOps.App' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1
if (-not (Test-Path $ZipPath)) { throw "missing app zip: $ZipPath" }
$tmp = 'C:\dops\app-expand'
if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
Expand-Archive -LiteralPath $ZipPath -DestinationPath $tmp -Force
$exe = Get-ChildItem $tmp -Recurse -Filter 'DesktopOps.App.exe' | Select-Object -First 1
if (-not $exe) { throw 'DesktopOps.App.exe not found in app zip' }
$dir = Split-Path $exe.FullName -Parent
if (Test-Path $AppDir) { Remove-Item $AppDir -Recurse -Force }
New-Item -ItemType Directory -Path $AppDir -Force | Out-Null
Copy-Item (Join-Path $dir '*') $AppDir -Recurse -Force
Remove-Item $tmp -Recurse -Force
if (-not $UserName) {
  $rx = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
  $UserName = $rx.Split('\')[-1]
}
$principalId = "$env:COMPUTERNAME\$UserName"
$p = New-ScheduledTaskPrincipal -UserId $principalId -LogonType Interactive -RunLevel Highest
$s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 90) -MultipleInstances IgnoreNew
Unregister-ScheduledTask -TaskName 'DopsAppUi' -Confirm:$false -ErrorAction SilentlyContinue
Register-ScheduledTask -TaskName 'DopsAppUi' -Action (New-ScheduledTaskAction -Execute (Join-Path $AppDir 'DesktopOps.App.exe')) -Principal $p -Settings $s -Force | Out-Null
Start-ScheduledTask -TaskName 'DopsAppUi'
Start-Sleep -Seconds 6
$proc = Get-Process -Name 'DesktopOps.App' -ErrorAction SilentlyContinue | Select-Object -First 1
@{ appExe = (Test-Path (Join-Path $AppDir 'DesktopOps.App.exe')); principal = $principalId; processId = $(if ($proc) { $proc.Id } else { 0 }); sessionId = $(if ($proc) { $proc.SessionId } else { -1 }) } | ConvertTo-Json -Compress
