using System.Text;

namespace DesktopOps.Infrastructure.Configuration.P4B;

/// <summary>P4-B 远程脚本构建器（基础能力）。所有脚本 PS 5.1 兼容、ASCII、数据经 Base64+JSON 传递。</summary>
public static partial class P4BScripts
{
    private const string Helpers = """
$stateRoot = 'C:\ProgramData\DesktopOps\state\p4b'
$backupRoot = Join-Path $stateRoot 'backup'
function Add-Change([string]$target, [string]$current, [string]$desired, [string]$action) {
    [void]$changes.Add([pscustomobject]@{ target = $target; current = $current; desired = $desired; action = $action })
}
function Add-Skip([string]$target, [string]$reason) {
    [void]$skippedItems.Add([pscustomobject]@{ target = $target; reason = $reason })
}
function Invoke-Capture {
    param([scriptblock]$Command)
    $ErrorActionPreference = 'Continue'
    $output = @(& $Command 2>$null)
    return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $output }
}
function Invoke-CaptureMerged {
    param([scriptblock]$Command)
    $ErrorActionPreference = 'Continue'
    $merged = @(& $Command 2>&1 | ForEach-Object { [string]$_ })
    return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $merged }
}
function Get-Sha256([string]$path) {
    if (-not [IO.File]::Exists($path)) { return $null }
    return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
}
function Normalize-RegValue([string]$type, [string]$data) {
    if ($null -eq $data) { return $null }
    $t = $data.Trim()
    if (($type -eq 'REG_DWORD' -or $type -eq 'REG_QWORD') -and $t.StartsWith('0x')) {
        return [Convert]::ToUInt64($t.Substring(2), 16).ToString([Globalization.CultureInfo]::InvariantCulture)
    }
    return $t
}
function Get-RegValueNative([string]$fullKey, [string]$name) {
    if ([string]::IsNullOrWhiteSpace($fullKey)) { return $null }
    $parts = $fullKey.Split('\', 2)
    if ($parts.Count -lt 2) { return $null }
    $hive = $null
    switch ($parts[0].Trim().ToUpperInvariant()) {
        'HKLM' { $hive = [Microsoft.Win32.Registry]::LocalMachine }
        'HKCU' { $hive = [Microsoft.Win32.Registry]::CurrentUser }
        default { return $null }
    }
    $key = $hive.OpenSubKey($parts[1])
    if ($null -eq $key) { return $null }
    try {
        $raw = $key.GetValue($name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if ($null -eq $raw) { return $null }
        return [pscustomobject]@{ Type = [string]$key.GetValueKind($name); Data = [string]$raw }
    }
    catch { return $null }
    finally { $key.Close() }
}
function Get-RegValue([string]$key, [string]$name) {
    $result = Invoke-Capture { reg.exe query $key /v $name }
    if ($result.ExitCode -ne 0) { return $null }
    foreach ($line in @($result.Output)) {
        if ($line -match ('^\s+' + [regex]::Escape($name) + '\s+(\S+)\s+(.*)$')) {
            return [pscustomobject]@{ Type = $matches[1]; Data = $matches[2].Trim() }
        }
    }
    return $null
}
function Set-RegValueNative([string]$fullKey, [string]$name, [string]$type, [string]$value) {
    if ([string]::IsNullOrWhiteSpace($fullKey)) { throw 'Set-RegValueNative: 空注册表键' }
    $parts = $fullKey.Split('\', 2)
    if ($parts.Count -lt 2) { throw ('Set-RegValueNative: 无效键 ' + $fullKey) }
    $hive = $null
    switch ($parts[0].Trim().ToUpperInvariant()) {
        'HKLM' { $hive = [Microsoft.Win32.Registry]::LocalMachine }
        'HKCU' { $hive = [Microsoft.Win32.Registry]::CurrentUser }
        default { throw ('Set-RegValueNative: 不支持的根键 ' + $parts[0]) }
    }
    $key = $hive.CreateSubKey($parts[1])
    if ($null -eq $key) { throw ('Set-RegValueNative: 无法打开/创建键 ' + $fullKey) }
    try {
        $upperType = $type.Trim().ToUpperInvariant()
        if ($upperType -eq 'REG_DWORD') {
            $text = $value.Trim()
            if ($text.StartsWith('0x')) { $number = [Convert]::ToInt32($text.Substring(2), 16) } else { $number = [int]$text }
            $key.SetValue($name, $number, [Microsoft.Win32.RegistryValueKind]::DWord)
        }
        elseif ($upperType -eq 'REG_QWORD') {
            $text = $value.Trim()
            if ($text.StartsWith('0x')) { $number = [Convert]::ToInt64($text.Substring(2), 16) } else { $number = [long]$text }
            $key.SetValue($name, $number, [Microsoft.Win32.RegistryValueKind]::QWord)
        }
        elseif ($upperType -eq 'REG_EXPAND_SZ') {
            $key.SetValue($name, $value, [Microsoft.Win32.RegistryValueKind]::ExpandString)
        }
        else {
            $key.SetValue($name, $value, [Microsoft.Win32.RegistryValueKind]::String)
        }
    }
    finally { $key.Close() }
}
function Set-RegValue([string]$key, [string]$name, [string]$type, [string]$value) {
    & reg.exe add $key /v $name /t $type /d $value /f | Out-Null
    if ($LASTEXITCODE -ne 0) { throw ('reg add 失败：' + $key + ' / ' + $name + '，退出码 ' + $LASTEXITCODE) }
}
function Remove-RegKey([string]$key) {
    Invoke-Capture { reg.exe delete $key /f } | Out-Null
}
function Get-ServiceStartType([string]$name) {
    $result = Invoke-Capture { sc.exe qc $name }
    if ($result.ExitCode -ne 0) { return $null }
    foreach ($line in @($result.Output)) {
        if ($line -match 'START_TYPE\s*:\s*\d+\s+(\S+)') {
            switch ($matches[1].ToLowerInvariant()) {
                'auto_start' { return 'automatic' }
                'demand_start' { return 'manual' }
                'disabled' { return 'disabled' }
                default { return $matches[1].ToLowerInvariant() }
            }
        }
    }
    return $null
}
function Set-ServiceStart([string]$name, [string]$startup) {
    $map = @{
        'automatic' = 'auto'; 'manual' = 'demand'; 'disabled' = 'disabled'
        'auto' = 'auto'; 'demand' = 'demand'
        'auto_start' = 'auto'; 'demand_start' = 'demand'
    }
    $scValue = $map[$startup]
    & sc.exe config $name start= $scValue | Out-Null
    if ($LASTEXITCODE -ne 0) { throw ('sc config 失败：' + $name + '，退出码 ' + $LASTEXITCODE) }
}
function Get-FeatureState([string]$name) {
    try {
        $feature = Get-WindowsOptionalFeature -Online -FeatureName $name -ErrorAction Stop
        if ($feature.State.ToString() -eq 'Enabled') { return 'enabled' }
        return 'disabled'
    }
    catch {
        return $null
    }
}
function Read-PowerIndex([string]$sub, [string]$setting, [int]$which) {
    $result = Invoke-Capture { powercfg.exe /q SCHEME_CURRENT $sub $setting }
    if ($result.ExitCode -ne 0) { return $null }
    foreach ($line in @($result.Output)) {
        if ($line -notmatch ':\s*0x([0-9a-fA-F]+)\s*$') { continue }
        $hex = $matches[1]
        if ($which -eq 1 -and $line -match '交流|AC') { return [Convert]::ToInt64($hex, 16) }
        if ($which -eq 2 -and $line -match '直流|DC') { return [Convert]::ToInt64($hex, 16) }
    }
    return $null
}
""";

