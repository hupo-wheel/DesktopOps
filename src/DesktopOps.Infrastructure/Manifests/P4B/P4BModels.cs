namespace DesktopOps.Infrastructure.Manifests.P4B;

/// <summary>P4-B 清单加载失败（fail-closed）。</summary>
public sealed class P4BManifestException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="file">清单文件。</param>
    /// <param name="message">错误说明。</param>
    public P4BManifestException(string file, string message)
        : base(file + "：" + message)
    {
        ManifestFile = file;
    }

    /// <summary>清单文件。</summary>
    public string ManifestFile { get; }
}

/// <summary>全部 P4-B 清单（已校验并解析资产）。</summary>
public sealed class P4BManifestSet
{
    /// <summary>清单根目录。</summary>
    public required string RootDirectory { get; init; }

    /// <summary>配置文件集合。</summary>
    public required P4BProfileSet Profiles { get; init; }

    /// <summary>安全基线。</summary>
    public required SecurityBaselineManifest SecurityBaseline { get; init; }

    /// <summary>区域与语言。</summary>
    public required RegionManifest Region { get; init; }

    /// <summary>时区。</summary>
    public required TimeManifest Time { get; init; }

    /// <summary>时间同步。</summary>
    public required W32TimeManifest W32Time { get; init; }

    /// <summary>隐私与遥测。</summary>
    public required PrivacyManifest Privacy { get; init; }

    /// <summary>外壳布局（含已加载资产）。</summary>
    public required ShellLayoutManifest ShellLayout { get; init; }

    /// <summary>默认应用（含已加载资产）。</summary>
    public required DefaultAppsManifest DefaultApps { get; init; }

    /// <summary>电源。</summary>
    public required PowerManifest Power { get; init; }

    /// <summary>Windows Update。</summary>
    public required WindowsUpdateManifest WindowsUpdate { get; init; }

    /// <summary>可选功能。</summary>
    public required FeaturesManifest Features { get; init; }

    /// <summary>软件安装。</summary>
    public required SoftwareManifest Software { get; init; }

    /// <summary>驱动安装。</summary>
    public required DriversManifest Drivers { get; init; }

    /// <summary>OEM 预装。</summary>
    public required OemManifest Oem { get; init; }
}

/// <summary>清单元数据。</summary>
public sealed class P4BMetadata
{
    /// <summary>标识。</summary>
    public string? Id { get; set; }

    /// <summary>显示名。</summary>
    public string? DisplayName { get; set; }

    /// <summary>说明。</summary>
    public string? Description { get; set; }

    /// <summary>红线能力：真实执行需批准。</summary>
    public bool? RequiresApproval { get; set; }

    /// <summary>可能需要重启。</summary>
    public bool? RebootMayBeRequired { get; set; }
}

/// <summary>配置文件集合。</summary>
public sealed class P4BProfileSet
{
    /// <summary>架构版本。</summary>
    public int? SchemaVersion { get; set; }

    /// <summary>kind。</summary>
    public string? Kind { get; set; }

    /// <summary>配置列表。</summary>
    public List<P4BProfile> Profiles { get; set; } = [];
}

/// <summary>单个配置。</summary>
public sealed class P4BProfile
{
    /// <summary>标识。</summary>
    public string? Id { get; set; }

    /// <summary>显示名。</summary>
    public string? DisplayName { get; set; }

    /// <summary>说明。</summary>
    public string? Description { get; set; }

    /// <summary>步骤标识（含 B80-software 展开标记）。</summary>
    public List<string> Steps { get; set; } = [];
}

/// <summary>安全基线清单。</summary>
public sealed class SecurityBaselineManifest
{
    /// <summary>架构版本。</summary>
    public int? SchemaVersion { get; set; }

    /// <summary>kind。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4BMetadata? Metadata { get; set; }

    /// <summary>账户策略。</summary>
    public SystemAccessSection? SystemAccess { get; set; }

    /// <summary>审核策略。</summary>
    public AuditSection? Audit { get; set; }

    /// <summary>安全选项注册表值（secedit INF 格式）。</summary>
    public List<SecurityRegistryItem> RegistryValues { get; set; } = [];

    /// <summary>用户权限分配。</summary>
    public List<PrivilegeRightItem> PrivilegeRights { get; set; } = [];

