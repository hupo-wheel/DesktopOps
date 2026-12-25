using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopOps.Core.Drivers;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>Windows Update 驱动更新查询（只读搜索，不下载不安装）。</summary>
public sealed partial class WindowsUpdateDriverService
{
    private static readonly TimeSpan SearchTimeout = TimeSpan.FromMinutes(3);
    private readonly IProcessRunner _runner;
    private readonly IReadOnlyList<WindowsUpdateDriverBlockRule> _blockRules;

    /// <summary>创建查询服务。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="manifestDirectory">manifests/drivers 目录（提供屏蔽规则；可空）。</param>
    public WindowsUpdateDriverService(IProcessRunner runner, string? manifestDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
        _blockRules = string.IsNullOrWhiteSpace(manifestDirectory)
            ? []
            : DriverManifestLoader.LoadWindowsUpdateBlockRules(manifestDirectory);
    }

    /// <summary>搜索可用的驱动更新候选。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>候选列表；联网失败或未找到时返回空列表。</returns>
    public async Task<IReadOnlyList<DriverCandidate>> SearchAsync(CancellationToken cancellationToken = default)
    {
        const string script = """
$ErrorActionPreference = 'Stop'
$session = New-Object -ComObject Microsoft.Update.Session
$searcher = $session.CreateUpdateSearcher()
$searcher.ServerSelection = 2
try {
  $result = $searcher.Search("IsInstalled=0 and Type='Driver'")
  $items = @()
  foreach ($update in $result.Updates) {
    $items += [pscustomobject]@{
      title = [string]$update.Title
      driverClass = [string]$update.DriverClass
      hardwareId = [string]$update.DriverHardwareID
      provider = [string]$update.DriverProvider
      driverDate = [string]$update.DriverVerDate
    }
  }
  $items | ConvertTo-Json -Compress -Depth 4
} catch {
  '[]'
}
""";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var result = await _runner.RunAsync(
            new ProcessRequest
            {
                FileName = "powershell.exe",
                Arguments =
                [
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-EncodedCommand",
                    encoded
                ],
                Timeout = SearchTimeout
            },
            cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return [];
        }

        return Filter(Parse(result.StandardOutput), _blockRules);
    }

