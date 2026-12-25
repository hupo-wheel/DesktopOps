using System.Text.Json.Serialization;

namespace DesktopOps.Core.Drivers;

/// <summary>驱动最终处理动作。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DriverDecisionAction
{
    /// <summary>使用备份驱动（默认兜底）。</summary>
    UseBackup,

    /// <summary>使用已下载并校验的驱动（注入 D09b）。</summary>
    UseDownloaded,

    /// <summary>延后到新系统首次登录安装。</summary>
    DeferredFirstLogon,

    /// <summary>跳过（如虚拟机短路或无备份可复用）。</summary>
    Skip
}

/// <summary>延后安装原因。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DriverDeferReason
{
    /// <summary>命中音效伴侣组件规则。</summary>
    AudioCompanion,

    /// <summary>同时承载功能驱动与音效组件或归属不明（保守默认）。</summary>
    AudioMixedOrUnknown
}

/// <summary>单条驱动的决策报告项（driver-decision-report.json schemaVersion=2）。</summary>
public sealed record DriverDecisionItem(
    string InfName,
    string HardwareId,
    string Provider,
    string BackupVersion,
    string? BackupReleaseDate,
    string? RemoteLatestVersion,
    string? RemoteSource,
    string? RemoteReleaseDate,
    string? DownloadUrlSha256OfManifestEntry,
    string? Sha256,
    long? SizeBytes,
    DriverDecisionAction Action,
    DriverDeferReason? DeferReason,
    string? ErrorCode,
    string InjectionStage,
    string Reason);

/// <summary>
/// 首登实际运行显卡保护后写回 driver-decision-report.json 的运行时结果
/// （对应 gpu-protection-result.json；由首登脚本合并进决策报告，与静态计划同处一份报告）。
/// </summary>
public sealed record GpuProtectionRuntimeResult(
    bool InstallVerified,
    string InstalledVersion,
    int HiddenUpdateCount,
    IReadOnlyList<string> HiddenUpdateIds,
    string FallbackUsed,
    string CompanionApp,
    string? SkippedReason,
    DateTimeOffset? AppliedAtUtc,
    string? Source);

/// <summary>驱动决策报告（v2；旧 v1 为裸数组，读取器兼容）。</summary>
public sealed record DriverDecisionReport(
    int SchemaVersion,
    DateTimeOffset GeneratedAtUtc,
    bool VirtualMachine,
    bool OfflineMode,
    bool AllowVendorDriverDownload,
    IReadOnlyList<DriverDecisionItem> Items,
    GpuProtectionPlan? GpuProtection,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GpuProtectionRuntimeResult? GpuProtectionRuntime = null)
{
    /// <summary>当前报告结构版本。</summary>
    public const int CurrentSchemaVersion = 2;
}
