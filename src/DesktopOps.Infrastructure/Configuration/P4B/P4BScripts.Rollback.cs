namespace DesktopOps.Infrastructure.Configuration.P4B;

/// <summary>P4-B 远程脚本构建器（回滚：消费 C:\ProgramData\DesktopOps\state\p4b\backup 备份）。</summary>
public static partial class P4BScripts
{
    /// <summary>构建回滚脚本。</summary>
    /// <param name="stepId">步骤标识。</param>
    /// <param name="kind">回滚类别：secedit/region/time/w32time/telemetry/shell/apps/power/wu。</param>
    /// <param name="regExports">需要恢复的注册表键（telemetry/wu 使用；含 hive/key 以便删除 P0 不存在的键）。</param>
    /// <param name="services">需要恢复启动类型的服务（telemetry/wu 使用）。</param>
    /// <param name="areas">secedit 回滚区域。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildRollback(
        string stepId,
        string kind,
        IReadOnlyList<(string Id, string Hive, string Key)> regExports,
        IReadOnlyList<string> services,
        IReadOnlyList<string> areas,
        bool dryRun)
    {
        var payload = new
        {
            dryRun,
            kind,
            regExports = regExports.Select(static e => new { id = e.Id, hive = e.Hive, key = e.Key }).ToArray(),
            services = services.ToArray(),
            areas = areas.ToArray(),
            machineLayoutPath = "C:\\ProgramData\\Microsoft\\Windows\\Start Menu\\Programs\\LayoutModification.xml",
            hkcuKey = "Software\\Policies\\Microsoft\\Windows\\Explorer",
            hkcuName = "StartLayoutFile"
        };

        return Wrap(stepId, payload, """
$statePath = Join-Path $backupRoot 'state.json'
$hasState = [IO.File]::Exists($statePath)
$state = $null
if ($hasState) {
    $state = [IO.File]::ReadAllText($statePath) | ConvertFrom-Json
}
function Get-BackupPath([string]$id) { return (Join-Path $backupRoot ('reg\' + $id + '.reg')) }
function Restore-RegExport([string]$id, [string]$hive, [string]$key) {
    $file = Get-BackupPath $id
    $fullKey = $hive + '\' + $key
    if ([IO.File]::Exists($file)) {
        Add-Change ('rollback:reg:' + $id) '(current)' ('restore ' + $fullKey) 'restore'
        if (-not $dryRun) {
            Invoke-Capture { reg.exe delete $fullKey /f } | Out-Null
            $import = Invoke-Capture { reg.exe import $file }
            if ($import.ExitCode -ne 0) { throw ('reg import 失败：' + $file + '，退出码 ' + $import.ExitCode) }
        }
    }
    else {
        $probe = Invoke-Capture { reg.exe query $fullKey }
        if ($probe.ExitCode -eq 0) {
            Add-Change ('rollback:reg:' + $id) '(present)' '(deleted)' 'delete'
            if (-not $dryRun) { Invoke-Capture { reg.exe delete $fullKey /f } | Out-Null }
        }
        else { Add-Skip ('rollback:reg:' + $id) 'already-absent' }
    }
}
function Normalize-StartType([string]$value) {
    switch ($value) {
        'auto' { return 'automatic' }
        'auto_start' { return 'automatic' }
        'demand' { return 'manual' }
        'demand_start' { return 'manual' }
        default { return $value }
    }
}
function Restore-ServiceStart([string]$name, [string]$startup) {
    if ([string]::IsNullOrEmpty($startup)) { return }
    $desired = Normalize-StartType $startup
    $current = Get-ServiceStartType $name
    if ($current -eq $desired) {
        Add-Skip ('rollback:service:' + $name) 'already-conformant'
        return
    }
    Add-Change ('rollback:service:' + $name) ([string]$current) $desired 'set'
    if (-not $dryRun) { Set-ServiceStart $name $desired }
}
if ($cfg.kind -eq 'secedit') {
    $beforeInf = Join-Path $backupRoot 'secedit-before.inf'
    if (-not [IO.File]::Exists($beforeInf)) {
        Add-Skip 'rollback:secedit' 'backup-file-missing'
        $verified = $false
    }
    else {
        Add-Change 'rollback:secedit' '(current policy)' ('configure from ' + $beforeInf) 'restore'
        if (-not $dryRun) {
            [IO.Directory]::CreateDirectory($stateRoot) | Out-Null
            $restoreInf = $beforeInf
            try {
                $raw = [IO.File]::ReadAllBytes($beforeInf)
                $isUnicode = ($raw.Length -ge 2 -and $raw[0] -eq 0xFF -and $raw[1] -eq 0xFE)
                $text = if ($isUnicode) { [Text.Encoding]::Unicode.GetString($raw) } else { [Text.Encoding]::UTF8.GetString($raw) }
                if ($text.Length -gt 0 -and $text[0] -eq [char]0xFEFF) { $text = $text.Substring(1) }
                $lines = $text -split "`r?`n"
                $normalized = New-Object System.Collections.Generic.List[string]
                $inRights = $false
                $hasRights = $false
                foreach ($line in $lines) {
                    $trim = $line.Trim()
                    if ($trim.StartsWith('[')) { $inRights = ($trim -ieq '[Privilege Rights]') }
                    if ($inRights -and -not $trim.StartsWith('[') -and $trim.Contains('=')) {
                        $eq = $line.IndexOf('=')
                        $name = $line.Substring(0, $eq).Trim()
                        $principals = New-Object System.Collections.Generic.List[string]
                        foreach ($part in $line.Substring($eq + 1).Split(',')) {
                            $token = $part.Trim()
                            if (-not $token) { continue }
                            if ($token.StartsWith('*')) { $sidText = $token }
                            else {
                                try {
                                    $sid = (New-Object System.Security.Principal.NTAccount($token)).Translate([System.Security.Principal.SecurityIdentifier])
                                    $sidText = '*' + $sid.Value
                                }
                                catch { continue }
                            }
                            if (-not $principals.Contains($sidText)) { $principals.Add($sidText) }
                        }
                        $normalized.Add($name + ' = ' + ($principals -join ','))
                        $hasRights = $true
                        continue
                    }
                    $normalized.Add($line)
                }
                if ($hasRights) {
                    $restoreInf = Join-Path $stateRoot 'rollback-secedit.inf'
                    [IO.File]::WriteAllText($restoreInf, ($normalized -join "`r`n"), [Text.Encoding]::Unicode)
                }
            }
            catch { $restoreInf = $beforeInf }
            $sdbPath = Join-Path $stateRoot 'rollback.sdb'
            & secedit.exe /configure /db $sdbPath /cfg $restoreInf /areas @($cfg.areas) /log (Join-Path $stateRoot 'rollback-secedit.log') /overwrite /quiet | Out-Null
            if ($LASTEXITCODE -ne 0) { throw ('secedit 回滚失败，退出码 ' + $LASTEXITCODE) }
        }
    }
}
elseif ($cfg.kind -eq 'region') {
    if (-not $hasState) { Add-Skip 'rollback:region' 'backup-state-missing'; $verified = $false }
    else {
        $currentLocale = (Get-WinSystemLocale).Name
        if ($currentLocale -ne $state.systemLocale) {
            Add-Change 'rollback:systemLocale' $currentLocale $state.systemLocale 'set'
            if (-not $dryRun) { Set-WinSystemLocale -SystemLocale $state.systemLocale; $reboot = $true }
        }
        else { Add-Skip 'rollback:systemLocale' 'already-conformant' }
        $currentOverride = $null
        try { $currentOverride = (Get-WinUILanguageOverride).Name } catch { }
        $desiredOverride = $null
        if ($null -ne $state.uiOverride) { $desiredOverride = [string]$state.uiOverride }
        if ($currentOverride -ne $desiredOverride) {
            Add-Change 'rollback:uiOverride' ([string]$currentOverride) ([string]$desiredOverride) 'set'
            if (-not $dryRun) {
                if ($null -eq $desiredOverride) { Set-WinUILanguageOverride }
                else { Set-WinUILanguageOverride -Language $desiredOverride }
            }
        }
        else { Add-Skip 'rollback:uiOverride' 'already-conformant' }
        $currentGeo = (Get-WinHomeLocation).GeoId
        if ($currentGeo -ne $state.homeLocation) {
            Add-Change 'rollback:homeLocation' ([string]$currentGeo) ([string]$state.homeLocation) 'set'
            if (-not $dryRun) { Set-WinHomeLocation -GeoId $state.homeLocation }
        }
        else { Add-Skip 'rollback:homeLocation' 'already-conformant' }
    }
}
elseif ($cfg.kind -eq 'time') {
    if (-not $hasState) { Add-Skip 'rollback:timezone' 'backup-state-missing'; $verified = $false }
    else {
        $current = ((@(tzutil.exe /g)) -join '').Trim()
        if ($current -ne $state.timezone) {
            Add-Change 'rollback:timezone' $current $state.timezone 'set'
            if (-not $dryRun) {
                & tzutil.exe /s $state.timezone | Out-Null
                if ($LASTEXITCODE -ne 0) { throw ('tzutil /s 失败，退出码 ' + $LASTEXITCODE) }
                $verified = (((@(tzutil.exe /g)) -join '').Trim() -eq $state.timezone)
            }
        }
        else { Add-Skip 'rollback:timezone' 'already-conformant' }
    }
}
elseif ($cfg.kind -eq 'w32time') {
    if (-not $hasState) { Add-Skip 'rollback:w32time' 'backup-state-missing'; $verified = $false }
    else {
        if ($null -ne $state.w32Start) { Restore-ServiceStart 'W32Time' $state.w32Start }
        $peers = @()
        if ($null -ne $state.w32Config) {
            foreach ($line in ($state.w32Config -split "`n")) {
                if ($line -match 'NtpServer:\s*([^,\s]+)') { $peers += $matches[1] }
            }
        }
        Add-Change 'rollback:w32timeConfig' '(current)' ('peers=' + ($peers -join ',')) 'configure'
        if (-not $dryRun) {
            if ($peers.Count -gt 0) {
                & w32tm.exe /config ('/manualpeerlist:' + ($peers -join ',')) /syncfromflags:manual /update | Out-Null
            }
            else {
                & w32tm.exe /config /syncfromflags:domhier /update | Out-Null
            }
            if ($LASTEXITCODE -ne 0) { throw ('w32tm /config 失败，退出码 ' + $LASTEXITCODE) }
        }
    }
}
elseif ($cfg.kind -eq 'telemetry' -or $cfg.kind -eq 'wu') {
    foreach ($entry in @($cfg.regExports)) { Restore-RegExport $entry.id $entry.hive $entry.key }
    if ($hasState) {
        if ($cfg.kind -eq 'telemetry') {
            foreach ($entry in @($state.privacyServices)) {
                if ($null -ne $entry.start) { Restore-ServiceStart $entry.name $entry.start }
            }
        }
        else {
            foreach ($entry in @($state.wuServices)) {
                if ($null -ne $entry.start) { Restore-ServiceStart $entry.name $entry.start }
            }
        }
    }
    else { Add-Skip ('rollback:' + $cfg.kind + ':services') 'backup-state-missing' }
}
elseif ($cfg.kind -eq 'shell') {
    $backupLayout = Join-Path $backupRoot 'LayoutModification.xml'
    if ([IO.File]::Exists($backupLayout)) {
        Add-Change 'rollback:machineLayout' '(current)' 'restore from backup' 'restore'
        if (-not $dryRun) { [IO.File]::Copy($backupLayout, $cfg.machineLayoutPath, $true) }
    }
    elseif ([IO.File]::Exists($cfg.machineLayoutPath)) {
        $existed = $false
        if ($hasState -and $null -ne $state.layoutFileExisted) { $existed = [bool]$state.layoutFileExisted }
        if (-not $existed) {
            Add-Change 'rollback:machineLayout' '(present)' '(removed)' 'delete'
            if (-not $dryRun) { [IO.File]::Delete($cfg.machineLayoutPath) }
        }
        else { Add-Skip 'rollback:machineLayout' 'backup-file-missing' }
    }
    else { Add-Skip 'rollback:machineLayout' 'already-absent' }
    $fullKey = 'HKCU\' + $cfg.hkcuKey
    $currentHkcu = Get-RegValue $fullKey $cfg.hkcuName
    $currentData = $null
    if ($null -ne $currentHkcu) { $currentData = $currentHkcu.Data }
    $desiredData = $null
    if ($hasState -and $null -ne $state.hkcuLayout) { $desiredData = $state.hkcuLayout.Data }
    if ($currentData -ne $desiredData) {
        if ($null -eq $desiredData) {
            Add-Change 'rollback:hkcuLayout' ([string]$currentData) '(deleted)' 'delete'
            if (-not $dryRun) { Invoke-Capture { reg.exe delete $fullKey /v $cfg.hkcuName /f } | Out-Null }
        }
        else {
            Add-Change 'rollback:hkcuLayout' ([string]$currentData) $desiredData 'restore'
            if (-not $dryRun) { Set-RegValue $fullKey $cfg.hkcuName 'REG_SZ' $desiredData }
        }
    }
    else { Add-Skip 'rollback:hkcuLayout' 'already-conformant' }
    $pinsKey = 'HKLM\Software\Policies\Microsoft\Windows\Explorer'
    foreach ($pinName in @('ConfigureStartPins', 'ConfigureStartPinsJSON')) {
        $currentPin = Get-RegValueNative $pinsKey $pinName
        $desiredPin = $null
        if ($hasState -and $pinName -eq 'ConfigureStartPins' -and $null -ne $state.startPinsEnabled) { $desiredPin = $state.startPinsEnabled }
        if ($hasState -and $pinName -eq 'ConfigureStartPinsJSON' -and $null -ne $state.startPinsJson) { $desiredPin = $state.startPinsJson }
        $currentPinText = $null
        if ($null -ne $currentPin) { $currentPinText = [string]$currentPin.Data }
        $desiredPinText = $null
        if ($null -ne $desiredPin) { $desiredPinText = [string]$desiredPin.Data }
        if ($currentPinText -ne $desiredPinText) {
            if ($null -eq $desiredPin) {
                Add-Change ('rollback:' + $pinName) ([string]$currentPinText) '(deleted)' 'delete'
                if (-not $dryRun) { Invoke-Capture { reg.exe delete $pinsKey /v $pinName /f } | Out-Null }
            }
            else {
                $pinType = 'REG_SZ'
                if ($pinName -eq 'ConfigureStartPins') { $pinType = 'REG_DWORD' }
                Add-Change ('rollback:' + $pinName) ([string]$currentPinText) $desiredPinText 'restore'
                if (-not $dryRun) { Set-RegValueNative $pinsKey $pinName $pinType $desiredPinText }
            }
        }
    }
}
elseif ($cfg.kind -eq 'apps') {
    $beforeXml = Join-Path $backupRoot 'defaultapps-before.xml'
    if (-not [IO.File]::Exists($beforeXml)) {
        Add-Skip 'rollback:defaultApps' 'backup-file-missing'
        $verified = $false
    }
    else {
        Add-Change 'rollback:defaultApps' '(current)' ('import ' + $beforeXml) 'restore'
        if (-not $dryRun) {
            & dism.exe /Online /Import-DefaultAppAssociations:$beforeXml | Out-Null
            if ($LASTEXITCODE -ne 0) { throw ('DISM 恢复默认关联失败，退出码 ' + $LASTEXITCODE) }
        }
    }
}
elseif ($cfg.kind -eq 'power') {
    if (-not $hasState) { Add-Skip 'rollback:power' 'backup-state-missing'; $verified = $false }
    else {
        $schemeGuid = $null
        if ($null -ne $state.powerScheme -and $state.powerScheme -match '([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})') {
            $schemeGuid = $matches[1]
        }
        if ($null -ne $schemeGuid) {
            $activeText = ((@(powercfg.exe /getactivescheme)) -join ' ').Trim()
            if ($activeText.IndexOf($schemeGuid, [StringComparison]::OrdinalIgnoreCase) -lt 0) {
                Add-Change 'rollback:powerScheme' $activeText $schemeGuid 'set'
                if (-not $dryRun) { & powercfg.exe /setactive $schemeGuid | Out-Null }
            }
            else { Add-Skip 'rollback:powerScheme' 'already-conformant' }
            foreach ($timeout in @($state.powerTimeouts)) {
                if ($null -eq $timeout.seconds) { continue }
                if ($null -eq $timeout.sub -or $null -eq $timeout.setting) { continue }
                Add-Change ('rollback:timeout:' + $timeout.id) '(current)' ([string]$timeout.seconds) 'restore'
                if (-not $dryRun) { Invoke-Capture { powercfg.exe /setacvalueindex $schemeGuid $timeout.sub $timeout.setting ([string]$timeout.seconds) } | Out-Null }
            }
            if (-not $dryRun) { & powercfg.exe /setactive $schemeGuid | Out-Null }
        }
        if ($null -ne $state.hibernate) {
            $desired = 'off'
            if ([string]$state.hibernate -eq '1') { $desired = 'on' }
            Add-Change 'rollback:hibernate' '(current)' $desired 'restore'
            if (-not $dryRun) {
                & powercfg.exe /hibernate $desired | Out-Null
                if ($LASTEXITCODE -ne 0) { throw ('powercfg /hibernate 失败，退出码 ' + $LASTEXITCODE) }
            }
        }
    }
}
""");
    }
}