    private static string StateRoot => "C:\\ProgramData\\DesktopOps\\state\\p4b";

    private static string Wrap(string stepId, object payload, string body)
        => string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $$"""
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$payload = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{P4BJson.Encode(payload)}}')) | ConvertFrom-Json
$cfg = $payload
$dryRun = [bool]$payload.dryRun
$changes = New-Object System.Collections.ArrayList
$skippedItems = New-Object System.Collections.ArrayList
$verified = $true
$reboot = $false
$details = $null
{{Helpers}}
try {
{{body}}
}
finally {
[pscustomobject]@{
    stepId = '{{stepId}}'
    dryRun = $dryRun
    changes = @($changes)
    skipped = @($skippedItems)
    verified = $verified
    wouldChange = ($changes.Count -gt 0)
    rebootRequired = $reboot
    details = $details
}
}
""");

    /// <summary>构建审计快照脚本（B00/B91 共用）。</summary>
    /// <param name="stepId">步骤标识。</param>
    /// <param name="regItems">注册表只读项。</param>
    /// <param name="services">服务名。</param>
    /// <param name="features">功能名。</param>
    /// <param name="oemRoots">卸载注册表根。</param>
    /// <param name="hkcuLayoutKey">HKCU 布局键。</param>
    /// <param name="hkcuLayoutName">HKCU 布局值名。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildSnapshot(
        string stepId,
        IEnumerable<(string Id, string Hive, string Key, string Name)> regItems,
        IEnumerable<string> services,
        IEnumerable<string> features,
        IEnumerable<string> oemRoots,
        string hkcuLayoutKey,
        string hkcuLayoutName)
    {
        var payload = new
        {
            dryRun = false,
            regItems = regItems.Select(static i => new { id = i.Id, hive = i.Hive, key = i.Key, name = i.Name }).ToArray(),
            services = services.ToArray(),
            features = features.ToArray(),
            oemRoots = oemRoots.ToArray(),
            shellHkcuKey = hkcuLayoutKey,
            shellHkcuName = hkcuLayoutName
        };

        return Wrap(stepId, payload, """
$os = Get-CimInstance Win32_OperatingSystem
$machineLayout = 'C:\ProgramData\Microsoft\Windows\Start Menu\Programs\LayoutModification.xml'
$layoutExists = [IO.File]::Exists($machineLayout)
$layoutSha = Get-Sha256 $machineLayout
$uiOverride = $null
try { $uiOverride = (Get-WinUILanguageOverride).Name } catch { }
$timezoneText = ((@(tzutil.exe /g)) -join '').Trim()
$schemeText = ((@(powercfg.exe /getactivescheme)) -join ' ').Trim()
$regSnapshots = @()
foreach ($item in @($cfg.regItems)) {
    $current = Get-RegValue ($item.hive + '\' + $item.key) $item.name
    $value = $null
    if ($null -ne $current) { $value = Normalize-RegValue $current.Type $current.Data }
    $regSnapshots += [pscustomobject]@{ id = $item.id; name = $item.name; value = $value }
}
$serviceSnapshots = @()
foreach ($name in @($cfg.services)) {
    $serviceSnapshots += [pscustomobject]@{ name = $name; start = (Get-ServiceStartType $name) }
}
$featureSnapshots = @()
foreach ($name in @($cfg.features)) {
    $featureSnapshots += [pscustomobject]@{ name = $name; state = (Get-FeatureState $name) }
}
$uninstallCount = 0
foreach ($root in @($cfg.oemRoots)) {
    $query = Invoke-Capture { reg.exe query $root }
    if ($query.ExitCode -eq 0) {
        $prefix = $root + '\'
        foreach ($line in @($query.Output)) {
            if ($line.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { $uninstallCount++ }
        }
    }
}
$driverCount = @((Invoke-Capture { pnputil.exe /enum-drivers }).Output | Select-String 'Published Name').Count
$hkcuLayout = Get-RegValue ('HKCU\' + $cfg.shellHkcuKey) $cfg.shellHkcuName
$details = [pscustomobject]@{
    snapshot = [pscustomobject]@{
        capturedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
        computerName = $env:COMPUTERNAME
        os = [pscustomobject]@{ caption = $os.Caption; version = $os.Version; build = $os.BuildNumber }
        locale = [pscustomobject]@{ systemLocale = (Get-WinSystemLocale).Name; uiOverride = $uiOverride; homeLocation = (Get-WinHomeLocation).GeoId; timezone = $timezoneText }
        power = [pscustomobject]@{ scheme = $schemeText }
        shell = [pscustomobject]@{ machineLayoutExists = $layoutExists; machineLayoutSha256 = $layoutSha; hkcuLayout = $hkcuLayout }
        services = @($serviceSnapshots)
        features = @($featureSnapshots)
        registryValues = @($regSnapshots)
        drivers = [pscustomobject]@{ count = $driverCount }
        software = [pscustomobject]@{ uninstallEntries = $uninstallCount }
    }
}
""");
    }

    /// <summary>构建备份脚本（B01）。</summary>
    /// <param name="regExports">需要导出的注册表键。</param>
    /// <param name="privacyServices">隐私服务名。</param>
    /// <param name="wuServices">WU 服务名。</param>
    /// <param name="features">功能名。</param>
    /// <param name="powerTimeouts">受限电源超时项。</param>
    /// <param name="hkcuLayoutKey">HKCU 布局键。</param>
    /// <param name="hkcuLayoutName">HKCU 布局值名。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildBackupState(
        IEnumerable<(string Id, string Hive, string Key)> regExports,
        IEnumerable<string> privacyServices,
        IEnumerable<string> wuServices,
        IEnumerable<string> features,
        IEnumerable<(string Id, string Sub, string Setting)> powerTimeouts,
        string hkcuLayoutKey,
        string hkcuLayoutName,
        bool dryRun)
    {
        var payload = new
        {
            dryRun,
            regExports = regExports.Select(static e => new { id = e.Id, hive = e.Hive, key = e.Key }).ToArray(),
            privacyServices = privacyServices.ToArray(),
            wuServices = wuServices.ToArray(),
            features = features.ToArray(),
            powerTimeouts = powerTimeouts.Select(static t => new { id = t.Id, sub = t.Sub, setting = t.Setting }).ToArray(),
            hkcuLayoutKey,
            hkcuLayoutName,
            layoutFile = "C:\\ProgramData\\Microsoft\\Windows\\Start Menu\\Programs\\LayoutModification.xml"
        };

        return Wrap("B01-backup-state", payload, """
$statePath = Join-Path $backupRoot 'state.json'
if ([IO.File]::Exists($statePath)) {
    Add-Skip 'backup' 'backup-exists（复用首次备份，保持回滚原点到最初状态）'
    $verified = $true
}
else {
    foreach ($export in @($cfg.regExports)) {
        Add-Change ('backup:reg:' + $export.id) '(current)' ('backup\reg\' + $export.id + '.reg') 'export'
    }
    Add-Change 'backup:secedit' '(current policy)' 'backup\secedit-before.inf' 'export'
    Add-Change 'backup:defaultapps' '(current associations)' 'backup\defaultapps-before.xml' 'export'
    Add-Change 'backup:layout' '(file)' 'backup\LayoutModification.xml' 'copy-if-exists'
    if (-not $dryRun) {
        [IO.Directory]::CreateDirectory((Join-Path $backupRoot 'reg')) | Out-Null
        $absent = @()
        foreach ($export in @($cfg.regExports)) {
            $target = $export.hive + '\' + $export.key
            $file = Join-Path $backupRoot ('reg\' + $export.id + '.reg')
            $exportResult = Invoke-Capture { reg.exe export $target $file /y }
            if ($exportResult.ExitCode -ne 0) { $absent += $export.id }
        }
        & secedit.exe /export /cfg (Join-Path $backupRoot 'secedit-before.inf') | Out-Null
        $seceditOk = ($LASTEXITCODE -eq 0)
        $defaultAppsBefore = Join-Path $backupRoot 'defaultapps-before.xml'
        & dism.exe /Online /English ('/Export-DefaultAppAssociations:' + $defaultAppsBefore) | Out-Null
        $dismOk = ($LASTEXITCODE -eq 0)
        $layoutFile = $cfg.layoutFile
        if ([IO.File]::Exists($layoutFile)) {
            [IO.File]::Copy($layoutFile, (Join-Path $backupRoot 'LayoutModification.xml'), $true)
        }
        $privacyServiceStates = @()
        foreach ($name in @($cfg.privacyServices)) {
            $privacyServiceStates += [pscustomobject]@{ name = $name; start = (Get-ServiceStartType $name) }
        }
        $wuServiceStates = @()
        foreach ($name in @($cfg.wuServices)) {
            $wuServiceStates += [pscustomobject]@{ name = $name; start = (Get-ServiceStartType $name) }
        }
        $featureStates = @()
        foreach ($name in @($cfg.features)) {
            $featureStates += [pscustomobject]@{ name = $name; state = (Get-FeatureState $name) }
        }
        $timeoutStates = @()
        foreach ($timeout in @($cfg.powerTimeouts)) {
            $timeoutStates += [pscustomobject]@{ id = $timeout.id; sub = $timeout.sub; setting = $timeout.setting; seconds = (Read-PowerIndex $timeout.sub $timeout.setting 1) }
        }
        $hibernate = Get-RegValue 'HKLM\SYSTEM\CurrentControlSet\Control\Power' 'HibernateEnabled'
        $hibernateValue = $null
        if ($null -ne $hibernate) { $hibernateValue = Normalize-RegValue 'REG_DWORD' $hibernate.Data }
        $uiOverride = $null
        try { $uiOverride = (Get-WinUILanguageOverride).Name } catch { }
        $state = [pscustomobject]@{
            capturedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
            timezone = ((@(tzutil.exe /g)) -join '').Trim()
            systemLocale = (Get-WinSystemLocale).Name
            uiOverride = $uiOverride
            homeLocation = (Get-WinHomeLocation).GeoId
            userLanguages = @((Get-WinUserLanguageList).LanguageTag)
            powerScheme = ((@(powercfg.exe /getactivescheme)) -join ' ').Trim()
            hibernate = $hibernateValue
            w32Start = (Get-ServiceStartType 'W32Time')
            w32Config = ((@(w32tm.exe /query /configuration 2>$null)) -join "`n")
            privacyServices = @($privacyServiceStates)
            wuServices = @($wuServiceStates)
            features = @($featureStates)
            powerTimeouts = @($timeoutStates)
            layoutFileExisted = [IO.File]::Exists($cfg.layoutFile)
            hkcuLayout = (Get-RegValue ('HKCU\' + $cfg.hkcuLayoutKey) $cfg.hkcuLayoutName)
            startPinsEnabled = (Get-RegValueNative 'HKLM\Software\Policies\Microsoft\Windows\Explorer' 'ConfigureStartPins')
            startPinsJson = (Get-RegValueNative 'HKLM\Software\Policies\Microsoft\Windows\Explorer' 'ConfigureStartPinsJSON')
            absentRegExports = @($absent)
        }
        [IO.File]::WriteAllText($statePath, ($state | ConvertTo-Json -Depth 10), [Text.Encoding]::UTF8)
        $verified = ($seceditOk -and $dismOk)
    }
}
""");
    }

    /// <summary>构建 secedit 应用脚本（B11）。</summary>
    /// <param name="infText">安全模板文本。</param>
    /// <param name="areas">secedit 区域。</param>
    /// <param name="checks">回读校验项（段、键、期望值）。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildSeceditApply(
        string infText,
        IReadOnlyList<string> areas,
        IReadOnlyList<(string Label, string Key, string Expected)> checks,
        bool dryRun)
    {
        var payload = new
        {
            dryRun,
            infBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(infText)),
            areas = areas.ToArray(),
            checks = checks.Select(static c => new { label = c.Label, key = c.Key, expected = c.Expected }).ToArray()
        };

        return Wrap("B11-secedit-apply", payload, """
$infPath = Join-Path $stateRoot 'secedit.inf'
$sdbPath = Join-Path $stateRoot 'secedit.sdb'
$currentPath = Join-Path $stateRoot 'secedit-current.inf'
$probePath = Join-Path $env:TEMP 'desktopops-secedit-probe.inf'
$export = Invoke-Capture { secedit.exe /export /cfg $probePath }
$probeText = $null
if ($export.ExitCode -eq 0 -and [IO.File]::Exists($probePath)) {
    $probeText = [IO.File]::ReadAllText($probePath)
    try { [IO.File]::Delete($probePath) } catch { }
}
$mismatch = $false
foreach ($check in @($cfg.checks)) {
    $conformant = $false
    if ($null -ne $probeText) {
        $pattern = '(?m)^\s*' + [regex]::Escape($check.key) + '\s*=\s*(\S+)\s*$'
        if ($probeText -match $pattern) { $conformant = ($matches[1] -eq $check.expected) }
    }
    if (-not $conformant) {
        Add-Change ('secedit:' + $check.label) '(current)' $check.expected 'set'
        $mismatch = $true
    }
}
if (-not $mismatch) {
    Add-Skip 'secedit' 'already-conformant'
    $verified = $true
}
elseif (-not $dryRun) {
    [IO.Directory]::CreateDirectory($stateRoot) | Out-Null
    $infText = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($cfg.infBase64))
    [IO.File]::WriteAllText($infPath, $infText, [Text.Encoding]::Unicode)
    & secedit.exe /configure /db $sdbPath /cfg $infPath /areas @($cfg.areas) /log (Join-Path $stateRoot 'secedit.log') /overwrite /quiet | Out-Null
    if ($LASTEXITCODE -ne 0) { throw ('secedit /configure 失败，退出码 ' + $LASTEXITCODE) }
    & secedit.exe /export /cfg $currentPath | Out-Null
    if ($LASTEXITCODE -ne 0) { throw ('secedit /export 失败，退出码 ' + $LASTEXITCODE) }
    $text = [IO.File]::ReadAllText($currentPath)
    $allOk = $true
    foreach ($check in @($cfg.checks)) {
        $pattern = '(?m)^\s*' + [regex]::Escape($check.key) + '\s*=\s*(\S+)\s*$'
        $ok = $false
        if ($text -match $pattern) { $ok = ($matches[1] -eq $check.expected) }
        if (-not $ok) { $allOk = $false }
    }
    $verified = $allOk
    $details = [pscustomobject]@{ infPath = $infPath; areas = @($cfg.areas); checks = @($cfg.checks) }
}
""");
    }

    /// <summary>构建区域与语言脚本（B20）。</summary>
    /// <param name="systemLocale">系统区域。</param>
    /// <param name="uiLanguageOverride">UI 语言覆盖。</param>
    /// <param name="homeLocation">归属地。</param>
    /// <param name="userLanguages">用户语言。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildRegionApply(
        string systemLocale,
        string uiLanguageOverride,
        int homeLocation,
        IReadOnlyList<string> userLanguages,
        bool dryRun)
    {
        var payload = new
        {
            dryRun,
            systemLocale,
            uiLanguageOverride,
            homeLocation,
            userLanguages = userLanguages.ToArray()
        };

        return Wrap("B20-region", payload, """
$currentLocale = (Get-WinSystemLocale).Name
if ($currentLocale -ne $cfg.systemLocale) {
    Add-Change 'locale:systemLocale' $currentLocale $cfg.systemLocale 'set'
    if (-not $dryRun) { Set-WinSystemLocale -SystemLocale $cfg.systemLocale }
    $reboot = $true
}
else { Add-Skip 'locale:systemLocale' 'already-conformant' }
$currentOverride = $null
try { $currentOverride = (Get-WinUILanguageOverride).Name } catch { }
if ($currentOverride -ne $cfg.uiLanguageOverride) {
    Add-Change 'locale:uiOverride' ([string]$currentOverride) $cfg.uiLanguageOverride 'set'
    if (-not $dryRun) { Set-WinUILanguageOverride -Language $cfg.uiLanguageOverride }
}
else { Add-Skip 'locale:uiOverride' 'already-conformant' }
$currentGeo = (Get-WinHomeLocation).GeoId
if ($currentGeo -ne $cfg.homeLocation) {
    Add-Change 'locale:homeLocation' ([string]$currentGeo) ([string]$cfg.homeLocation) 'set'
    if (-not $dryRun) { Set-WinHomeLocation -GeoId $cfg.homeLocation }
}
else { Add-Skip 'locale:homeLocation' 'already-conformant' }
$currentLanguages = @((Get-WinUserLanguageList).LanguageTag)
$desiredLanguages = @($cfg.userLanguages)
$languageMatch = ($currentLanguages.Count -eq $desiredLanguages.Count)
if ($languageMatch) {
    for ($i = 0; $i -lt $currentLanguages.Count; $i++) {
        if ($currentLanguages[$i] -ne $desiredLanguages[$i]) { $languageMatch = $false }
    }
}
if (-not $languageMatch) {
    Add-Change 'locale:userLanguages' ($currentLanguages -join ',') ($desiredLanguages -join ',') 'set'
    if (-not $dryRun) { Set-WinUserLanguageList -LanguageList $desiredLanguages -Force }
}
else { Add-Skip 'locale:userLanguages' ('already-conformant（作用域：' + $env:USERNAME + '）') }
if (-not $dryRun) {
    $verified = (((Get-WinSystemLocale).Name -eq $cfg.systemLocale) -and ((Get-WinHomeLocation).GeoId -eq $cfg.homeLocation))
    $details = [pscustomobject]@{ scope = 'machine+session-user'; sessionUser = $env:USERNAME }
}
""");
    }

    /// <summary>构建时区脚本（B21）。</summary>
    /// <param name="timezone">时区 ID。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildTimezoneApply(string timezone, bool dryRun)
    {
        var payload = new { dryRun, timezone };
        return Wrap("B21-timezone", payload, """
$current = ((@(tzutil.exe /g)) -join '').Trim()
if ($current -ne $cfg.timezone) {
    Add-Change 'timezone' $current $cfg.timezone 'set'
    if (-not $dryRun) {
        & tzutil.exe /s $cfg.timezone | Out-Null
        if ($LASTEXITCODE -ne 0) { throw ('tzutil /s 失败，退出码 ' + $LASTEXITCODE) }
        $after = ((@(tzutil.exe /g)) -join '').Trim()
        $verified = ($after -eq $cfg.timezone)
    }
}
else { Add-Skip 'timezone' 'already-conformant' }
""");
    }

    /// <summary>构建时间同步脚本（B30）。</summary>
    /// <param name="serviceStartup">服务启动类型。</param>
    /// <param name="ntpEnabled">是否启用 NTP。</param>
    /// <param name="peers">NTP 对端。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildW32TimeApply(
        string serviceStartup,
        bool ntpEnabled,
        IReadOnlyList<string> peers,
        bool dryRun)
    {
        var payload = new
        {
            dryRun,
            serviceStartup,
            ntpEnabled,
            peers = peers.ToArray()
        };

        return Wrap("B30-w32time", payload, """
$desiredStart = $cfg.serviceStartup
$currentStart = Get-ServiceStartType 'W32Time'
if ($currentStart -eq $desiredStart) { Add-Skip 'w32time:serviceStart' 'already-conformant' }
else {
    Add-Change 'w32time:serviceStart' ([string]$currentStart) $desiredStart 'set'
    if (-not $dryRun) { Set-ServiceStart 'W32Time' $desiredStart }
}
$configText = ((Invoke-Capture { w32tm.exe /query /configuration }).Output -join "`n")
$peers = @($cfg.peers)
$desiredType = 'NT5DS'
if ($peers.Count -gt 0) { $desiredType = 'NTP' }
$typeMatch = $configText.Contains('Type: ' + $desiredType)
$peersMatch = $true
foreach ($peer in $peers) {
    if (-not $configText.Contains($peer)) { $peersMatch = $false }
}
if (-not ($typeMatch -and $peersMatch)) {
    Add-Change 'w32time:ntp' ($configText -replace "`n", ' | ').Substring(0, [Math]::Min(160, ($configText -replace "`n", ' | ').Length)) ($desiredType + ' ' + ($peers -join ',')) 'configure'
    if (-not $dryRun) {
        Invoke-Capture { sc.exe start W32Time } | Out-Null
        Start-Sleep -Seconds 2
        if ($peers.Count -gt 0) {
            & w32tm.exe /config ('/manualpeerlist:' + ($peers -join ',')) /syncfromflags:manual /update | Out-Null
        }
        else {
            & w32tm.exe /config /syncfromflags:domhier /update | Out-Null
        }
        if ($LASTEXITCODE -ne 0) { throw ('w32tm /config 失败，退出码 ' + $LASTEXITCODE) }
        $resync = Invoke-Capture { w32tm.exe /resync }
        $resyncNote = 'ok'
        if ($resync.ExitCode -ne 0) { $resyncNote = 'resync-failed（独立主机或无可达时间源，配置已生效）' }
        $details = [pscustomobject]@{ resync = $resyncNote }
        $afterConfig = ((Invoke-Capture { w32tm.exe /query /configuration }).Output -join "`n")
        $verified = $afterConfig.Contains('Type: ' + $desiredType)
    }
}
else { Add-Skip 'w32time:ntp' 'already-conformant' }
""");
    }
}
