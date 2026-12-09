namespace DesktopOps.Core.Network;

/// <summary>DNS 预设的取值方式。</summary>
public enum DnsPresetMode
{
    /// <summary>通过 DHCP 自动获取。</summary>
    Automatic = 0,

    /// <summary>使用固定 DNS 地址。</summary>
    Static = 1
}

/// <summary>清单驱动的 DNS 预设。</summary>
/// <param name="Id">唯一标识。</param>
/// <param name="DisplayName">显示名称。</param>
/// <param name="Description">说明文案。</param>
/// <param name="Mode">取值方式。</param>
/// <param name="Primary">首选 DNS；自动获取时为 null。</param>
/// <param name="Secondary">备选 DNS；可为 null。</param>
public sealed record DnsPreset(
    string Id,
    string DisplayName,
    string Description,
    DnsPresetMode Mode,
    string? Primary,
    string? Secondary)
{
    /// <summary>是否需要写入固定 DNS 地址。</summary>
    public bool WritesServers => Mode == DnsPresetMode.Static && !string.IsNullOrWhiteSpace(Primary);
}
