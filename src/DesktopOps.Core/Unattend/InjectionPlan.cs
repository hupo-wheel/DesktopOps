namespace DesktopOps.Core.Unattend;

/// <summary>执行计划条目的严重级别。</summary>
public enum InjectionPlanSeverity
{
    /// <summary>普通说明。</summary>
    Info = 0,

    /// <summary>需要人工留意。</summary>
    Warning = 1
}

/// <summary>一条执行计划说明；ResourceKey 非空时由界面解析为本地化文案。</summary>
/// <param name="ResourceKey">资源键；技术说明为 null。</param>
/// <param name="Detail">技术说明（ASCII，可含配置值）。</param>
/// <param name="Severity">严重级别。</param>
public sealed record InjectionPlanItem(
    string? ResourceKey,
    string Detail,
    InjectionPlanSeverity Severity);

/// <summary>根据配置生成注入/生成计划，并标注跳过的写入节点。</summary>
public static class InjectionPlanBuilder
{
    /// <summary>生成计划。</summary>
    /// <param name="configuration">配置。</param>
    /// <param name="dnsServers">固定 DNS 地址；null 表示自动获取。</param>
    /// <returns>计划条目。</returns>
    public static IReadOnlyList<InjectionPlanItem> Build(
        WizardConfiguration configuration,
        IReadOnlyList<string>? dnsServers)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var items = new List<InjectionPlanItem>();
        var join = configuration.DomainJoin;
        if (!join.IsJoinEnabled)
        {
            items.Add(new InjectionPlanItem(
                UnattendTextKeys.JoinSkipped,
                "join: skipped (workgroup)",
                InjectionPlanSeverity.Info));
        }
        else if (join.Mode == DomainJoinMode.OfflineDjoin)
        {
            items.Add(new InjectionPlanItem(
                null,
                "join: djoin /provision /domain " + join.Domain.Trim()
                    + " /machine " + configuration.DeviceName.EffectiveComputerName
                    + " /pkg <blob>; then requestODJ in WinPE",
                InjectionPlanSeverity.Info));
            items.Add(new InjectionPlanItem(
                null,
                "join: offline djoin writes the blob outside unattend.xml",
                InjectionPlanSeverity.Warning));
        }
        else
        {
            items.Add(new InjectionPlanItem(
                null,
                "join: specialize Microsoft-Windows-UnattendedJoin\\Identification; domain="
                    + join.Domain.Trim()
                    + "; ou=" + (string.IsNullOrWhiteSpace(join.OuPath) ? "<default>" : join.OuPath.Trim()),
                InjectionPlanSeverity.Info));
        }

        var network = configuration.Network;
        if (!network.IsStaticIpEnabled)
        {
            items.Add(new InjectionPlanItem(
                UnattendTextKeys.NetSkipped,
                "network: dhcp (automatic)",
                InjectionPlanSeverity.Info));
            return items;
        }

        var mac = NetworkAddressing.NormalizeMac(network.MacAddress) ?? network.MacAddress.Trim();
        items.Add(new InjectionPlanItem(
            null,
            "network: interface match basis MAC=" + mac
                + (string.IsNullOrWhiteSpace(network.AdapterDescription)
                    ? string.Empty
                    : "; adapter=" + network.AdapterDescription.Trim())
                + "; ip=" + network.IpAddress.Trim()
                + "; mask=" + network.SubnetMask.Trim()
                + "; gateway=" + network.Gateway.Trim(),
            InjectionPlanSeverity.Info));

        items.Add(dnsServers is { Count: > 0 }
            ? new InjectionPlanItem(
                null,
                "dns: static " + string.Join(",", dnsServers) + " via FirstLogonCommands (fallback)",
                InjectionPlanSeverity.Info)
            : new InjectionPlanItem(
                null,
                "dns: automatic (dhcp)",
                InjectionPlanSeverity.Info));

        return items;
    }
}
