namespace DesktopOps.Core.Unattend;

/// <summary>第 5、6 步对外暴露的资源键；文案由 StepStrings.xaml 提供。</summary>
public static class UnattendTextKeys
{
    /// <summary>域名缺失或格式错误。</summary>
    public const string DomainRequired = "Err.DomainRequired";

    /// <summary>域账号缺失。</summary>
    public const string CredentialRequired = "Err.CredentialRequired";

    /// <summary>OU 格式错误。</summary>
    public const string OuFormat = "Err.OuFormat";

    /// <summary>IPv4 格式错误。</summary>
    public const string IpInvalid = "Err.IpInvalid";

    /// <summary>子网掩码错误。</summary>
    public const string MaskInvalid = "Err.MaskInvalid";

    /// <summary>网关缺失、非法或跨网段。</summary>
    public const string GatewayNotSame = "Err.GatewayNotSame";

    /// <summary>DNS 地址错误。</summary>
    public const string DnsInvalid = "Err.DnsInvalid";

    /// <summary>MAC 地址缺失或非法。</summary>
    public const string MacRequired = "Err.MacRequired";

    /// <summary>未生成加域节点。</summary>
    public const string JoinSkipped = "Plan.JoinSkipped";

    /// <summary>未生成 TCPIP 节点。</summary>
    public const string NetSkipped = "Plan.NetSkipped";
}