    /// <summary>服务启动类型。</summary>
    public List<SecServiceItem> Services { get; set; } = [];
}

/// <summary>secedit 账户策略节。</summary>
public sealed class SystemAccessSection
{
    /// <summary>最小密码长度。</summary>
    public int? MinimumPasswordLength { get; set; }

    /// <summary>密码复杂性。</summary>
    public bool? PasswordComplexity { get; set; }

    /// <summary>密码最长使用期限（天）。</summary>
    public int? MaximumPasswordAge { get; set; }

    /// <summary>锁定阈值。</summary>
    public int? LockoutBadCount { get; set; }

    /// <summary>锁定时间（分钟）。</summary>
    public int? LockoutDuration { get; set; }

    /// <summary>计数器重置时间（分钟）。</summary>
    public int? ResetLockoutCount { get; set; }
}

/// <summary>secedit 审核策略节。</summary>
public sealed class AuditSection
{
    /// <summary>登录审核。</summary>
    public string? Logon { get; set; }

    /// <summary>账户登录审核。</summary>
    public string? AccountLogon { get; set; }
}

/// <summary>secedit 注册表值项。</summary>
public sealed class SecurityRegistryItem
{
    /// <summary>标识。</summary>
    public string? Id { get; set; }

    /// <summary>INF 全路径（MACHINE\...）。</summary>
    public string? Path { get; set; }

    /// <summary>secedit 类型码（1=REG_SZ ... 4=REG_DWORD ...）。</summary>
    public int? Type { get; set; }

    /// <summary>值。</summary>
    public string? Value { get; set; }
}

/// <summary>secedit 用户权限项。</summary>
public sealed class PrivilegeRightItem
{
    /// <summary>标识。</summary>
    public string? Id { get; set; }

    /// <summary>权限名（Se...）。</summary>
    public string? Name { get; set; }

    /// <summary>成员（可为空）。</summary>
    public List<string> Members { get; set; } = [];
}

/// <summary>secedit 服务项。</summary>
public sealed class SecServiceItem
{
    /// <summary>标识。</summary>
    public string? Id { get; set; }

    /// <summary>服务名。</summary>
    public string? Name { get; set; }

    /// <summary>启动类型。</summary>
    public string? Startup { get; set; }
}

/// <summary>区域与语言清单。</summary>
public sealed class RegionManifest
{
    /// <summary>架构版本。</summary>
    public int? SchemaVersion { get; set; }

    /// <summary>kind。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4BMetadata? Metadata { get; set; }

    /// <summary>系统区域。</summary>
    public string? SystemLocale { get; set; }

    /// <summary>UI 语言覆盖。</summary>
    public string? UiLanguageOverride { get; set; }

    /// <summary>归属地 GeoID。</summary>
    public int? HomeLocation { get; set; }

    /// <summary>用户语言列表。</summary>
    public List<string> UserLanguages { get; set; } = [];
}

/// <summary>时区清单。</summary>
public sealed class TimeManifest
{
    /// <summary>架构版本。</summary>
    public int? SchemaVersion { get; set; }

    /// <summary>kind。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4BMetadata? Metadata { get; set; }

    /// <summary>时区 ID。</summary>
    public string? Timezone { get; set; }
}

/// <summary>时间同步清单。</summary>
public sealed class W32TimeManifest
{
    /// <summary>架构版本。</summary>
    public int? SchemaVersion { get; set; }

    /// <summary>kind。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4BMetadata? Metadata { get; set; }

    /// <summary>服务启动类型。</summary>
    public string? ServiceStartup { get; set; }

    /// <summary>NTP 配置。</summary>
    public NtpSection? Ntp { get; set; }
}

/// <summary>NTP 配置节。</summary>
public sealed class NtpSection
{
    /// <summary>是否启用 NTP 客户端。</summary>
    public bool? Enabled { get; set; }

    /// <summary>NTP 对端；为空表示域层次。</summary>
    public List<string> Peers { get; set; } = [];
}

/// <summary>隐私与遥测清单。</summary>
public sealed class PrivacyManifest
{
    /// <summary>架构版本。</summary>
    public int? SchemaVersion { get; set; }

    /// <summary>kind。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4BMetadata? Metadata { get; set; }

    /// <summary>注册表策略项。</summary>
    public List<PolicyRegistryItem> RegistryValues { get; set; } = [];