    /// <summary>按屏蔽规则过滤候选驱动。</summary>
    /// <param name="candidates">候选驱动。</param>
    /// <param name="rules">屏蔽规则。</param>
    /// <returns>过滤后的候选。</returns>
    public static IReadOnlyList<DriverCandidate> Filter(
        IReadOnlyList<DriverCandidate> candidates,
        IReadOnlyList<WindowsUpdateDriverBlockRule> rules)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.Count == 0)
        {
            return candidates;
        }

        return candidates.Where(candidate => !rules.Any(rule => Matches(candidate, rule))).ToList();
    }

    private static bool Matches(DriverCandidate candidate, WindowsUpdateDriverBlockRule rule)
    {
        var classOk = rule.DriverClasses.Count == 0
            || rule.DriverClasses.Any(value =>
                string.Equals(value, candidate.DriverClass, StringComparison.OrdinalIgnoreCase));
        if (!classOk)
        {
            return false;
        }

        if (rule.VendorContains.Count == 0 && rule.HardwareIdContains.Count == 0)
        {
            return true;
        }

        var vendorMatch = rule.VendorContains.Any(value =>
            !string.IsNullOrWhiteSpace(value)
            && (candidate.Provider.Contains(value, StringComparison.OrdinalIgnoreCase)
                || candidate.InfName.Contains(value, StringComparison.OrdinalIgnoreCase)));
        var hardwareMatch = rule.HardwareIdContains.Any(value =>
            !string.IsNullOrWhiteSpace(value)
            && candidate.HardwareIds.Any(id => id.Contains(value, StringComparison.OrdinalIgnoreCase)));
        return vendorMatch || hardwareMatch;
    }

    /// <summary>构造 Windows Update 驱动更新安装脚本（过滤屏蔽规则）。</summary>
    /// <param name="rules">屏蔽规则。</param>
    /// <returns>PowerShell 脚本。</returns>
    public static string BuildInstallScript(IReadOnlyList<WindowsUpdateDriverBlockRule> rules)
        => BuildOperationScript(rules, install: true);

    /// <summary>构造在系统内隐藏被屏蔽驱动更新的脚本（设置 IsHidden）。</summary>
    /// <param name="rules">屏蔽规则。</param>
    /// <returns>PowerShell 脚本。</returns>
    public static string BuildHideBlockedScript(IReadOnlyList<WindowsUpdateDriverBlockRule> rules)
        => BuildOperationScript(rules, install: false);

    /// <summary>下载并安装未被屏蔽的 Windows Update 驱动更新（需要目标机联网与管理员权限）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>安装结果。</returns>
    public async Task<WindowsUpdateInstallResult> InstallUpdatesAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunScriptAsync(BuildInstallScript(_blockRules), cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return new WindowsUpdateInstallResult(0, 0, false, ["Windows Update 驱动安装脚本失败：" + Tail(result.StandardError)]);
        }

        return ParseInstallResult(result.StandardOutput);
    }

    /// <summary>在系统内隐藏被屏蔽规则命中的 Windows Update 驱动更新（如 AMD 显卡驱动）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>隐藏数量。</returns>
    public async Task<int> HideBlockedUpdatesAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunScriptAsync(BuildHideBlockedScript(_blockRules), cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return 0;
        }

        return ParseHiddenCount(result.StandardOutput);
    }

    /// <summary>解析安装脚本输出。</summary>
    /// <param name="json">脚本输出。</param>
    /// <returns>安装结果。</returns>
    public static WindowsUpdateInstallResult ParseInstallResult(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new WindowsUpdateInstallResult(0, 0, false, ["Windows Update 输出为空"]);
        }

        var start = json.IndexOf('{', StringComparison.Ordinal);
        if (start < 0)
        {
            return new WindowsUpdateInstallResult(0, 0, false, ["Windows Update 输出中未找到 JSON"]);
        }

        var jsonText = json[start..].Trim();
        var end = jsonText.LastIndexOf('}');
        if (end <= 0)
        {
            return new WindowsUpdateInstallResult(0, 0, false, ["Windows Update JSON 不完整"]);
        }

        try
        {
            using var document = JsonDocument.Parse(jsonText[..(end + 1)]);
            var root = document.RootElement;
            var installed = GetInt(root, "installed");
            var blocked = GetInt(root, "blocked");
            var reboot = root.TryGetProperty("rebootRequired", out var rebootElement)
                && rebootElement.ValueKind == JsonValueKind.True;
            var errors = new List<string>();
            if (root.TryGetProperty("errors", out var errorsElement)
                && errorsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in errorsElement.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        errors.Add(item.GetString() ?? string.Empty);
                    }
                }
            }

            return new WindowsUpdateInstallResult(installed, blocked, reboot, errors);
        }
        catch (JsonException)
        {
            return new WindowsUpdateInstallResult(0, 0, false, ["Windows Update JSON 解析失败"]);
        }
    }

    /// <summary>解析隐藏脚本输出中的隐藏数量。</summary>
    /// <param name="json">脚本输出。</param>
    /// <returns>隐藏数量。</returns>
    public static int ParseHiddenCount(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return 0;
        }

        var start = json.IndexOf('{', StringComparison.Ordinal);
        var end = json.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return 0;
        }

        try
        {
            using var document = JsonDocument.Parse(json[start..(end + 1)]);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? GetInt(document.RootElement, "hidden")
                : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private async Task<ProcessResult> RunScriptAsync(string script, CancellationToken cancellationToken)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return await _runner.RunAsync(
            new ProcessRequest
            {
                FileName = "powershell.exe",
                Arguments =
                [
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-EncodedCommand",
                    encoded
                ],
                Timeout = SearchTimeout
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static string BuildOperationScript(IReadOnlyList<WindowsUpdateDriverBlockRule> rules, bool install)
    {
        var classes = rules.SelectMany(rule => rule.DriverClasses).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var vendors = rules.SelectMany(rule => rule.VendorContains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var hardwareIds = rules.SelectMany(rule => rule.HardwareIdContains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var tail = install
            ? """
$out = [ordered]@{ installed = 0; blocked = $blocked; rebootRequired = $false; errors = @() }
if ($toInstall.Count -gt 0) {
  try {
    $downloader = $session.CreateUpdateDownloader()
    $downloader.Updates = $toInstall
    $downloadResult = $downloader.Download()
    if ($downloadResult.ResultCode -ne 2) { $out.errors += ('下载失败，结果码 ' + $downloadResult.ResultCode) }
    else {
      $installer = $session.CreateUpdateInstaller()
      $installer.Updates = $toInstall
      $installResult = $installer.Install()
      $out.installed = $toInstall.Count
      $out.rebootRequired = [bool]$installResult.RebootRequired
      if ($installResult.ResultCode -ne 2) { $out.errors += ('安装失败，结果码 ' + $installResult.ResultCode) }
    }
  } catch { $out.errors += $_.Exception.Message }
}
$out | ConvertTo-Json -Compress -Depth 4
"""
            : """
$hidden = 0
foreach ($update in $result.Updates) {
  if (Test-Blocked $update) {
    try { $update.IsHidden = $true; $hidden++ } catch { }
  }
}
[ordered]@{ hidden = $hidden } | ConvertTo-Json -Compress -Depth 4
""";
        return $$"""
$ErrorActionPreference = 'Stop'
$blockedClasses = @({{PsArray(classes)}})
$blockedVendors = @({{PsArray(vendors)}})
$blockedHardwareIds = @({{PsArray(hardwareIds)}})
function Test-Blocked($update) {
  $inClass = ($blockedClasses.Count -eq 0) -or ($blockedClasses -contains [string]$update.DriverClass)
  if (-not $inClass) { return $false }
  if ($blockedVendors.Count -eq 0 -and $blockedHardwareIds.Count -eq 0) { return $true }
  $title = [string]$update.Title
  $provider = [string]$update.DriverProvider
  $hardwareId = [string]$update.DriverHardwareID
  foreach ($vendor in $blockedVendors) {
    if ($vendor -and (($title -like ('*' + $vendor + '*')) -or ($provider -like ('*' + $vendor + '*')))) { return $true }
  }
  foreach ($hw in $blockedHardwareIds) {
    if ($hw -and ($hardwareId -like ('*' + $hw + '*'))) { return $true }
  }
  return $false
}
$session = New-Object -ComObject Microsoft.Update.Session
$searcher = $session.CreateUpdateSearcher()
$searcher.ServerSelection = 2
$result = $searcher.Search("IsInstalled=0 and Type='Driver'")
$toInstall = New-Object -ComObject Microsoft.Update.UpdateColl
$blocked = 0
foreach ($update in $result.Updates) {
  if (Test-Blocked $update) { $blocked++; continue }
  if (-not $update.IsHidden) { [void]$toInstall.Add($update) }
}
{{tail}}
""";
    }

    /// <summary>
    /// 生成合并后的首登 Windows Update + 显卡保护脚本（单一 WUA 搜索，G2 隐藏与 Phase 3 安装互斥，无空 catch）。
    /// 依赖外层脚本已设置的变量：$gpuVendor、$gpuExpectedVersion、$gpuVerified、$gpuDeviceOk、$gpuSkippedReasonEffective、
    /// $optimizationSwitchOff、$allowGlobalFallback、$runWuInstall，以及辅助函数 Add-DriverResult。
    /// </summary>
    public static string BuildFirstLogonMergedScript(
        IReadOnlyList<WindowsUpdateDriverBlockRule> rules,
        bool runWuInstall)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var filterDefs = new List<string>();
        foreach (var rule in rules)
        {
            var vendor = string.IsNullOrWhiteSpace(rule.Vendor) ? string.Empty : rule.Vendor;
            var respect = rule.RespectOptimizationSwitch ? "$true" : "$false";
            filterDefs.Add(
                "    @{ id = '" + Escape(rule.Id) + "'; classes = @(" + PsArray(rule.DriverClasses)
                + "); vendors = @(" + PsArray(rule.VendorContains)
                + "); hwids = @(" + PsArray(rule.HardwareIdContains)
                + "); vendor = '" + Escape(vendor) + "'; respectSwitch = " + respect + " }");
        }

        var filtersLiteral = filterDefs.Count == 0 ? "@()" : "@(\n" + string.Join(",\n", filterDefs) + "\n)";
        return $$"""
$ErrorActionPreference = 'Stop'
$runWuInstall = {{(runWuInstall ? "$true" : "$false")}}
$filters = {{filtersLiteral}}
function Test-FilterExplicitMatch($update) {
  foreach ($f in $filters) {
    $clsOk = ($f.classes.Count -eq 0) -or ($f.classes -contains [string]$update.DriverClass)
    if (-not $clsOk) { continue }
    $hwId = [string]$update.DriverHardwareID
    $prov = [string]$update.DriverProvider
    $title = [string]$update.Title
    $vOk = $false
    foreach ($v in $f.vendors) { if ($v -and (($prov -like ('*' + $v + '*')) -or ($title -like ('*' + $v + '*')))) { $vOk = $true; break } }
    $hOk = $false
    foreach ($h in $f.hwids) { if ($h -and ($hwId -like ('*' + $h + '*') -or $title.Contains($h))) { $hOk = $true; break } }
    if ($f.vendors.Count -eq 0 -and $f.hwids.Count -eq 0) { return $f }
    if ($vOk -or $hOk) { return $f }
  }
  return $null
}
$gpuToken = ''
if ($gpuVendor -eq 'amd') { $gpuToken = 'VEN_1002' }
elseif ($gpuVendor -eq 'nvidia') { $gpuToken = 'VEN_10DE' }

$session = New-Object -ComObject Microsoft.Update.Session
$searcher = $session.CreateUpdateSearcher()
$searcher.ServerSelection = 2
$searchResult = $searcher.Search("IsInstalled=0 and Type='Driver'")
$toInstall = New-Object -ComObject Microsoft.Update.UpdateColl
$blockedCount = 0
$hiddenCount = 0
$hideAttempts = 0
$hiddenIds = @()
$wuErrors = @()

foreach ($update in $searchResult.Updates) {
  try {
    if ([bool]$update.IsHidden) { $blockedCount++; continue }
    $explicit = Test-FilterExplicitMatch $update
    $shouldHide = $false
    $ruleLabel = ''
    if ($null -ne $explicit) {
      # 9.3 合并判定顺序：wu-driver-filters 显式命中优先（若尊重优化开关且开关为关闭排除驱动更新状态，则全局策略已覆盖，跳过重复隐藏）
      $respect = [bool]$explicit.respectSwitch
      if ($respect -and (-not $optimizationSwitchOff)) {
        Add-DriverResult 'G2' ([string]$update.Title) 'switch-on-skip' $null $null $null 'respectOptimizationSwitch: 全局排除驱动更新已生效，跳过重复隐藏'
        $blockedCount++
        continue
      }
      $shouldHide = $true
      $ruleLabel = [string]$explicit.id
    } elseif ($gpuVendor -ne 'none' -and [string]::IsNullOrEmpty($gpuSkippedReasonEffective)) {
      # 否则按 9.1 条件判定（G1 必须已验证成功）
      $hwId = [string]$update.DriverHardwareID
      if ([string]$update.DriverClass -eq 'Display' -and $gpuToken -and ($hwId -like ('*' + $gpuToken + '*'))) {
        $shouldHide = $gpuVerified
        $ruleLabel = 'gpu-protection-9.1'
      }
    }

    if ($shouldHide) {
      $hideAttempts++
      try {
        $update.IsHidden = $true
        $hiddenCount++
        $hiddenIds += [string]$update.Identity.UpdateID
        Add-DriverResult 'G2-hide' ([string]$update.Title) ('hidden:' + $ruleLabel) $null $null $null ('updateId=' + [string]$update.Identity.UpdateID)
      } catch {
        $wuErrors += ('hide ' + [string]$update.Title + ': ' + $_.Exception.Message)
        Add-DriverResult 'G2-hide' ([string]$update.Title) 'failed' $null $_.Exception.HResult $_.Exception.GetType().FullName $_.Exception.Message
      }
      continue
    }

    if ($runWuInstall) {
      [void]$toInstall.Add($update)
    }
  } catch {
    $wuErrors += $_.Exception.Message
    Add-DriverResult 'Phase3' ([string]$update.Title) 'failed' $null $_.Exception.HResult $_.Exception.GetType().FullName $_.Exception.Message
  }
}

$installedCount = 0
$rebootRequired = $false
if ($runWuInstall -and $toInstall.Count -gt 0) {
  try {
    $downloader = $session.CreateUpdateDownloader()
    $downloader.Updates = $toInstall
    $downloadResult = $downloader.Download()
    if ($downloadResult.ResultCode -ne 2) {
      $msg = '下载失败，结果码 ' + $downloadResult.ResultCode
      $wuErrors += $msg
      Add-DriverResult 'Phase3' 'WU download' 'failed' $downloadResult.ResultCode $null $null $msg
    } else {
      $installer = $session.CreateUpdateInstaller()
      $installer.Updates = $toInstall
      $installResult = $installer.Install()
      $installedCount = $toInstall.Count
      $rebootRequired = [bool]$installResult.RebootRequired
      if ($installResult.ResultCode -ne 2) {
        $msg = '安装失败，结果码 ' + $installResult.ResultCode
        $wuErrors += $msg
        Add-DriverResult 'Phase3' 'WU install' 'failed' $installResult.ResultCode $null $null $msg
      } else {
        Add-DriverResult 'Phase3' 'WU install' 'installed' $installResult.ResultCode $null $null ($installedCount.ToString() + ' driver updates installed')
      }
    }
  } catch {
    $wuErrors += $_.Exception.Message
    Add-DriverResult 'Phase3' 'WU install' 'failed' $null $_.Exception.HResult $_.Exception.GetType().FullName $_.Exception.Message
  }
}

$fallbackUsed = 'none'
$skippedOut = if ([string]::IsNullOrEmpty($gpuSkippedReasonEffective)) { $null } else { $gpuSkippedReasonEffective }
if ($hideAttempts -gt 0 -and $hiddenCount -eq 0 -and $allowGlobalFallback -and $optimizationSwitchOff -and $gpuVendor -ne 'none' -and $gpuVerified) {
  try {
    # 兜底仅主手段全部失败且清单显式 allowGlobalFallback:true 时写入；该键为全局排除质量更新中的驱动，影响范围大于隐藏单项
    $key = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate'
    if (-not (Test-Path -LiteralPath $key)) { New-Item -Path $key -Force | Out-Null }
    Set-ItemProperty -LiteralPath $key -Name 'ExcludeWUDriversInQualityUpdate' -Value 1 -Type DWord -Force
    $fallbackUsed = 'registry-global'
    Add-DriverResult 'G2-fallback' 'ExcludeWUDriversInQualityUpdate' 'FallbackUsed' 0 $null $null '全局排除质量更新中的驱动已启用（粗粒度）'
  } catch {
    Add-DriverResult 'G2-fallback' 'ExcludeWUDriversInQualityUpdate' 'failed' $null $_.Exception.HResult $_.Exception.GetType().FullName $_.Exception.Message
  }
}

$companionState = 'missing'
try {
  if ($gpuVendor -eq 'amd') {
    # 实测：Adrenalin 客户端为 C:\Program Files\AMD\CNext\CNext\RadeonSoftware.exe；AUEPLauncher 为 AMD Software 安装器组件
    $hasClient = Test-Path -LiteralPath 'C:\Program Files\AMD\CNext\CNext\RadeonSoftware.exe'
    $hasSvc = [bool](@(Get-Service -ErrorAction SilentlyContinue | Where-Object { $_.Name -in @('AUEPLauncher', 'AMD Crash Defender Service', 'AMD External Events Utility') } | Select-Object -First 1).Count)
    if ($hasClient -or $hasSvc) { $companionState = 'present' } else { $companionState = 'missing' }
  } elseif ($gpuVendor -eq 'nvidia') {
    # 实测/公开资料：NVIDIA App/控制面板由 NvContainerLocalSystem、NVDisplay.ContainerLocalSystem 承载
    $hasDir = Test-Path -LiteralPath 'C:\Program Files\NVIDIA Corporation'
    $hasSvc = [bool](@(Get-Service -ErrorAction SilentlyContinue | Where-Object { $_.Name -in @('NvContainerLocalSystem', 'NVDisplay.ContainerLocalSystem') } | Select-Object -First 1).Count)
    if ($hasDir -or $hasSvc) { $companionState = 'present' } else { $companionState = 'missing' }
  } else {
    $companionState = 'missing'
  }
} catch {
  $companionState = 'failed'
}
if ($gpuVendor -ne 'none' -and $companionState -ne 'present') {
  Add-DriverResult 'G3' 'gpu-vendor-management-app' 'CompanionAppFailed' $null $null $null ('厂商管理软件组件状态=' + $companionState + '（仅记录，不阻断部署）')
} else {
  Add-DriverResult 'G3' 'gpu-vendor-management-app' ('kept:' + $companionState) $null $null $null '厂商管理软件保留（不卸载/不精简）'
}

$gpuReport = [ordered]@{
  vendor = $gpuVendor
  optimizationSwitchOff = [bool]$optimizationSwitchOff
  installVerified = [bool]$gpuVerified
  installedVersion = [string]$gpuInstalledVersion
  hiddenUpdateCount = $hiddenCount
  hiddenUpdateIds = @($hiddenIds)
  fallbackUsed = $fallbackUsed
  companionApp = $companionState
  skippedReason = $skippedOut
}
$summary = [ordered]@{
  installed = $installedCount
  blocked = $blockedCount
  hidden = $hiddenCount
  rebootRequired = $rebootRequired
  errors = @($wuErrors)
  gpuProtection = $gpuReport
}
$summary | ConvertTo-Json -Depth 6 -Compress
""";
    }

    private static string Escape(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static string PsArray(IEnumerable<string> values)
        => string.Join(", ", values.Select(value => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'"));

    private static int GetInt(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : 0;

    private static string Tail(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= 240 ? trimmed : trimmed[^240..];
    }

    /// <summary>解析 Windows Update 搜索结果 JSON。</summary>
    /// <param name="json">PowerShell 输出。</param>
    /// <returns>候选列表。</returns>
    public static IReadOnlyList<DriverCandidate> Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        var start = json.IndexOfAny(['{', '[']);
        if (start < 0)
        {
            return [];
        }

        var jsonText = json[start..].Trim();
        var closing = jsonText.StartsWith('[') ? jsonText.LastIndexOf(']') : jsonText.LastIndexOf('}');
        if (closing <= 0)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(jsonText[..(closing + 1)]);
            var root = document.RootElement;
            var items = new List<JsonElement>();
            if (root.ValueKind == JsonValueKind.Array)
            {
                items.AddRange(root.EnumerateArray());
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                items.Add(root);
            }

            var candidates = new List<DriverCandidate>();
            foreach (var item in items)
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var title = GetString(item, "title");
                var hardwareId = GetString(item, "hardwareId");
                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(hardwareId))
                {
                    continue;
                }

                var versionMatch = VersionRegex().Match(title);
                candidates.Add(new DriverCandidate(
                    DriverPackageSource.WindowsUpdate,
                    InfName: title,
                    Provider: GetString(item, "provider"),
                    Version: versionMatch.Success ? versionMatch.Value : string.Empty,
                    DriverDate: NormalizeDate(item),
                    HardwareIds: hardwareId
                        .Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    IsSigned: true,
                    Architecture: null,
                    LocalDirectory: null,
                    DriverClass: GetString(item, "driverClass")));
            }

            return candidates;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string NormalizeDate(JsonElement item)
    {
        if (!item.TryGetProperty("driverDate", out var value))
        {
            return string.Empty;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            _ => value.ToString()
        };
    }

    private static string GetString(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    [GeneratedRegex(@"\b\d+\.\d+\.\d+\.\d+\b", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();
}

/// <summary>Windows Update 驱动更新安装结果。</summary>
/// <param name="Installed">安装的更新数量。</param>
/// <param name="Blocked">被屏蔽规则过滤的数量。</param>
/// <param name="RebootRequired">是否需要重启。</param>
/// <param name="Errors">错误信息。</param>
public sealed record WindowsUpdateInstallResult(
    int Installed,
    int Blocked,
    bool RebootRequired,
    IReadOnlyList<string> Errors);
