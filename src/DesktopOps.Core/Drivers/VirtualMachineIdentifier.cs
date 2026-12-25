using System.Globalization;

namespace DesktopOps.Core.Drivers;

/// <summary>虚拟机识别器（纯文本特征匹配）。</summary>
public static class VirtualMachineIdentifier
{
    /// <summary>根据探测事实与规则识别虚拟机平台。</summary>
    /// <param name="facts">探测事实。</param>
    /// <param name="patterns">厂商特征规则。</param>
    /// <returns>识别结果。</returns>
    public static VirtualMachineInfo Identify(
        VirtualizationFacts facts,
        IReadOnlyList<VirtualMachinePattern> patterns)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(patterns);
        var combined = string.Join(
            " | ",
            new[] { facts.Manufacturer, facts.Model, facts.BiosVendor, facts.BiosVersion }
                .Where(text => !string.IsNullOrWhiteSpace(text)));

        foreach (var pattern in patterns)
        {
            foreach (var keyword in pattern.Keywords)
            {
                if (!string.IsNullOrWhiteSpace(keyword)
                    && combined.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    return new VirtualMachineInfo(true, pattern.Platform, "命中特征：" + keyword);
                }
            }
        }

        if (facts.HypervisorPresent
            && combined.Contains("Virtual", StringComparison.OrdinalIgnoreCase))
        {
            return new VirtualMachineInfo(true, "UnknownVM", "HypervisorPresent 且名称含 Virtual");
        }

        return VirtualMachineInfo.Physical(
            string.Create(CultureInfo.InvariantCulture, $"OEM={combined}; Hypervisor={facts.HypervisorPresent}"));
    }
}

/// <summary>存储控制器分类器。</summary>
public static class StorageControllerClassifier
{
    /// <summary>按证据与规则分类控制器。</summary>
    /// <param name="controllers">探测到的控制器。</param>
    /// <param name="rules">匹配规则。</param>
    /// <returns>最高优先级分类结果。</returns>
    public static StorageControllerInfo Classify(
        IReadOnlyList<StorageControllerEvidence> controllers,
        IReadOnlyList<StorageControllerRule> rules)
    {
        ArgumentNullException.ThrowIfNull(controllers);
        ArgumentNullException.ThrowIfNull(rules);
        StorageControllerInfo? best = null;
        foreach (var controller in controllers)
        {
            var matched = Match(controller, rules);
            if (matched is null)
            {
                continue;
            }

            if (best is null || Priority(matched.Kind) > Priority(best.Kind))
            {
                best = matched;
            }
        }

        if (best is not null)
        {
            var matchedIds = controllers
                .Where(c => Match(c, rules) is { } m && m.Kind == best.Kind)
                .Select(c => c.InstanceId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return best with { MatchedInstanceIds = matchedIds };
        }

        return InferInboxController(controllers);
    }

    private static StorageControllerInfo? Match(
        StorageControllerEvidence controller,
        IReadOnlyList<StorageControllerRule> rules)
    {
        foreach (var rule in rules)
        {
            if (!string.IsNullOrWhiteSpace(rule.VendorToken)
                && !controller.InstanceId.Contains(rule.VendorToken, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var nameHit = rule.NameContains.Any(keyword =>
                !string.IsNullOrWhiteSpace(keyword)
                && controller.FriendlyName.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            var serviceHit = rule.ServiceContains.Any(keyword =>
                !string.IsNullOrWhiteSpace(keyword)
                && controller.ServiceName.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            if (nameHit || serviceHit)
            {
                return new StorageControllerInfo(
                    rule.Kind,
                    controller.InstanceId,
                    controller.FriendlyName,
                    RequiresDriverInjection(rule.Kind));
            }
        }

        return null;
    }

    private static StorageControllerInfo InferInboxController(IReadOnlyList<StorageControllerEvidence> controllers)
    {
        foreach (var controller in controllers)
        {
            if (controller.InstanceId.Contains("PCI\\", StringComparison.OrdinalIgnoreCase)
                && (controller.ServiceName.Contains("storahci", StringComparison.OrdinalIgnoreCase)
                    || controller.FriendlyName.Contains("SATA", StringComparison.OrdinalIgnoreCase)
                    || controller.FriendlyName.Contains("AHCI", StringComparison.OrdinalIgnoreCase)))
            {
                return new StorageControllerInfo(
                    StorageControllerKind.Ahci,
                    controller.InstanceId,
                    controller.FriendlyName,
                    false);
            }

            if (controller.ServiceName.Contains("stornvme", StringComparison.OrdinalIgnoreCase)
                || controller.FriendlyName.Contains("NVMe", StringComparison.OrdinalIgnoreCase))
            {
                return new StorageControllerInfo(
                    StorageControllerKind.Nvme,
                    controller.InstanceId,
                    controller.FriendlyName,
                    false);
            }
        }

        return new StorageControllerInfo(StorageControllerKind.Unknown, string.Empty, string.Empty, false);
    }

    private static bool RequiresDriverInjection(StorageControllerKind kind)
        => kind is StorageControllerKind.IntelVmd or StorageControllerKind.AmdRaid;

    private static int Priority(StorageControllerKind kind) => kind switch
    {
        StorageControllerKind.IntelVmd => 4,
        StorageControllerKind.AmdRaid => 3,
        StorageControllerKind.Ahci => 2,
        StorageControllerKind.Nvme => 1,
        _ => 0
    };
}
