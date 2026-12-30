param([string]$UserName = 'Administrator')
$ErrorActionPreference = 'SilentlyContinue'
$p = New-ScheduledTaskPrincipal -UserId "$env:COMPUTERNAME\$UserName" -LogonType Interactive -RunLevel Highest
$s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 2) -MultipleInstances IgnoreNew
Unregister-ScheduledTask -TaskName 'DopsUiRun' -Confirm:$false -ErrorAction SilentlyContinue
Register-ScheduledTask -TaskName 'DopsUiRun' -Action (New-ScheduledTaskAction -Execute 'powershell.exe' -Argument '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "C:\dops\guest-uia.ps1"') -Principal $p -Settings $s -Force | Out-Null
Start-ScheduledTask -TaskName 'DopsUiRun'
Start-Sleep -Seconds 6
'taskResult=' + (Get-ScheduledTaskInfo -TaskName 'DopsUiRun').LastTaskResult
