$ErrorActionPreference = 'SilentlyContinue'
$o = @()
$cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$o += ('os=' + $cv.ProductName + ' build=' + $cv.CurrentBuild + '.' + $cv.UBR + ' disp=' + $cv.DisplayVersion)
$o += ('probe-ready=' + (Test-Path 'C:\ProgramData\DesktopOps\probe\probe-ready.txt'))
$st = 'C:\ProgramData\DesktopOps\postlogon\state.json'
if (Test-Path $st) {
  try { $j = Get-Content $st -Raw | ConvertFrom-Json; $o += ('postlogon.status=' + $j.status + ' done=' + @($j.completedSteps).Count + '/' + @($j.steps).Count + ' error=' + $j.error + ' completedAt=' + $j.completedAtUtc) } catch { $o += 'postlogon.parse-error' }
} else { $o += 'postlogon.state=MISSING' }
$lg = 'C:\ProgramData\DesktopOps\postlogon\postlogon.log'
if (Test-Path $lg) { $o += ('postlogon.log.tail=' + ((Get-Content $lg -Tail 3) -join ' // ')) }
$fl = Get-ChildItem 'C:\ProgramData\DesktopOps' -Recurse -File -Filter 'first-logon.log' -ErrorAction SilentlyContinue | Select-Object -First 1
if ($fl) { $o += ('first-logon.log=' + $fl.FullName + ' lines=' + @(Get-Content $fl.FullName).Count + ' tail=' + ((Get-Content $fl.FullName -Tail 2) -join ' // ')) } else { $o += 'first-logon.log=MISSING' }
$o += ('post-deploy.json=' + (Test-Path 'C:\ProgramData\DesktopOps\post-deploy.json'))
$t = Get-ScheduledTask -TaskName 'DesktopOpsPostDeploy' -ErrorAction SilentlyContinue
$o += ('task.PostDeploy=' + [bool]$t + $(if ($t) { ' state=' + $t.State } else { '' }))
$t2 = Get-ScheduledTask -TaskName 'DesktopOpsPostLogon' -ErrorAction SilentlyContinue
$o += ('task.PostLogon=' + [bool]$t2)
$o += ('app.exe=' + (Test-Path 'C:\Program Files\DesktopOps\DesktopOps.App.exe'))
$node = 'C:\Program Files\nodejs\node.exe'
if (Test-Path $node) { $o += ('node=' + (& $node --version 2>$null) + ' bytes=' + (Get-Item $node).Length) } else { $o += 'node=absent' }
$evS = Get-WinEvent -FilterHashtable @{ LogName = 'System'; Level = 1, 2; StartTime = (Get-Date).AddMinutes(-45) } -ErrorAction SilentlyContinue
$o += ('system.criticalError45m=' + @($evS).Count)
$evA = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Level = 1, 2; StartTime = (Get-Date).AddMinutes(-45) } -ErrorAction SilentlyContinue
$o += ('application.criticalError45m=' + @($evA).Count)
($o -join ' || ')
