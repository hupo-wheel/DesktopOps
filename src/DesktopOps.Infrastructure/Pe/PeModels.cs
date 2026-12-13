namespace DesktopOps.Infrastructure.Pe;

/// <summary>PE 源清单（manifests/pe/*.yaml）。</summary>
public sealed class PeManifest
{
    /// <summary>清单结构版本，必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型，必须为 pe.source。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public PeManifestMetadata? Metadata { get; set; }

    /// <summary>PE 源结构定义。</summary>
    public PeSourceSpec? Source { get; set; }

    /// <summary>注入定义。</summary>
    public PeInjectionSpec? Injection { get; set; }
}

/// <summary>清单元数据。</summary>
public sealed class PeManifestMetadata
{
    /// <summary>provider 标识（小写字母、数字、短横线）。</summary>
    public string? Id { get; set; }

    /// <summary>展示名称。</summary>
    public string? DisplayName { get; set; }

    /// <summary>魔改操作是否要求显式批准；必须为 true。</summary>
    public bool RequiresApproval { get; set; }

    /// <summary>已适配的 PE 版本列表（信息性）。</summary>
    public List<string> AdaptedVersions { get; set; } = [];
}

/// <summary>PE 源结构定义。</summary>
public sealed class PeSourceSpec
{
    /// <summary>ISO 卷标正则（不区分大小写匹配整个卷标）。</summary>
    public string? VolumeLabelPattern { get; set; }

    /// <summary>启动介质根目录下必须存在的文件（相对路径，/ 分隔）。</summary>
    public List<string> RequiredFiles { get; set; } = [];

    /// <summary>主 WIM 定义。</summary>
    public PeWimSpec? Wim { get; set; }

    /// <summary>构建时需提取到输出目录的文件（相对路径，/ 分隔）。</summary>
    public List<string> Extract { get; set; } = [];
}

/// <summary>主 WIM 定义。</summary>
public sealed class PeWimSpec
{
    /// <summary>WIM 相对路径。</summary>
    public string? Path { get; set; }

    /// <summary>WIM 最小字节数（防止误选其他 ISO）。</summary>
    public long MinBytes { get; set; }

    /// <summary>注入使用的镜像索引（必须 ≥ 1）。</summary>
    public int Index { get; set; }
}

/// <summary>注入定义。</summary>
public sealed class PeInjectionSpec
{
    /// <summary>钩子阶段；必须是 PE 主脚本支持的阶段名。</summary>
    public string? HookStage { get; set; }

    /// <summary>钩子脚本资产（相对清单目录，/ 分隔）。</summary>
    public string? HookAsset { get; set; }

    /// <summary>DesktopOps 载荷在 PE 内的目标目录（相对 PE 根，/ 分隔）。</summary>
    public string? PayloadTargetDir { get; set; }
}

/// <summary>PE 源清单非法。</summary>
public sealed class PeManifestException : Exception
{
    /// <summary>创建清单异常。</summary>
    /// <param name="file">清单文件名。</param>
    /// <param name="message">错误说明。</param>
    public PeManifestException(string file, string message)
        : base($"PE 清单 {file} 非法：{message}")
    {
        FileName = file;
    }

    /// <summary>清单文件名。</summary>
    public string FileName { get; }
}

/// <summary>PE 源校验输入：已挂载介质的根目录与卷标。</summary>
/// <param name="RootPath">介质根目录（盘符根）。</param>
/// <param name="VolumeLabel">卷标。</param>
public sealed record PeSourceProbe(string RootPath, string VolumeLabel);

/// <summary>PE 源结构校验结果。</summary>
/// <param name="SourceRoot">介质根目录。</param>
/// <param name="VolumeLabel">卷标。</param>
/// <param name="WimPath">主 WIM 绝对路径（校验通过时非空）。</param>
/// <param name="BootSdiPath">BOOT.SDI 绝对路径（存在时非空）。</param>
/// <param name="Errors">错误列表；为空表示校验通过。</param>
public sealed record PeValidationResult(
    string SourceRoot,
    string VolumeLabel,
    string? WimPath,
    string? BootSdiPath,
    IReadOnlyList<string> Errors)
{
    /// <summary>校验是否通过。</summary>
    public bool Succeeded => Errors.Count == 0 && WimPath is not null;
}

