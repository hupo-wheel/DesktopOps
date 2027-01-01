namespace DesktopOps.Core.Drivers;

/// <summary>驱动包来源。</summary>
public enum DriverPackageSource
{
    /// <summary>从当前系统备份的驱动。</summary>
    Backup,

    /// <summary>新系统镜像自带驱动。</summary>
    ImageInbox,

    /// <summary>Windows Update / 官方更新获取的驱动。</summary>
    WindowsUpdate
}

/// <summary>驱动版本信息。</summary>
/// <param name="Version">驱动版本号文本。</param>
/// <param name="DriverDate">驱动日期文本。</param>
public sealed record DriverVersionInfo(string? Version, string? DriverDate);

/// <summary>备份前采集到的设备驱动信息。</summary>
public sealed record DriverDeviceInfo(
    string DeviceName,
    string DeviceId,
    string InfName,
    string Provider,
    string ClassName,
    string DriverVersion,
    string DriverDate,
    bool IsSigned)
{
    /// <summary>驱动发布名（oemXX.inf）；非驱动存储发布包时为空。</summary>
    public bool IsThirdPartyPublishedInf
        => InfName.StartsWith("oem", StringComparison.OrdinalIgnoreCase)
            && InfName.EndsWith(".inf", StringComparison.OrdinalIgnoreCase);
}

/// <summary>导出的驱动包记录。</summary>
public sealed record DriverPackageRecord(
    string PublishedName,
    string InfName,
    string Provider,
    string ClassName,
    string DriverVersion,
    string DriverDate,
    IReadOnlyList<string> HardwareIds,
    IReadOnlyList<string> DeviceNames,
    string ExportDirectory,
    DriverPackageSource Source = DriverPackageSource.Backup);

/// <summary>驱动备份清单。</summary>
public sealed record DriverBackupManifest(
    int SchemaVersion,
    string Kind,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<DriverPackageRecord> Packages,
    IReadOnlyList<DriverExcludedRecord> Excluded,
    bool Partial = false,
    IReadOnlyList<string>? Errors = null);

/// <summary>被排除的驱动记录。</summary>
public sealed record DriverExcludedRecord(string InfName, string Provider, string DeviceName, string Reason);

/// <summary>驱动备份结果。</summary>
public sealed record DriverBackupResult(
    string DestinationDirectory,
    IReadOnlyList<DriverPackageRecord> Packages,
    IReadOnlyList<DriverExcludedRecord> Excluded,
    IReadOnlyList<string> Errors,
    bool DryRun)
{
    /// <summary>是否已完成（dry-run 视为成功规划）。</summary>
    public bool Succeeded => Errors.Count == 0;
}

/// <summary>驱动备份请求。</summary>
public sealed record DriverBackupRequest(
    string DestinationDirectory,
    bool DryRun = false,
    bool IncludeUnsigned = false);

/// <summary>驱动来源候选（用于版本选择）。</summary>
public sealed record DriverCandidate(
    DriverPackageSource Source,
    string InfName,
    string Provider,
    string Version,
    string DriverDate,
    IReadOnlyList<string> HardwareIds,
    bool IsSigned,
    string? Architecture = null,
    string? LocalDirectory = null,
    string? DriverClass = null);

/// <summary>驱动选择结果。</summary>
public sealed record DriverSelectionDecision(
    string HardwareId,
    DriverPackageSource SelectedSource,
    string InfName,
    string Version,
    string Reason,
    IReadOnlyList<DriverCandidate> Rejected);

/// <summary>驱动选择请求。</summary>
public sealed record DriverSelectionRequest(
    IReadOnlyList<DriverCandidate> BackupCandidates,
    IReadOnlyList<DriverCandidate> NewerCandidates,
    string? TargetArchitecture = null);