    /// <summary>服务项。</summary>
    public List<PolicyServiceItem> Services { get; set; } = [];
}

/// <summary>注册表策略项。</summary>
public sealed class PolicyRegistryItem
{
    /// <summary>标识。</summary>
    public string? Id { get; set; }

    /// <summary>hive。</summary>
    public string? Hive { get; set; }

    /// <summary>键路径。</summary>
    public string? Key { get; set; }

    /// <summary>值名。</summary>
    public string? Name { get; set; }

    /// <summary>类型。</summary>
    public string? Type { get; set; }

    /// <summary>值。</summary>
    public string? Value { get; set; }

    /// <summary>风险级别。</summary>
    public string? Risk { get; set; }

    /// <summary>说明。</summary>
    public string? Description { get; set; }
}

/// <summary>服务策略项。</summary>
public sealed class PolicyServiceItem
{
    /// <summary>标识。</summary>
    public string? Id { get; set; }

    /// <summary>服务名。</summary>
    public string? Name { get; set; }

    /// <summary>启动类型。</summary>
    public string? Startup { get; set; }

    /// <summary>风险级别。</summary>
    public string? Risk { get; set; }

    /// <summary>说明。</summary>
    public string? Description { get; set; }
}

/// <summary>外壳布局清单。</summary>
public sealed class ShellLayoutManifest
{
    /// <summary>架构版本。</summary>
    public int? SchemaVersion { get; set; }

    /// <summary>kind。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4BMetadata? Metadata { get; set; }

    /// <summary>开始布局。</summary>
    public StartLayoutSection? StartLayout { get; set; }

    /// <summary>任务栏布局。</summary>
    public TaskbarLayoutSection? TaskbarLayout { get; set; }

    /// <summary>Win10 XML 资产（已解析）。</summary>
    public P4BAsset? Win10XmlAsset { get; set; }

    /// <summary>Win11 JSON 资产（已解析，可空）。</summary>
    public P4BAsset? Win11JsonAsset { get; set; }
}

/// <summary>开始布局节。</summary>
public sealed class StartLayoutSection
{
    /// <summary>Win10 XML 相对路径。</summary>
    public string? Win10Xml { get; set; }

    /// <summary>Win11 JSON 相对路径。</summary>
    public string? Win11Json { get; set; }

    /// <summary>是否应用到新用户。</summary>
    public bool? ApplyToNewProfiles { get; set; }

    /// <summary>立即应用的用户（仅支持远程会话用户）。</summary>
    public List<string> Users { get; set; } = [];
}

/// <summary>任务栏布局节。</summary>
public sealed class TaskbarLayoutSection
{
    /// <summary>Win10 XML 相对路径。</summary>
    public string? Win10Xml { get; set; }
}

/// <summary>默认应用清单。</summary>
public sealed class DefaultAppsManifest
{
    /// <summary>架构版本。</summary>
    public int? SchemaVersion { get; set; }

    /// <summary>kind。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4BMetadata? Metadata { get; set; }

    /// <summary>关联 XML 相对路径。</summary>
    public string? XmlFile { get; set; }

    /// <summary>作用域。</summary>
    public string? Scope { get; set; }

    /// <summary>已解析资产。</summary>
    public P4BAsset? XmlAsset { get; set; }
}

/// <summary>电源清单。</summary>
public sealed class PowerManifest
{
    /// <summary>架构版本。</summary>
    public int? SchemaVersion { get; set; }

    /// <summary>kind。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4BMetadata? Metadata { get; set; }

    /// <summary>电源方案。</summary>
    public string? Scheme { get; set; }

    /// <summary>休眠开关（on/off/keep）。</summary>
    public string? Hibernate { get; set; }

    /// <summary>电源超时项。</summary>
    public List<PowerTimeoutItem> Timeouts { get; set; } = [];
}

/// <summary>电源超时项。</summary>
public sealed class PowerTimeoutItem
{
    /// <summary>设置标识（standby-ac 等）。</summary>
    public string? Setting { get; set; }

    /// <summary>秒数。</summary>
    public int? Seconds { get; set; }
}

/// <summary>Windows Update 清单。</summary>
public sealed class WindowsUpdateManifest
{
    /// <summary>架构版本。</summary>
    public int? SchemaVersion { get; set; }

    /// <summary>kind。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4BMetadata? Metadata { get; set; }

