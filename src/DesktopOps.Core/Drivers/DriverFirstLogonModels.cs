using System.Text.Json.Serialization;

namespace DesktopOps.Core.Drivers;

/// <summary>首登延后驱动的分层类型（决定进入 Phase 1 还是 Phase 2）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DriverFirstLogonKind
{
    /// <summary>声卡功能驱动本体（Phase 1 安装）。</summary>
    AudioFunction,

    /// <summary>音效伴侣/组件（Phase 2 安装）。</summary>
    AudioCompanion,

    /// <summary>其他需延后的驱动（Phase 2 安装）。</summary>
    OtherDeferred
}

/// <summary>
/// 跨盘符漂移的路径定位信息：记录旧系统侧字面路径 + 所在卷序列号（8 位十六进制）+ 卷内相对路径；
/// 首登时优先按卷序列号在新系统重新解析盘符，避免依赖旧系统盘符。
/// </summary>
/// <param name="LiteralPath">旧系统侧字面路径（优先命中时直接使用）。</param>
/// <param name="VolumeSerial">卷序列号（GetVolumeInformation，8 位十六进制；未知为 null）。</param>
/// <param name="RelativePath">卷内相对路径（不含盘符，如 DesktopOpsDrivers\oem1；未知为 null）。</param>
public sealed record PathLocator(
    string LiteralPath,
    string? VolumeSerial,
    string? RelativePath);

/// <summary>首登延后安装的驱动目录项。</summary>
public sealed record DeferredDriverDirectory(
    string Directory,
    DriverFirstLogonKind Kind,
    IReadOnlyList<string> InfNames,
    string Reason)
{
    /// <summary>卷级定位信息（可选；旧计划为 null，写入计划时省略以保持历史哈希兼容）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PathLocator? Locator { get; init; }
}

/// <summary>deploy-plan.json 中驱动首登延后节点。</summary>
public sealed record DeploymentDriverFirstLogon(
    IReadOnlyList<DeferredDriverDirectory> DriverDirsFirstLogon,
    GpuProtectionPlan? GpuProtection)
{
    /// <summary>driver-decision-report.json 的卷级定位信息（首登回写运行时 gpuProtection 结果用）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PathLocator? DecisionReportLocator { get; init; }
}
