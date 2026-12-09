namespace DesktopOps.Infrastructure.Configuration.P4B;

/// <summary>P4-B 远程脚本构建器（Windows Update 策略：注册表 + 服务单脚本）。</summary>
public static partial class P4BScripts
{
    /// <summary>构建 WU 策略脚本（B70：注册表策略与服务的组合）。</summary>
    /// <param name="items">注册表策略项。</param>
    /// <param name="services">服务配置项。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>远程脚本。</returns>
    public static string BuildWuPolicies(
        IEnumerable<(string Id, string Hive, string Key, string Name, string Type, string Value)> items,
        IEnumerable<(string Name, string Startup)> services,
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
            }).ToArray(),
            services = services.Select(static s => new { name = s.Name, startup = s.Startup }).ToArray()
        };

        return Wrap("B70-wu-policies", payload, """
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
    if (-not $dryRun) { Set-RegValue $fullKey $item.name $normalizedType $item.value }
}
foreach ($item in @($cfg.services)) {
    $current = Get-ServiceStartType $item.name
    if ($null -eq $current) {
        Add-Skip ('service:' + $item.name) 'service-not-found'
        continue
    }
    if ($current -eq $item.startup -or ($current -eq 'auto' -and $item.startup -eq 'automatic')) {
        Add-Skip ('service:' + $item.name) 'already-conformant'
        continue
    }
    Add-Change ('service:' + $item.name) $current $item.startup 'set'
    if (-not $dryRun) { Set-ServiceStart $item.name $item.startup }
}
if (-not $dryRun) {
    $allOk = $true
    foreach ($item in @($cfg.items)) {
        $check = Get-RegValue ($item.hive + '\' + $item.key) $item.name
        if ($null -eq $check) { $allOk = $false; continue }
        if ((Normalize-RegValue $check.Type $check.Data) -ne $item.value) { $allOk = $false }
    }
    foreach ($item in @($cfg.services)) {
        $check = Get-ServiceStartType $item.name
        if ($null -eq $check) { $allOk = $false; continue }
        if ($check -eq 'auto') { $check = 'automatic' }
        if ($check -ne $item.startup) { $allOk = $false }
    }
    $verified = $allOk
}
""");
    }
}