    /// <summary>注册表策略。</summary>
    public List<PolicyRegistryItem> Policies { get; set; } = [];

    /// <summary>服务策略。</summary>
    public List<PolicyServiceItem> Services { get; set; } = [];

    /// <summary>扫描安装配置。</summary>
    public WuScanInstallSection? ScanInstall { get; set; }
}

/// <summary>WU 扫描安装节。</summary>
public sealed class WuScanInstallSection
{
    /// <summary>模式：disabled/check/download/install。</summary>
    public string? Mode { get; set; }

    /// <summary>是否批准真实安装。</summary>
    public bool? Approved { get; set; }

    /// <summary>最长分钟数。</summary>
    public int? MaxMinutes { get; set; }
}

/// <summary>可选功能清单。</summary>
public sealed class FeaturesManifest
{
    /// <summary>架构版本。</summary>
    public int? SchemaVersion { get; set; }

    /// <summary>kind。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4BMetadata? Metadata { get; set; }

    /// <summary>功能项。</summary>
    public List<FeatureItem> Features { get; set; } = [];
}

/// <summary>可选功能项。</summary>
public sealed class FeatureItem
{
    /// <summary>功能名。</summary>
    public string? Name { get; set; }

    /// <summary>目标状态。</summary>
    public string? State { get; set; }

    /// <summary>是否批准。</summary>
    public bool? Approved { get; set; }
}

/// <summary>软件安装清单。</summary>
public sealed class SoftwareManifest
{
    /// <summary>架构版本。</summary>
    public int? SchemaVersion { get; set; }

    /// <summary>kind。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4BMetadata? Metadata { get; set; }

    /// <summary>安装包列表。</summary>
    public List<SoftwarePackage> Packages { get; set; } = [];
}

/// <summary>软件安装包。</summary>
public sealed class SoftwarePackage
{
    /// <summary>标识。</summary>
    public string? Id { get; set; }

    /// <summary>是否启用。</summary>
    public bool? Enabled { get; set; }

    /// <summary>显示名。</summary>
    public string? DisplayName { get; set; }

    /// <summary>来源。</summary>
    public PackageSource? Source { get; set; }

    /// <summary>SHA256。</summary>
    public string? Sha256 { get; set; }

    /// <summary>安装器。</summary>
    public PackageInstaller? Installer { get; set; }

    /// <summary>装后验证。</summary>
    public PackageVerify? Verify { get; set; }

    /// <summary>卸载规格。</summary>
    public PackageUninstall? Uninstall { get; set; }

    /// <summary>失败后是否继续。</summary>
    public bool? ContinueOnError { get; set; }

    /// <summary>依赖包。</summary>
    public List<string> DependsOn { get; set; } = [];

    /// <summary>是否批准。</summary>
    public bool? Approved { get; set; }
}

/// <summary>包来源。</summary>
public sealed class PackageSource
{
    /// <summary>类型：local/smb/http。</summary>
    public string? Type { get; set; }

    /// <summary>本地/SMB 路径。</summary>
    public string? Path { get; set; }

    /// <summary>HTTP 地址。</summary>
    public string? Url { get; set; }

    /// <summary>目标机 DPAPI 凭据条目名（SMB）。</summary>
    public string? CredentialName { get; set; }
}

/// <summary>安装器规格。</summary>
public sealed class PackageInstaller
{
    /// <summary>msi/exe。</summary>
    public string? Kind { get; set; }

    /// <summary>静默参数。</summary>
    public string? SilentArgs { get; set; }

    /// <summary>成功退出码。</summary>
    public List<int> SuccessExitCodes { get; set; } = [];

    /// <summary>超时（分钟）。</summary>
    public int? TimeoutMinutes { get; set; }
}

/// <summary>装后验证规格。</summary>
public sealed class PackageVerify
{
    /// <summary>验证类型。</summary>
    public string? Kind { get; set; }

    /// <summary>文件路径。</summary>
    public string? Path { get; set; }

    /// <summary>最低版本。</summary>
    public string? MinVersion { get; set; }

    /// <summary>MSI 产品码/注册表值/服务名。</summary>
    public string? Value { get; set; }

    /// <summary>注册表 hive。</summary>
    public string? Hive { get; set; }

    /// <summary>注册表键。</summary>
    public string? Key { get; set; }