/// <summary>构建计划上下文（provider 生成计划所需的输入）。</summary>
/// <param name="SourceIsoPath">源 ISO 绝对路径。</param>
/// <param name="OutputDirectory">输出目录。</param>
/// <param name="PlanId">计划编号。</param>
/// <param name="HookAssetFullPath">钩子脚本资产绝对路径。</param>
/// <param name="PayloadDirectory">DesktopOps 载荷目录（可选）。</param>
/// <param name="DryRun">是否为 dry-run。</param>
public sealed record PeBuildPlanContext(
    string SourceIsoPath,
    string OutputDirectory,
    string PlanId,
    string HookAssetFullPath,
    string? PayloadDirectory,
    bool DryRun);

/// <summary>提取记录。</summary>
/// <param name="SourceRelativePath">介质内相对路径（/ 分隔）。</param>
/// <param name="FileName">输出文件名。</param>
/// <param name="SizeBytes">源文件字节数。</param>
public sealed record PeExtractRecord(string SourceRelativePath, string FileName, long SizeBytes);

/// <summary>注入记录。</summary>
/// <param name="Kind">注入类型：hook 或 payload。</param>
/// <param name="SourcePath">本机来源路径。</param>
/// <param name="TargetPath">PE 内目标路径（\ 分隔）。</param>
public sealed record PeInjectionRecord(string Kind, string SourcePath, string TargetPath);

/// <summary>PE 构建计划工件。</summary>
public sealed record PeBuildPlan
{
    /// <summary>工件结构版本。</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>计划编号。</summary>
    public required string PlanId { get; init; }

    /// <summary>生成时间（UTC）。</summary>
    public required DateTimeOffset GeneratedAtUtc { get; init; }

    /// <summary>provider 标识。</summary>
    public required string ProviderId { get; init; }

    /// <summary>源 ISO 绝对路径。</summary>
    public required string SourceIsoPath { get; init; }

    /// <summary>源卷标。</summary>
    public required string SourceVolumeLabel { get; init; }

    /// <summary>输出目录。</summary>
    public required string OutputDirectory { get; init; }

    /// <summary>输出 WIM 路径。</summary>
    public required string OutputWimPath { get; init; }

    /// <summary>输出 BOOT.SDI 路径。</summary>
    public required string OutputSdiPath { get; init; }

    /// <summary>注入使用的镜像索引。</summary>
    public required int WimIndex { get; init; }

    /// <summary>源 WIM 字节数。</summary>
    public required long SourceWimBytes { get; init; }

    /// <summary>提取清单。</summary>
    public required IReadOnlyList<PeExtractRecord> Extractions { get; init; }

    /// <summary>注入清单。</summary>
    public required IReadOnlyList<PeInjectionRecord> Injections { get; init; }

    /// <summary>是否为 dry-run 计划。</summary>
    public required bool DryRun { get; init; }
}

/// <summary>PE 构建报告。</summary>
public sealed record PeBuildReport
{
    /// <summary>报告结构版本。</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>构建编号。</summary>
    public required string BuildId { get; init; }

    /// <summary>对应计划编号。</summary>
    public required string PlanId { get; init; }

    /// <summary>完成时间（UTC）。</summary>
    public required DateTimeOffset CompletedAtUtc { get; init; }

    /// <summary>输出 WIM 路径。</summary>
    public required string OutputWimPath { get; init; }

    /// <summary>输出 WIM 字节数。</summary>
    public required long OutputWimBytes { get; init; }

    /// <summary>输出 WIM SHA256。</summary>
    public required string OutputWimSha256 { get; init; }

    /// <summary>已注入文件（含 SHA256）。</summary>
    public required IReadOnlyList<PeInjectedFileRecord> InjectedFiles { get; init; }

    /// <summary>结果摘要。</summary>
    public required string Summary { get; init; }
}

/// <summary>已注入文件记录。</summary>
/// <param name="TargetPath">PE 内目标路径（\ 分隔）。</param>
/// <param name="SizeBytes">文件字节数。</param>
/// <param name="Sha256">文件 SHA256。</param>
public sealed record PeInjectedFileRecord(string TargetPath, long SizeBytes, string Sha256);
