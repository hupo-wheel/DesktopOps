namespace DesktopOps.Core.Drivers;

/// <summary>驱动排除规则。</summary>
/// <param name="Id">规则标识。</param>
/// <param name="ProviderContains">厂商/提供者包含文本。</param>
/// <param name="DeviceNameContains">设备名/描述包含文本。</param>
/// <param name="ClassName">设备类（精确匹配，可空）。</param>
/// <param name="HardwareIdContains">硬件 ID 包含文本。</param>
public sealed record DriverExclusionRule(
    string Id,
    IReadOnlyList<string> ProviderContains,
    IReadOnlyList<string> DeviceNameContains,
    string? ClassName,
    IReadOnlyList<string> HardwareIdContains);

/// <summary>驱动排除策略：命中任一规则即不备份。</summary>
public sealed class DriverExclusionPolicy
{
    private readonly IReadOnlyList<DriverExclusionRule> _rules;

    /// <summary>创建排除策略。</summary>
    /// <param name="rules">规则列表。</param>
    public DriverExclusionPolicy(IReadOnlyList<DriverExclusionRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        _rules = rules;
    }

    /// <summary>规则数量。</summary>
    public int RuleCount => _rules.Count;

    /// <summary>空策略。</summary>
    public static DriverExclusionPolicy Empty { get; } = new([]);

    /// <summary>判断驱动是否应排除。</summary>
    /// <param name="driver">驱动设备信息。</param>
    /// <returns>命中规则时返回排除原因；否则返回 null。</returns>
    public string? GetExclusionReason(DriverDeviceInfo driver)
    {
        ArgumentNullException.ThrowIfNull(driver);
        var hardwareIds = new List<string> { driver.DeviceId };
        return GetExclusionReason(
            driver.Provider,
            driver.DeviceName,
            driver.ClassName,
            hardwareIds);
    }

    /// <summary>按字段判断是否排除。</summary>
    /// <param name="provider">提供者。</param>
    /// <param name="deviceName">设备名。</param>
    /// <param name="className">设备类。</param>
    /// <param name="hardwareIds">硬件 ID 列表。</param>
    /// <returns>命中规则时返回排除原因；否则返回 null。</returns>
    public string? GetExclusionReason(
        string provider,
        string deviceName,
        string className,
        IReadOnlyList<string> hardwareIds)
    {
        foreach (var rule in _rules)
        {
            if (!string.IsNullOrWhiteSpace(rule.ClassName)
                && !string.Equals(rule.ClassName, className, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ContainsAny(provider, rule.ProviderContains)
                || ContainsAny(deviceName, rule.DeviceNameContains)
                || ContainsAny(hardwareIds, rule.HardwareIdContains))
            {
                return "命中排除规则：" + rule.Id;
            }
        }

        return null;
    }

    private static bool ContainsAny(string value, IReadOnlyList<string> needles)
    {
        if (string.IsNullOrEmpty(value) || needles.Count == 0)
        {
            return false;
        }

        foreach (var needle in needles)
        {
            if (!string.IsNullOrWhiteSpace(needle)
                && value.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsAny(IReadOnlyList<string> values, IReadOnlyList<string> needles)
    {
        if (values.Count == 0 || needles.Count == 0)
        {
            return false;
        }

        foreach (var value in values)
        {
            if (ContainsAny(value, needles))
            {
                return true;
            }
        }

        return false;
    }
}