    /// <summary>注册表值名。</summary>
    public string? Name { get; set; }

    /// <summary>期望值。</summary>
    public string? Expected { get; set; }
}

/// <summary>卸载规格。</summary>
public sealed class PackageUninstall
{
    /// <summary>卸载参数。</summary>
    public string? Args { get; set; }
}

/// <summary>驱动清单。</summary>
public sealed class DriversManifest
{
    /// <summary>架构版本。</summary>
    public int? SchemaVersion { get; set; }

    /// <summary>kind。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4BMetadata? Metadata { get; set; }

    /// <summary>在线驱动项。</summary>
    public List<OnlineDriverItem> Online { get; set; } = [];

    /// <summary>离线注入节。</summary>
    public OfflineDriverSection? Offline { get; set; }
}

/// <summary>在线驱动项。</summary>
public sealed class OnlineDriverItem
{
    /// <summary>标识。</summary>
    public string? Id { get; set; }

    /// <summary>是否启用。</summary>
    public bool? Enabled { get; set; }

    /// <summary>INF 路径（目标机）。</summary>
    public string? InfPath { get; set; }

    /// <summary>SHA256（可空）。</summary>
    public string? Sha256 { get; set; }

    /// <summary>匹配条件。</summary>
    public DriverMatch? Match { get; set; }

    /// <summary>是否批准。</summary>
    public bool? Approved { get; set; }
}

/// <summary>驱动匹配条件。</summary>
public sealed class DriverMatch
{
    /// <summary>硬件 ID。</summary>
    public string? HardwareId { get; set; }
}

/// <summary>离线驱动节。</summary>
public sealed class OfflineDriverSection
{
    /// <summary>离线 Windows 目录（目标机）。</summary>
    public string? ImagePath { get; set; }

    /// <summary>驱动项。</summary>
    public List<OfflineDriverItem> Drivers { get; set; } = [];
}

/// <summary>离线驱动项。</summary>
public sealed class OfflineDriverItem
{
    /// <summary>标识。</summary>
    public string? Id { get; set; }

    /// <summary>是否启用。</summary>
    public bool? Enabled { get; set; }

    /// <summary>INF 路径（目标机）。</summary>
    public string? InfPath { get; set; }

    /// <summary>SHA256（可空）。</summary>
    public string? Sha256 { get; set; }

    /// <summary>是否批准。</summary>
    public bool? Approved { get; set; }
}

/// <summary>OEM 清单。</summary>
public sealed class OemManifest
{
    /// <summary>架构版本。</summary>
    public int? SchemaVersion { get; set; }

    /// <summary>kind。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4BMetadata? Metadata { get; set; }

    /// <summary>检测规则。</summary>
    public OemDetection? Detection { get; set; }

    /// <summary>卸载规则。</summary>
    public OemUninstall? Uninstall { get; set; }
}

/// <summary>OEM 检测规则。</summary>
public sealed class OemDetection
{
    /// <summary>厂商匹配模式。</summary>
    public List<string> VendorPatterns { get; set; } = [];

    /// <summary>卸载注册表根。</summary>
    public List<string> UninstallRoots { get; set; } = [];
}

/// <summary>OEM 卸载规则。</summary>
public sealed class OemUninstall
{
    /// <summary>白名单。</summary>
    public List<OemAllowItem> Allowlist { get; set; } = [];

    /// <summary>受保护项。</summary>
    public List<string> Protected { get; set; } = [];
}

/// <summary>OEM 白名单项。</summary>
public sealed class OemAllowItem
{
    /// <summary>精确显示名。</summary>
    public string? DisplayName { get; set; }

    /// <summary>匹配方式。</summary>
    public string? Match { get; set; }

    /// <summary>静默参数（来自清单）。</summary>
    public string? SilentArgs { get; set; }

    /// <summary>卸载后验证消失。</summary>
    public bool? VerifyGone { get; set; }

    /// <summary>是否批准。</summary>
    public bool? Approved { get; set; }
}

/// <summary>已解析资产。</summary>
/// <param name="RelativePath">相对路径。</param>
/// <param name="ContentBase64">内容（Base64）。</param>
/// <param name="Sha256">内容 SHA256（十六进制小写）。</param>
public sealed record P4BAsset(string RelativePath, string ContentBase64, string Sha256);
