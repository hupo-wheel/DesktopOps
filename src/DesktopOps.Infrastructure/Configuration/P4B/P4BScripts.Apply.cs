namespace DesktopOps.Infrastructure.Configuration.P4B;

/// <summary>P4-B 远程脚本构建器（配置应用与软件/驱动/OEM/归档）。</summary>
public static partial class P4BScripts
{
    /// <summary>构建策略注册表脚本（B40 / B70 复用）。</summary>
    /// <param name="stepId">步骤标识。</param>
    /// <param name="items">策略项（hive、key、name、type、value）。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildPolicyRegistryApply(
        string stepId,
        IEnumerable<(string Id, string Hive, string Key, string Name, string Type, string Value)> items,
        bool dryRun)
    {
        var payload = new
        {
            dryRun,
            items = items.Select(static i => new
            {
                id = i.Id,
                hive = i.Hive,
                key = i.Key,
                name = i.Name,
                type = i.Type,
                value = i.Value
            }).ToArray()
        };

        return Wrap(stepId, payload, """
foreach ($item in @($cfg.items)) {
    $fullKey = $item.hive + '\' + $item.key
    $current = Get-RegValue $fullKey $item.name
    $currentValue = $null
    if ($null -ne $current) { $currentValue = Normalize-RegValue $current.Type $current.Data }
    $normalizedType = $item.type.ToUpperInvariant()
    $matches = ($null -ne $current) -and ($current.Type.ToUpperInvariant() -eq $normalizedType) -and ($currentValue -eq $item.value)
    if ($matches) {
        Add-Skip ('reg:' + $item.id) 'already-conformant'
        continue
    }
    Add-Change ('reg:' + $item.id) ([string]$currentValue) $item.value 'set'
    if (-not $dryRun) {
        Set-RegValue $fullKey $item.name $normalizedType $item.value
    }
}
if (-not $dryRun) {
    $allOk = $true
    foreach ($item in @($cfg.items)) {
        $check = Get-RegValue ($item.hive + '\' + $item.key) $item.name
        if ($null -eq $check) { $allOk = $false; continue }
        if ((Normalize-RegValue $check.Type $check.Data) -ne $item.value) { $allOk = $false }
    }
    $verified = $allOk
}
""");
    }

    /// <summary>构建策略服务脚本（B41 / B70 复用）。</summary>
    /// <param name="stepId">步骤标识。</param>
    /// <param name="items">服务配置项（名称、启动类型）。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildPolicyServiceApply(
        string stepId,
        IEnumerable<(string Name, string Startup)> items,
        bool dryRun)
    {
        var payload = new
        {
            dryRun,
            items = items.Select(static i => new { name = i.Name, startup = i.Startup }).ToArray()
        };

        return Wrap(stepId, payload, """
foreach ($item in @($cfg.items)) {
    $current = Get-ServiceStartType $item.name
    if ($null -eq $current) {
        Add-Skip ('service:' + $item.name) 'service-not-found'
        continue
    }
    $isAuto = ($current -eq 'auto' -and $item.startup -eq 'automatic')
    if ($isAuto -or ($current -eq $item.startup)) {
        Add-Skip ('service:' + $item.name) 'already-conformant'
        continue
    }
    Add-Change ('service:' + $item.name) $current $item.startup 'set'
    if (-not $dryRun) { Set-ServiceStart $item.name $item.startup }
}
if (-not $dryRun) {
    $allOk = $true
    foreach ($item in @($cfg.items)) {
        $check = Get-ServiceStartType $item.name
        if ($null -eq $check) { $allOk = $false; continue }
        if ($check -eq 'auto') { $check = 'automatic' }
        if ($check -ne $item.startup) { $allOk = $false }
    }
    $verified = $allOk
}
""");
    }

    /// <summary>构建开始菜单/任务栏布局脚本（B50）。</summary>
    /// <param name="win10XmlBase64">Win10 LayoutModification.xml 内容。</param>
    /// <param name="win11JsonBase64">Win11 StartPins JSON 内容。</param>
    /// <param name="hkcuKey">HKCU 布局键。</param>
    /// <param name="hkcuName">HKCU 布局值名。</param>
    /// <param name="applyToNewProfiles">是否应用默认用户配置。</param>
    /// <param name="users">受限用户列表（用于说明作用域）。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildShellApply(
        string win10XmlBase64,
        string win11JsonBase64,
        string hkcuKey,
        string hkcuName,
        bool applyToNewProfiles,
        IReadOnlyList<string> users,
        bool dryRun)
    {
        var payload = new
        {
            dryRun,
            win10XmlBase64,
            win11JsonBase64,
            hkcuKey,
            hkcuName,
            applyToNewProfiles,
            users = users.ToArray(),
            machineLayoutPath = "C:\\ProgramData\\Microsoft\\Windows\\Start Menu\\Programs\\LayoutModification.xml"
        };

        return Wrap("B50-shell-layout", payload, """
$build = [int](Get-CimInstance Win32_OperatingSystem).BuildNumber
$machineLayout = $cfg.machineLayoutPath
if ($build -ge 22000) {
    Add-Skip 'shell:machineLayout' 'win11-start-layout-uses-policy（不走 LayoutModification.xml）'
    $pinsPath = Join-Path $stateRoot 'start11-pins.json'
    $pinsJson = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($cfg.win11JsonBase64))
    $policyKey = 'HKLM\Software\Policies\Microsoft\Windows\Explorer'
    $existingEnabled = Get-RegValueNative $policyKey 'ConfigureStartPins'
    $existingJson = Get-RegValueNative $policyKey 'ConfigureStartPinsJSON'
    $existingText = ''
    if ($null -ne $existingJson) { $existingText = [string]$existingJson.Data }
    $enabledNow = ($null -ne $existingEnabled -and (([string]$existingEnabled.Data -eq '0x1') -or ([string]$existingEnabled.Data -eq '1')))
    $existingNorm = $existingText -replace '\s+', ''
    $wantNorm = $pinsJson -replace '\s+', ''
    $alreadyOk = ($enabledNow -and ($existingNorm -eq $wantNorm))
    if ($alreadyOk) {
        Add-Skip 'shell:startPins' 'already-conformant'
        $verified = $true
    }
    else {
        Add-Change 'shell:startPins' ([string]$existingText) 'ConfigureStartPins(policy json)' 'set'
        if (-not $dryRun) {
            [IO.Directory]::CreateDirectory($stateRoot) | Out-Null
            [IO.File]::WriteAllText($pinsPath, $pinsJson, [Text.Encoding]::UTF8)
            $policyOk = $false
            try {
                if ($build -ge 26100) {
                    # Win11 24H2+：ConfigureStartPins 组策略对应 Explorer 键 ConfigureStartPins=1 + ConfigureStartPinsJSON（见 StartMenu.admx）
                    Set-RegValueNative $policyKey 'ConfigureStartPins' 'REG_DWORD' '1'
                    Set-RegValueNative $policyKey 'ConfigureStartPinsJSON' 'REG_SZ' $pinsJson
                    $readEnabled = Get-RegValueNative $policyKey 'ConfigureStartPins'
                    $readJson = Get-RegValueNative $policyKey 'ConfigureStartPinsJSON'
                    $enabledOk = ($null -ne $readEnabled -and (([string]$readEnabled.Data -eq '0x1') -or ([string]$readEnabled.Data -eq '1')))
                    $readNorm = $null
                    if ($null -ne $readJson) { $readNorm = ([string]$readJson.Data) -replace '\s+', '' }
                    $policyOk = ($enabledOk -and $null -ne $readNorm -and $readNorm -eq $wantNorm)
                    if (-not $policyOk) { Add-Skip 'shell:startPins' 'policy-readback-mismatch' }
                }
                else {
                    Add-Skip 'shell:startPins' ('win11-policy-requires-24H2(build=' + $build + ')')
                }
            }
            catch {
                Add-Skip 'shell:startPins' ('policy-write-failed: ' + $_.Exception.Message)
                $policyOk = $false
            }
            $verified = $policyOk
        }
    }
}
else {
    $desiredXml = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($cfg.win10XmlBase64))
    $currentSha = Get-Sha256 $machineLayout
    $desiredSha = (Get-FileHash -InputStream ([IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes($desiredXml))) -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($currentSha -ne $desiredSha) {
        Add-Change 'shell:machineLayout' ([string]$currentSha) $desiredSha 'write'
        if (-not $dryRun) {
            $layoutDir = Split-Path -Parent $machineLayout
            [IO.Directory]::CreateDirectory($layoutDir) | Out-Null
            [IO.File]::WriteAllText($machineLayout, $desiredXml, [Text.UTF8Encoding]::new($false))
        }
    }
    else { Add-Skip 'shell:machineLayout' 'already-conformant' }
    $hkcuFull = 'HKCU\' + $cfg.hkcuKey
    $currentHkcu = Get-RegValue $hkcuFull $cfg.hkcuName
    $currentHkcuValue = $null
    if ($null -ne $currentHkcu) { $currentHkcuValue = $currentHkcu.Data }
    if ($currentHkcuValue -ne $machineLayout) {
        Add-Change 'shell:hkcuStartLayoutFile' ([string]$currentHkcuValue) $machineLayout 'set'
        if (-not $dryRun) { Set-RegValue $hkcuFull $cfg.hkcuName 'REG_SZ' $machineLayout }
    }
    else { Add-Skip 'shell:hkcuStartLayoutFile' 'already-conformant' }
    $details = [pscustomobject]@{ build = $build; scope = 'machine-layout + session-user HKCU'; sessionUser = $env:USERNAME; applyToNewProfiles = [bool]$cfg.applyToNewProfiles; users = @($cfg.users) }
    if (-not $dryRun) {
        $verified = ((Get-Sha256 $machineLayout) -eq $desiredSha)
    }
}
""");
    }

    /// <summary>构建默认应用关联脚本（B60）。</summary>
    /// <param name="xmlBase64">关联 XML 内容。</param>
    /// <param name="checkTokens">导入后必须出现的关键字。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildDefaultAppsApply(
        string xmlBase64,
        IReadOnlyList<string> checkTokens,
        bool dryRun)
    {
        var payload = new
        {
            dryRun,
            xmlBase64,
            checkTokens = checkTokens.ToArray()
        };

        return Wrap("B51-default-apps", payload, """
$xmlPath = Join-Path $stateRoot 'defaultapps.xml'
$probe = Invoke-CaptureMerged { dism.exe /Online /English /Get-DefaultAppAssociations }
$probeText = $null
if ($probe.ExitCode -eq 0) {
    $probeText = ($probe.Output -join "`n")
}
$tokensPresent = $false
if ($null -ne $probeText) {
    $tokensPresent = $true
    foreach ($token in @($cfg.checkTokens)) {
        if (-not $probeText.Contains($token)) { $tokensPresent = $false }
    }
}
if ($tokensPresent) {
    Add-Skip 'defaultApps' 'already-conformant（当前默认关联配置已包含全部期望项）'
    $verified = $true
}
else {
    foreach ($token in @($cfg.checkTokens)) {
        Add-Change ('defaultApps:' + $token) '(see config)' $token 'associate'
    }
    if (-not $dryRun) {
        [IO.Directory]::CreateDirectory($stateRoot) | Out-Null
        $associationXml = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($cfg.xmlBase64))
        [IO.File]::WriteAllText($xmlPath, $associationXml, [Text.Encoding]::UTF8)
        & dism.exe /Online /English ('/Import-DefaultAppAssociations:' + $xmlPath) | Out-Null
        if ($LASTEXITCODE -ne 0) { throw ('DISM 导入默认关联失败，退出码 ' + $LASTEXITCODE) }
        # Win11 上 Import 仅写入新用户默认关联配置（当前用户关联受保护不可改），必须用 Get-DefaultAppAssociations 回读
        $after = Invoke-CaptureMerged { dism.exe /Online /English /Get-DefaultAppAssociations }
        $afterText = ($after.Output -join "`n")
        $allOk = ($after.ExitCode -eq 0)
        foreach ($token in @($cfg.checkTokens)) {
            if (-not $afterText.Contains($token)) { $allOk = $false }
        }
        $verified = $allOk
    }
}
""");
    }

    /// <summary>构建电源与休眠脚本（B60）。</summary>
    /// <param name="schemeGuid">目标电源方案 GUID。</param>
    /// <param name="timeouts">受限电源超时项（秒；Which=1 交流/2 直流）。</param>
    /// <param name="hibernate">休眠策略 on/off；null 表示不改。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildPowerApply(
        string schemeGuid,
        IEnumerable<(string Id, string Sub, string Setting, int Seconds, int Which)> timeouts,
        string? hibernate,
        bool dryRun)
    {
        var payload = new
        {
            dryRun,
            schemeGuid,
            timeouts = timeouts.Select(static t => new
            {
                id = t.Id,
                sub = t.Sub,
                setting = t.Setting,
                seconds = t.Seconds,
                which = t.Which
            }).ToArray(),
            hibernate
        };

        return Wrap("B60-power", payload, """
$activeText = ((@(powercfg.exe /getactivescheme)) -join ' ').Trim()
if ($activeText.IndexOf($cfg.schemeGuid, [StringComparison]::OrdinalIgnoreCase) -lt 0) {
    Add-Change 'power:scheme' $activeText $cfg.schemeGuid 'set'
    if (-not $dryRun) {
        & powercfg.exe /setactive $cfg.schemeGuid | Out-Null
        if ($LASTEXITCODE -ne 0) { throw ('powercfg /setactive 失败，退出码 ' + $LASTEXITCODE) }
    }
}
else { Add-Skip 'power:scheme' 'already-conformant' }
foreach ($timeout in @($cfg.timeouts)) {
    $current = Read-PowerIndex $timeout.sub $timeout.setting ([int]$timeout.which)
    if ($null -ne $current -and [int64]$current -eq [int64]$timeout.seconds) {
        Add-Skip ('power:' + $timeout.id) 'already-conformant'
        continue
    }
    Add-Change ('power:' + $timeout.id) ([string]$current) ([string]$timeout.seconds) 'set'
    if (-not $dryRun) {
        $verb = '/setacvalueindex'
        if ([int]$timeout.which -eq 2) { $verb = '/setdcvalueindex' }
        & powercfg.exe $verb $cfg.schemeGuid $timeout.sub $timeout.setting ([string]$timeout.seconds) | Out-Null
        if ($LASTEXITCODE -ne 0) { throw ('powercfg 设置失败：' + $timeout.id + '，退出码 ' + $LASTEXITCODE) }
    }
}
if ($null -ne $cfg.hibernate) {
    $hibernateKey = 'HKLM\SYSTEM\CurrentControlSet\Control\Power'
    $currentHibernate = Get-RegValue $hibernateKey 'HibernateEnabled'
    $currentHibernateValue = $null
    if ($null -ne $currentHibernate) { $currentHibernateValue = Normalize-RegValue 'REG_DWORD' $currentHibernate.Data }
    $desired = '0'
    if ($cfg.hibernate -eq 'on') { $desired = '1' }
    if ($currentHibernateValue -eq $desired) {
        Add-Skip 'power:hibernate' 'already-conformant'
    }
    else {
        Add-Change 'power:hibernate' ([string]$currentHibernateValue) $desired 'set'
        if (-not $dryRun) {
            & powercfg.exe /hibernate $cfg.hibernate | Out-Null
            if ($LASTEXITCODE -ne 0) { throw ('powercfg /hibernate 失败，退出码 ' + $LASTEXITCODE) }
        }
    }
}
if (-not $dryRun) {
    & powercfg.exe /setactive $cfg.schemeGuid | Out-Null
    $allOk = $true
    foreach ($timeout in @($cfg.timeouts)) {
        $check = Read-PowerIndex $timeout.sub $timeout.setting ([int]$timeout.which)
        if ($null -eq $check -or [int64]$check -ne [int64]$timeout.seconds) { $allOk = $false }
    }
    if ($null -ne $cfg.hibernate) {
        $hibernateCheck = Get-RegValue 'HKLM\SYSTEM\CurrentControlSet\Control\Power' 'HibernateEnabled'
        $desired = '0'
        if ($cfg.hibernate -eq 'on') { $desired = '1' }
        if ($null -eq $hibernateCheck -or (Normalize-RegValue 'REG_DWORD' $hibernateCheck.Data) -ne $desired) { $allOk = $false }
    }
    $verified = $allOk
}
""");
    }

    /// <summary>构建可选功能脚本（B72）。</summary>
    /// <param name="items">功能与目标状态。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildFeaturesApply(
        IEnumerable<(string Name, string State)> items,
        bool dryRun)
    {
        var payload = new
        {
            dryRun,
            items = items.Select(static i => new { name = i.Name, state = i.State }).ToArray()
        };

        return Wrap("B72-optional-features", payload, """
foreach ($item in @($cfg.items)) {
    $current = Get-FeatureState $item.name
    if ($null -eq $current) {
        Add-Skip ('feature:' + $item.name) 'feature-not-found'
        continue
    }
    if ($current -eq $item.state) {
        Add-Skip ('feature:' + $item.name) 'already-conformant'
        continue
    }
    Add-Change ('feature:' + $item.name) $current $item.state $item.state
    if (-not $dryRun) {
        if ($item.state -eq 'enabled') {
            $result = Enable-WindowsOptionalFeature -Online -FeatureName $item.name -All -NoRestart -ErrorAction Stop
            if ($null -ne $result -and $result.RestartNeeded) { $reboot = $true }
        }
        else {
            $result = Disable-WindowsOptionalFeature -Online -FeatureName $item.name -NoRestart -ErrorAction Stop
            if ($null -ne $result -and $result.RestartNeeded) { $reboot = $true }
        }
    }
}
if (-not $dryRun) {
    $allOk = $true
    foreach ($item in @($cfg.items)) {
        $check = Get-FeatureState $item.name
        if ($check -ne $item.state) { $allOk = $false }
    }
    $verified = $allOk
}
""");
    }

    /// <summary>构建 Windows Update 扫描脚本（B89，只读）。</summary>
    /// <param name="maxTitles">最多返回标题数。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildWuScan(int maxTitles)
    {
        var payload = new { dryRun = false, maxTitles };

        return Wrap("B71-wu-scan-install", payload, """
$titles = @()
$count = 0
$scanError = $null
try {
    $session = New-Object -ComObject Microsoft.Update.Session
    $searcher = $session.CreateUpdateSearcher()
    $result = $searcher.Search('IsInstalled=0 and IsHidden=0')
    $count = $result.Updates.Count
    $limit = [int]$cfg.maxTitles
    for ($i = 0; $i -lt $count -and $i -lt $limit; $i++) {
        $titles += $result.Updates.Item($i).Title
    }
}
catch {
    $scanError = $_.Exception.Message
    $verified = $false
}
$details = [pscustomobject]@{ pendingCount = $count; titles = @($titles); scanError = $scanError; mode = 'scan-only（安装需逐项批准）' }
""");
    }

    /// <summary>构建单个软件包安装脚本。</summary>
    /// <param name="package">软件包描述（JSON 已由调用方序列化为匿名对象）。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildSoftwareInstall(object package, bool dryRun)
        => Wrap("B80-software", new { dryRun, package }, """
$package = $cfg.package
$staging = 'C:\ProgramData\DesktopOps\staging'
$logDir = Join-Path $stateRoot 'logs'
if (-not $dryRun) {
    [IO.Directory]::CreateDirectory($staging) | Out-Null
    [IO.Directory]::CreateDirectory($logDir) | Out-Null
}
$sourceFile = $null
if ($package.source.kind -eq 'local') {
    $sourceFile = $package.source.path
    if (-not [IO.File]::Exists($sourceFile)) {
        Add-Skip ('software:' + $package.id) ('source-missing（' + $sourceFile + '）')
        $verified = $false
        return
    }
}
else {
    $sourceFile = Join-Path $staging $package.source.fileName
    Add-Change ('software:' + $package.id) '(download)' $sourceFile 'download'
    if (-not $dryRun) {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $package.source.url -OutFile $sourceFile -UseBasicParsing
    }
}
$actualSha = Get-Sha256 $sourceFile
if ($null -eq $actualSha -or $actualSha -ne $package.sha256) {
    throw ('SHA256 校验失败：期望 ' + $package.sha256 + '，实际 ' + ([string]$actualSha))
}
if ($package.installer.kind -eq 'msi' -and $null -ne $package.verify.productCode) {
    $probe = Invoke-Capture { reg.exe query ('HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\' + $package.verify.productCode) }
    if ($probe.ExitCode -eq 0) {
        Add-Skip ('software:' + $package.id) 'already-installed'
        $verified = $true
        return
    }
}
Add-Change ('software:' + $package.id) 'not-installed' ('install（' + $package.installer.kind + ' ' + $package.installer.arguments + '）') 'install'
if (-not $dryRun) {
    $logFile = Join-Path $logDir ($package.id + '.log')
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    if ($package.installer.kind -eq 'msi') {
        $startInfo.FileName = 'msiexec.exe'
        $msiArgs = '/i "' + $sourceFile + '" ' + $package.installer.arguments + ' /l*v "' + $logFile + '"'
        $startInfo.Arguments = $msiArgs
    }
    else {
        $startInfo.FileName = $sourceFile
        $startInfo.Arguments = $package.installer.arguments
    }
    $process = [System.Diagnostics.Process]::Start($startInfo)
    $stdout = $process.StandardOutput.ReadToEnd()
    $stderr = $process.StandardError.ReadToEnd()
    $finished = $process.WaitForExit([int]$package.installer.timeoutSeconds * 1000)
    if (-not $finished) {
        $process.Kill()
        throw ('安装超时（' + $package.installer.timeoutSeconds + ' 秒）：' + $package.id)
    }
    $exitCode = $process.ExitCode
    $successCodes = @($package.installer.successExitCodes)
    if ($successCodes -notcontains $exitCode) {
        $snippet = $stdout
        if ($snippet.Length -gt 400) { $snippet = $snippet.Substring(0, 400) }
        throw ('安装失败：exit=' + $exitCode + ' stdout=' + $snippet + ' stderr=' + $stderr + ' log=' + $logFile)
    }
    if ($exitCode -eq 3010) { $reboot = $true }
    $verifyOk = $false
    if ($package.verify.kind -eq 'msiProductCode') {
        $check = Invoke-Capture { reg.exe query ('HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\' + $package.verify.productCode) }
        $verifyOk = ($check.ExitCode -eq 0)
    }
    elseif ($package.verify.kind -eq 'fileExists') {
        $verifyOk = [IO.File]::Exists($package.verify.path)
    }
    else {
        $verifyOk = [IO.File]::Exists($package.verify.path)
    }
    $verified = $verifyOk
    $details = [pscustomobject]@{ exitCode = $exitCode; log = $logFile; verifyKind = $package.verify.kind; stage = $sourceFile }
}
""");

    /// <summary>构建软件清单校验脚本（B81，只读）。</summary>
    /// <param name="packages">软件包的校验字段。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildSoftwareVerify(
        IEnumerable<(string Id, string Kind, string? ProductCode, string? Path)> packages)
    {
        var payload = new
        {
            dryRun = false,
            packages = packages.Select(static p => new
            {
                id = p.Id,
                kind = p.Kind,
                productCode = p.ProductCode,
                path = p.Path
            }).ToArray()
        };

        return Wrap("B81-software-verify", payload, """
$allOk = $true
$states = @()
foreach ($package in @($cfg.packages)) {
    $ok = $false
    if ($package.kind -eq 'msiProductCode' -and $null -ne $package.productCode) {
        $check = Invoke-Capture { reg.exe query ('HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\' + $package.productCode) }
        $ok = ($check.ExitCode -eq 0)
    }
    elseif ($null -ne $package.path) {
        $ok = [IO.File]::Exists($package.path)
    }
    if (-not $ok) { $allOk = $false }
    $states += [pscustomobject]@{ id = $package.id; installed = $ok }
}
$verified = $allOk
$details = [pscustomobject]@{ packages = @($states); note = '未安装的包视为期望状态（enabled=false 的包默认不安装）' }
""");
    }

    /// <summary>构建在线驱动脚本（B85）。</summary>
    /// <param name="infPath">INF 绝对路径。</param>
    /// <param name="hardwareIds">匹配硬件 ID（可为空）。</param>
    /// <param name="deviceClass">设备类（可为空）。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildDriverOnline(
        string infPath,
        IReadOnlyList<string> hardwareIds,
        string? deviceClass,
        bool dryRun)
    {
        var payload = new
        {
            dryRun,
            infPath,
            hardwareIds = hardwareIds.ToArray(),
            deviceClass
        };

        return Wrap("B85-driver-online", payload, """
$infName = Split-Path -Leaf $cfg.infPath
if (-not [IO.File]::Exists($cfg.infPath)) {
    Add-Skip ('driver:' + $infName) ('inf-missing（' + $cfg.infPath + ' 为占位样例，未放置真实驱动）')
    $verified = $true
    $details = [pscustomobject]@{ stage = 'not-staged'; connectedDevices = @() }
    return
}
$matchReport = @()
$matched = ($cfg.hardwareIds.Count -eq 0)
if ($null -ne $cfg.deviceClass) {
    $devices = @(Get-PnpDevice -Class $cfg.deviceClass -PresentOnly -ErrorAction SilentlyContinue)
    foreach ($device in $devices) {
        $matchReport += [pscustomobject]@{ instanceId = $device.InstanceId; friendlyName = $device.FriendlyName; status = $device.Status.ToString() }
        foreach ($hwid in @($cfg.hardwareIds)) {
            if ($device.HardwareID -contains $hwid) { $matched = $true }
        }
    }
}
else {
    foreach ($hwid in @($cfg.hardwareIds)) {
        $found = @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.HardwareID -contains $hwid })
        foreach ($device in $found) {
            $matchReport += [pscustomobject]@{ instanceId = $device.InstanceId; friendlyName = $device.FriendlyName; status = $device.Status.ToString() }
        }
        if ($found.Count -gt 0) { $matched = $true }
    }
}
if (-not $matched) {
    Add-Skip ('driver:' + $infName) 'no-connected-device-matching'
    $details = [pscustomobject]@{ stage = 'no-match'; connectedDevices = @($matchReport) }
    return
}
$existing = @((Invoke-Capture { pnputil.exe /enum-drivers }).Output | Select-String ([regex]::Escape($infName)))
if ($existing.Count -gt 0) {
    Add-Skip ('driver:' + $infName) 'already-published'
    $verified = $true
    $details = [pscustomobject]@{ stage = 'present'; connectedDevices = @($matchReport) }
    return
}
Add-Change ('driver:' + $infName) 'not-present' 'pnputil /add-driver /install' 'install'
if (-not $dryRun) {
    $addResult = Invoke-CaptureMerged { pnputil.exe /add-driver $cfg.infPath /install }
    if ($addResult.ExitCode -ne 0 -and $addResult.ExitCode -ne 259) {
        throw ('pnputil /add-driver 失败，退出码 ' + $addResult.ExitCode + '：' + (($addResult.Output -join "`n").Trim()))
    }
    $after = @((Invoke-Capture { pnputil.exe /enum-drivers }).Output | Select-String ([regex]::Escape($infName)))
    $verified = ($after.Count -gt 0)
    if (-not $verified) { $reboot = $true }
}
$details = [pscustomobject]@{ stage = 'applied'; connectedDevices = @($matchReport); note = '签名由 Windows 安装时强制校验；失败即拒绝加载' }
""");
    }

    /// <summary>构建离线驱动注入脚本（B86，DISM 挂载暂存镜像副本）。</summary>
    /// <param name="imagePath">离线镜像副本路径（staging 下的副本，绝不指向安装介质原件）。</param>
    /// <param name="driverRelativePath">镜像内或本地驱动目录（递归注入）。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildDriverOffline(
        string imagePath,
        string driverRelativePath,
        bool dryRun)
    {
        var payload = new
        {
            dryRun,
            imagePath,
            driverRelativePath,
            mountDir = "C:\\ProgramData\\DesktopOps\\state\\p4b\\offline-mount"
        };

        return Wrap("B86-driver-offline", payload, """
if (-not [IO.File]::Exists($cfg.imagePath)) {
    Add-Skip 'driver-offline' ('image-missing（' + $cfg.imagePath + ' 为占位样例，未放置真实镜像副本）')
    $verified = $true
    $details = [pscustomobject]@{ stage = 'not-staged' }
    return
}
if (-not [IO.Directory]::Exists($cfg.driverRelativePath)) {
    Add-Skip 'driver-offline' ('driver-folder-missing（' + $cfg.driverRelativePath + '）')
    $verified = $false
    return
}
$infCount = @(Get-ChildItem -Path $cfg.driverRelativePath -Filter '*.inf' -Recurse -File).Count
if ($infCount -eq 0) {
    Add-Skip 'driver-offline' 'inf-not-found-in-folder'
    $verified = $false
    return
}
Add-Change 'driver-offline' 'mounted-image' ('add ' + $infCount + ' inf（mount → /Add-Driver /Recurse → unmount /Commit）') 'inject'
if (-not $dryRun) {
    [IO.Directory]::CreateDirectory($cfg.mountDir) | Out-Null
    & dism.exe /English /Mount-Image ('/ImageFile:' + $cfg.imagePath) /Index:1 ('/MountDir:' + $cfg.mountDir) | Out-Null
    if ($LASTEXITCODE -ne 0) { throw ('DISM 挂载失败，退出码 ' + $LASTEXITCODE) }
    $injected = $false
    try {
        & dism.exe /English ('/Image:' + $cfg.mountDir) ('/Add-Driver:' + $cfg.driverRelativePath) /Recurse | Out-Null
        if ($LASTEXITCODE -ne 0) { throw ('DISM /Add-Driver 失败，退出码 ' + $LASTEXITCODE) }
        $injected = $true
    }
    finally {
        $commitArg = '/Discard'
        if ($injected) { $commitArg = '/Commit' }
        & dism.exe /English /Unmount-Image ('/MountDir:' + $cfg.mountDir) $commitArg | Out-Null
        if ($LASTEXITCODE -ne 0 -and $injected) { throw ('DISM 卸载失败，退出码 ' + $LASTEXITCODE) }
    }
    $verified = $injected
}
$details = [pscustomobject]@{ stage = 'applied'; infCount = $infCount; note = '离线镜像必须为 staging 副本；签名由 DISM 校验' }
""");
    }

    /// <summary>构建 OEM 软件清点脚本（B88，只读）。</summary>
    /// <param name="uninstallRoots">卸载注册表根。</param>
    /// <param name="vendorPatterns">厂商识别模式。</param>
    /// <param name="protectedNames">保护名单。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildOemInventory(
        IReadOnlyList<string> uninstallRoots,
        IReadOnlyList<string> vendorPatterns,
        IReadOnlyList<string> protectedNames)
    {
        var payload = new
        {
            dryRun = false,
            uninstallRoots = uninstallRoots.ToArray(),
            vendorPatterns = vendorPatterns.ToArray(),
            protectedNames = protectedNames.ToArray(),
            dumpPath = "C:\\ProgramData\\DesktopOps\\state\\p4b\\oem-inventory.json"
        };

        return Wrap("B88-oem-inventory", payload, """
$entries = @()
foreach ($root in @($cfg.uninstallRoots)) {
    $rootQuery = Invoke-Capture { reg.exe query $root }
    if ($rootQuery.ExitCode -ne 0) { continue }
    $subKeys = @($rootQuery.Output)
    $prefix = $root + '\'
    foreach ($subKey in $subKeys) {
        $trimmed = $subKey.Trim()
        if (-not $trimmed.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { continue }
        $query = @((Invoke-Capture { reg.exe query $trimmed }).Output)
        $name = $null
        $displayVersion = $null
        $publisher = $null
        $uninstall = $null
        $systemComponent = $null
        foreach ($line in $query) {
            if ($line -match '^\s+DisplayName\s+REG_SZ\s+(.*)$') { $name = $matches[1].Trim() }
            elseif ($line -match '^\s+DisplayVersion\s+REG_SZ\s+(.*)$') { $displayVersion = $matches[1].Trim() }
            elseif ($line -match '^\s+Publisher\s+REG_SZ\s+(.*)$') { $publisher = $matches[1].Trim() }
            elseif ($line -match '^\s+UninstallString\s+REG_SZ\s+(.*)$') { $uninstall = $matches[1].Trim() }
            elseif ($line -match '^\s+SystemComponent\s+REG_DWORD\s+(.*)$') { $systemComponent = Normalize-RegValue 'REG_DWORD' $matches[1].Trim() }
        }
        if ($null -eq $name) { continue }
        $vendor = $null
        $haystack = ([string]$name) + ' ' + ([string]$publisher)
        foreach ($pattern in @($cfg.vendorPatterns)) {
            if ($haystack.IndexOf($pattern, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $vendor = $pattern; break }
        }
        if ($null -eq $vendor) { continue }
        $isProtected = $false
        foreach ($protectedName in @($cfg.protectedNames)) {
            if ($haystack.IndexOf($protectedName, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $isProtected = $true; break }
        }
        $entries += [pscustomobject]@{
            key = $trimmed
            displayName = $name
            displayVersion = $displayVersion
            publisher = $publisher
            uninstallString = $uninstall
            vendor = $vendor
            protected = $isProtected
            systemComponent = $systemComponent
        }
    }
}
[IO.Directory]::CreateDirectory($stateRoot) | Out-Null
[IO.File]::WriteAllText($cfg.dumpPath, ($entries | ConvertTo-Json -Depth 6), [Text.Encoding]::UTF8)
$details = [pscustomobject]@{ count = $entries.Count; entries = @($entries); dump = $cfg.dumpPath }
""");
    }

    /// <summary>构建 OEM 预装卸载脚本（B87，白名单 + 默认 dry-run）。</summary>
    /// <param name="allowlist">白名单项（匹配类型、模式、静默参数）。</param>
    /// <param name="uninstallRoots">卸载注册表根。</param>
    /// <param name="vendorPatterns">厂商模式。</param>
    /// <param name="protectedNames">保护名单。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildOemUninstall(
        IEnumerable<(string Id, string Match, string Pattern, string SilentArgs)> allowlist,
        IReadOnlyList<string> uninstallRoots,
        IReadOnlyList<string> vendorPatterns,
        IReadOnlyList<string> protectedNames,
        bool dryRun)
    {
        var payload = new
        {
            dryRun,
            allowlist = allowlist.Select(static a => new { id = a.Id, match = a.Match, pattern = a.Pattern, silentArgs = a.SilentArgs }).ToArray(),
            uninstallRoots = uninstallRoots.ToArray(),
            vendorPatterns = vendorPatterns.ToArray(),
            protectedNames = protectedNames.ToArray()
        };

        return Wrap("B89-oem-uninstall", payload, """
$entries = @()
foreach ($root in @($cfg.uninstallRoots)) {
    $rootQuery = Invoke-Capture { reg.exe query $root }
    if ($rootQuery.ExitCode -ne 0) { continue }
    $subKeys = @($rootQuery.Output)
    $prefix = $root + '\'
    foreach ($subKey in $subKeys) {
        $trimmed = $subKey.Trim()
        if (-not $trimmed.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { continue }
        $query = @((Invoke-Capture { reg.exe query $trimmed }).Output)
        $name = $null
        $publisher = $null
        $uninstall = $null
        foreach ($line in $query) {
            if ($line -match '^\s+DisplayName\s+REG_SZ\s+(.*)$') { $name = $matches[1].Trim() }
            elseif ($line -match '^\s+Publisher\s+REG_SZ\s+(.*)$') { $publisher = $matches[1].Trim() }
            elseif ($line -match '^\s+UninstallString\s+REG_SZ\s+(.*)$') { $uninstall = $matches[1].Trim() }
        }
        if ($null -eq $name -or $null -eq $uninstall) { continue }
        $haystack = ([string]$name) + ' ' + ([string]$publisher)
        $vendor = $null
        foreach ($pattern in @($cfg.vendorPatterns)) {
            if ($haystack.IndexOf($pattern, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $vendor = $pattern; break }
        }
        if ($null -eq $vendor) { continue }
        $entries += [pscustomobject]@{ key = $trimmed; displayName = $name; uninstallString = $uninstall; vendor = $vendor }
    }
}
if ($entries.Count -eq 0) {
    Add-Skip 'oem:uninstall' 'no-vendor-software-detected'
    $details = [pscustomobject]@{ candidates = @(); actioned = @() }
    return
}
$actioned = @()
foreach ($entry in $entries) {
    $isProtected = $false
    foreach ($protectedName in @($cfg.protectedNames)) {
        if ($entry.displayName.IndexOf($protectedName, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $isProtected = $true; break }
    }
    if ($isProtected) {
        Add-Skip ('oem:' + $entry.displayName) 'protected-name'
        continue
    }
    $approved = $null
    foreach ($item in @($cfg.allowlist)) {
        if ($item.match -eq 'exact' -and $entry.displayName -eq $item.pattern) { $approved = $item; break }
    }
    if ($null -eq $approved) {
        Add-Skip ('oem:' + $entry.displayName) 'not-in-allowlist（默认只报告不卸载）'
        continue
    }
    Add-Change ('oem:' + $entry.displayName) 'installed' 'uninstall' ('run: ' + $approved.silentArgs)
    if (-not $dryRun) {
        $exePath = $entry.uninstallString
        if ($exePath.StartsWith('"')) {
            $endQuote = $exePath.IndexOf('"', 1)
            $exePath = $exePath.Substring(1, $endQuote - 1)
        }
        elseif ($exePath.IndexOf(' ') -gt 0) {
            $exePath = $exePath.Split(' ')[0]
        }
        if (-not [IO.File]::Exists($exePath)) {
            Add-Skip ('oem:' + $entry.displayName) 'uninstaller-missing'
            continue
        }
        $process = Start-Process -FilePath $exePath -ArgumentList $approved.silentArgs -Wait -PassThru
        $stillThere = Invoke-Capture { reg.exe query $entry.key }
        $removed = ($stillThere.ExitCode -ne 0)
        if (-not $removed) { $verified = $false }
        $actioned += [pscustomobject]@{ displayName = $entry.displayName; exitCode = $process.ExitCode; removed = $removed }
    }
}
$details = [pscustomobject]@{ candidates = @($entries); actioned = @($actioned) }
""");
    }

    /// <summary>构建诊断归档脚本（B93）。</summary>
    /// <param name="sourceRoot">归档源目录。</param>
    /// <param name="outputDir">输出目录。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildArchive(string sourceRoot, string outputDir, bool dryRun)
    {
        var payload = new { dryRun, sourceRoot, outputDir };

        return Wrap("B93-archive", payload, """
$stamp = (Get-Date).ToString('yyyyMMdd-HHmmss')
$zipPath = Join-Path $cfg.outputDir ('DesktopOps-diagnostics-' + $stamp + '.zip')
Add-Change 'archive' $cfg.sourceRoot $zipPath 'compress'
if (-not $dryRun) {
    [IO.Directory]::CreateDirectory($cfg.outputDir) | Out-Null
    if (-not [IO.Directory]::Exists($cfg.sourceRoot)) {
        Add-Skip 'archive' 'source-missing'
        $verified = $false
        return
    }
    # 输出目录位于归档源内部时排除自身：防止把正在写入的 zip 与历史诊断包递归打包导致文件占用。
    $items = @(Get-ChildItem -LiteralPath $cfg.sourceRoot -Force | Where-Object { $_.FullName -ne $cfg.outputDir })
    if ($items.Count -eq 0) {
        Add-Skip 'archive' 'source-empty'
        $verified = $false
        return
    }
    Compress-Archive -Path @($items | ForEach-Object { $_.FullName }) -DestinationPath $zipPath -Force -ErrorAction Stop
    $size = (Get-Item -LiteralPath $zipPath).Length
    $verified = ($size -gt 0)
    $details = [pscustomobject]@{ zip = $zipPath; sizeBytes = $size }
}
""");
    }
}
