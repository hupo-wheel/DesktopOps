using System.Xml.Linq;

namespace DesktopOps.Core.Unattend;

/// <summary>加域执行方式。</summary>
public enum DomainJoinMode
{
    /// <summary>离线 djoin：先 provision，再在脱机映像上 requestODJ。</summary>
    OfflineDjoin = 0,

    /// <summary>在线 specialize：由 unattend 的 UnattendedJoin 组件完成。</summary>
    OnlineSpecialize = 1
}

/// <summary>DNS 来源。</summary>
public enum DnsSourceMode
{
    /// <summary>DHCP 自动获取。</summary>
    Automatic = 0,

    /// <summary>来自清单预设。</summary>
    Preset = 1,

    /// <summary>界面内自定义。</summary>
    Custom = 2
}

/// <summary>本地账户配置。</summary>
public sealed class AccountConfig
{
    /// <summary>用户名；留空表示使用内置 Administrator。</summary>
    public string UserName { get; set; } = string.Empty;

    /// <summary>密码；允许为空，空密码不生成 Password 节点。</summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>是否加入本机管理员组。</summary>
    public bool AddToAdministrators { get; set; } = true;

    /// <summary>实际写入的用户名。</summary>
    public string EffectiveUserName
        => string.IsNullOrWhiteSpace(UserName) ? "Administrator" : UserName.Trim();

    /// <summary>是否使用内置 Administrator。</summary>
    public bool IsBuiltInAdministrator
        => string.Equals(EffectiveUserName, "Administrator", StringComparison.OrdinalIgnoreCase);
}

/// <summary>计算机名配置。</summary>
public sealed class DeviceNameConfig
{
    /// <summary>自定义计算机名；留空表示由系统决定。</summary>
    public string ComputerName { get; set; } = string.Empty;

    /// <summary>是否使用随机计算机名。</summary>
    public bool UseRandomName { get; set; }

    /// <summary>写入 unattend 的名称；随机模式为 *。</summary>
    public string EffectiveComputerName
        => UseRandomName ? "*" : ComputerName.Trim();

    /// <summary>是否存在确定且非随机的名称。</summary>
    public bool IsNameConfigured
        => !UseRandomName && !string.IsNullOrWhiteSpace(ComputerName);
}

/// <summary>加域配置。</summary>
public sealed class DomainJoinConfig
{
    /// <summary>是否启用加域。</summary>
    public bool IsJoinEnabled { get; set; }

    /// <summary>加域方式。</summary>
    public DomainJoinMode Mode { get; set; } = DomainJoinMode.OfflineDjoin;

    /// <summary>域名。</summary>
    public string Domain { get; set; } = string.Empty;

    /// <summary>组织单位 DN；留空表示默认容器。</summary>
    public string OuPath { get; set; } = string.Empty;

    /// <summary>域账号。</summary>
    public string UserName { get; set; } = string.Empty;

    /// <summary>域密码；仅保存在内存与 DPAPI 保护的导出文件中。</summary>
    public string Password { get; set; } = string.Empty;
}

/// <summary>网络配置。</summary>
public sealed class NetworkConfig
{
    /// <summary>是否启用静态 IP。</summary>
    public bool IsStaticIpEnabled { get; set; }

    /// <summary>网卡 MAC（用户输入或检测所得，允许任意分隔符）。</summary>
    public string MacAddress { get; set; } = string.Empty;

    /// <summary>网卡描述，仅用于计划展示。</summary>
    public string AdapterDescription { get; set; } = string.Empty;

    /// <summary>IPv4 地址。</summary>
    public string IpAddress { get; set; } = string.Empty;

    /// <summary>子网掩码（点分或前缀长度）。</summary>
    public string SubnetMask { get; set; } = string.Empty;

    /// <summary>默认网关。</summary>
    public string Gateway { get; set; } = string.Empty;

    /// <summary>DNS 来源。</summary>
    public DnsSourceMode DnsSource { get; set; } = DnsSourceMode.Automatic;

    /// <summary>选中的预设标识。</summary>
    public string DnsPresetId { get; set; } = "dhcp";

    /// <summary>自定义 DNS 地址；多个用逗号分隔。</summary>
    public string CustomDnsServers { get; set; } = string.Empty;
}

/// <summary>附加的首登命令（Order 排在 DNS 兜底之后）。</summary>
/// <param name="Description">显示说明；不能为空。</param>
/// <param name="CommandLine">命令行；超过 1024 字符的 PowerShell 编码命令会外置为脚本文件。</param>
public sealed record FirstLogonCommandSpec(string Description, string CommandLine);

/// <summary>外置的首登脚本文件（内容过大无法写入 unattend 命令行时落盘到目标系统）。</summary>
/// <param name="FileName">文件名（仅文件名，不含目录）。</param>
/// <param name="Content">脚本全文。</param>
public sealed record FirstLogonScriptFile(string FileName, string Content);

/// <summary>unattend 生成结果：文档与外置首登脚本文件。</summary>
/// <param name="Document">unattend 文档。</param>
/// <param name="Scripts">需要随部署写入目标系统的脚本文件。</param>
public sealed record UnattendBuildResult(XDocument Document, IReadOnlyList<FirstLogonScriptFile> Scripts);

/// <summary>P3 阶段收集的全部 unattend 输入。</summary>
public sealed class WizardConfiguration
{
    /// <summary>账户。</summary>
    public AccountConfig Account { get; } = new();

    /// <summary>计算机名。</summary>
    public DeviceNameConfig DeviceName { get; } = new();

    /// <summary>加域。</summary>
    public DomainJoinConfig DomainJoin { get; } = new();

    /// <summary>网络。</summary>
    public NetworkConfig Network { get; } = new();
}
