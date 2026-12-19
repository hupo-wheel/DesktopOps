using DesktopOps.Infrastructure.Deployment;

namespace DesktopOps.Infrastructure.Pe.Injection;

/// <summary>注入执行状态。</summary>
public enum InjectStatus
{
    /// <summary>同指纹复用既有产物，未重新注入。</summary>
    Reused,

    /// <summary>已注入（或 dry-run 计划就绪但未产出）。</summary>
    Injected,

    /// <summary>校验或前置条件阻断。</summary>
    Blocked,

    /// <summary>注入失败。</summary>
    Failed
}

/// <summary>FirPE 载体来源。</summary>
/// <param name="Kind">来源类型。</param>
/// <param name="Path">目录或 ISO 路径。</param>
public sealed record FirpeCarrierSource(FirpeCarrierKind Kind, string Path);

/// <summary>载体探测结果。</summary>
/// <param name="Usable">结构校验是否通过。</param>
/// <param name="Errors">错误列表。</param>
/// <param name="SourceFingerprint">源结构指纹（可用时非空）。</param>
public sealed record CarrierProbeResult(
    bool Usable,
    IReadOnlyList<string> Errors,
    string? SourceFingerprint);

/// <summary>注入请求。</summary>
/// <param name="Source">载体来源。</param>
/// <param name="PayloadDirectory">DesktopOps 载荷目录（可选；为空时仅注入钩子，探针模式）。</param>
/// <param name="ManifestDirectory">PE 清单目录（manifests/pe，内含 firpe.yaml）。</param>
/// <param name="OutputDirectory">注入产物目录。</param>
/// <param name="ReuseIfValid">同指纹直接复用。</param>
/// <param name="DryRun">仅探测/校验/指纹，不注入不写盘。</param>
public sealed record InjectRequest(
    FirpeCarrierSource Source,
    string? PayloadDirectory,
    string ManifestDirectory,
    string OutputDirectory,
    bool ReuseIfValid,
    bool DryRun);

/// <summary>注入进度。</summary>
/// <param name="Stage">阶段（probe / extract / inject / commit）。</param>
/// <param name="Detail">阶段说明。</param>
/// <param name="Fraction">可选进度 0..1。</param>
public sealed record InjectProgress(string Stage, string? Detail, double? Fraction);

/// <summary>注入结果。</summary>
/// <param name="Status">状态。</param>
/// <param name="WimPath">注入后 WIM 路径（未产出时为 null）。</param>
/// <param name="SdiPath">BOOT.SDI 路径（未产出时为 null）。</param>
/// <param name="Fingerprint">注入指纹。</param>
/// <param name="ManifestFile">inject.manifest.json 路径（未写时为 null）。</param>
/// <param name="ReportFile">report.json 路径（未写时为 null）。</param>
/// <param name="Errors">错误列表；为空表示成功。</param>
public sealed record InjectOutcome(
    InjectStatus Status,
    string? WimPath,
    string? SdiPath,
    string Fingerprint,
    string? ManifestFile,
    string? ReportFile,
    IReadOnlyList<string> Errors);

/// <summary>注入清单（inject.manifest.json）：记录源身份、指纹与产物，供复用与回滚。</summary>
public sealed record InjectManifest
{
    /// <summary>清单结构版本。</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>清单类型标识。</summary>
    public string Kind { get; init; } = ManifestKind;

    /// <summary>构建编号。</summary>
    public string PlanId { get; init; } = string.Empty;

    /// <summary>生成时间（UTC）。</summary>
    public DateTimeOffset GeneratedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>provider 标识。</summary>
    public string ProviderId { get; init; } = string.Empty;

    /// <summary>载体来源类型。</summary>
    public FirpeCarrierKind SourceKind { get; init; }

    /// <summary>载体来源路径。</summary>
    public string SourcePath { get; init; } = string.Empty;

    /// <summary>源结构指纹。</summary>
    public string SourceFingerprint { get; init; } = string.Empty;

    /// <summary>注入内容指纹。</summary>
    public string InjectFingerprint { get; init; } = string.Empty;

    /// <summary>输出 WIM 路径。</summary>
    public string OutputWimPath { get; init; } = string.Empty;

    /// <summary>输出 BOOT.SDI 路径。</summary>
    public string OutputSdiPath { get; init; } = string.Empty;

    /// <summary>输出 WIM SHA256。</summary>
    public string? WimSha256 { get; init; }

    /// <summary>输出 WIM 字节数。</summary>
    public long WimBytes { get; init; }

    /// <summary>钩子阶段。</summary>
    public string HookStage { get; init; } = string.Empty;

    /// <summary>已注入文件清单。</summary>
    public IReadOnlyList<InjectFileRecord> InjectedFiles { get; init; } = [];

    /// <summary>清单类型标识。</summary>
    public const string ManifestKind = "desktopops.pe-inject";
}

/// <summary>已注入文件记录。</summary>
/// <param name="TargetPath">PE 内目标路径（\ 分隔）。</param>
/// <param name="SizeBytes">文件字节数。</param>
/// <param name="Sha256">文件 SHA256（载荷目录为聚合树哈希）。</param>
public sealed record InjectFileRecord(string TargetPath, long SizeBytes, string Sha256);