/// <summary>虚拟机探测结果。</summary>
public sealed record VirtualMachineInfo(
    bool IsVirtualMachine,
    string? Platform,
    string Evidence)
{
    /// <summary>非虚拟机结果。</summary>
    public static VirtualMachineInfo Physical(string evidence = "未命中任何虚拟化特征")
        => new(false, null, evidence);
}

/// <summary>虚拟机厂商识别规则。</summary>
public sealed record VirtualMachinePattern(string Platform, IReadOnlyList<string> Keywords);

/// <summary>虚拟机探测原始事实。</summary>
public sealed record VirtualizationFacts(
    string Manufacturer,
    string Model,
    string BiosVendor,
    string BiosVersion,
    bool HypervisorPresent);

/// <summary>存储控制器类型。</summary>
public enum StorageControllerKind
{
    /// <summary>未识别。</summary>
    Unknown,

    /// <summary>普通 SATA/AHCI。</summary>
    Ahci,

    /// <summary>NVMe。</summary>
    Nvme,

    /// <summary>Intel VMD。</summary>
    IntelVmd,

    /// <summary>AMD RAID。</summary>
    AmdRaid
}

/// <summary>存储控制器证据。</summary>
public sealed record StorageControllerEvidence(
    string InstanceId,
    string FriendlyName,
    string ClassName,
    string ServiceName);

/// <summary>存储控制器匹配规则。</summary>
public sealed record StorageControllerRule(
    string Id,
    StorageControllerKind Kind,
    string? VendorToken,
    IReadOnlyList<string> NameContains,
    IReadOnlyList<string> ServiceContains,
    IReadOnlyList<string>? PackageContains = null);

/// <summary>存储控制器探测结果。</summary>
public sealed record StorageControllerInfo(
    StorageControllerKind Kind,
    string EvidenceDeviceId,
    string EvidenceName,
    bool RequiresDriverInjection)
{
    /// <summary>本次分类命中的控制器实例 ID 列表（用于 VEN+DEV 精确匹配阵列驱动，避免误纳声卡/网卡/蓝牙）。</summary>
    public IReadOnlyList<string> MatchedInstanceIds { get; init; } = [];
}

/// <summary>Windows Update 驱动更新屏蔽规则。</summary>
public sealed record WindowsUpdateDriverBlockRule(
    string Id,
    string Reason,
    IReadOnlyList<string> DriverClasses,
    IReadOnlyList<string> VendorContains,
    IReadOnlyList<string> HardwareIdContains)
{
    /// <summary>显卡保护厂商标识（amd / nvidia；可空表示纯过滤器规则）。</summary>
    public string? Vendor { get; init; }

    /// <summary>当优化开关「更新时不带驱动程序」已勾选时跳过隐藏（避免与全局排除冲突）。</summary>
    public bool RespectOptimizationSwitch { get; init; } = true;

    /// <summary>是否允许全局注册表 ExcludeWUDriversInQualityUpdate 兜底（默认 false，不默认启用）。</summary>
    public bool AllowGlobalFallback { get; init; }
}

/// <summary>驱动流程短路的虚拟机判定结果。</summary>
public sealed record DriverPipelineGate(
    bool SkipAllDrivers,
    string Reason,
    VirtualMachineInfo VirtualMachine);

/// <summary>虚拟机环境驱动短路判定。</summary>
public static class DriverPipelineGuard
{
    /// <summary>评估是否跳过全部驱动步骤。</summary>
    /// <param name="virtualMachine">虚拟机探测结果。</param>
    /// <returns>短路判定。</returns>
    public static DriverPipelineGate Evaluate(VirtualMachineInfo virtualMachine)
    {
        ArgumentNullException.ThrowIfNull(virtualMachine);
        return virtualMachine.IsVirtualMachine
            ? new DriverPipelineGate(
                true,
                "检测到虚拟机环境（" + (virtualMachine.Platform ?? "Unknown") + "），跳过全部驱动相关步骤",
                virtualMachine)
            : new DriverPipelineGate(false, "物理机环境：执行驱动备份与注入", virtualMachine);
    }
}
