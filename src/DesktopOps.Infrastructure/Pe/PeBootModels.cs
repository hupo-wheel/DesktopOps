namespace DesktopOps.Infrastructure.Pe;

/// <summary>一次性 PE 引导动作记录。</summary>
/// <param name="Kind">动作类型（copy-wim/create-ramdiskoptions/…）。</param>
/// <param name="Target">目标对象（路径、BCD 标识符或元素）。</param>
/// <param name="Detail">补充说明（dry-run 展示与审计用）。</param>
public sealed record PeBootActionRecord(string Kind, string Target, string? Detail);

/// <summary>注册前状态快照。</summary>
/// <param name="RamdiskOptionsExists">{ramdiskoptions} 是否已存在。</param>
/// <param name="PendingBootSequence">{bootmgr} 已有的 bootsequence 值。</param>
/// <param name="LoaderEntryExists">是否已存在同描述的加载器条目。</param>
/// <param name="LoaderGuid">已存在条目的 GUID。</param>
/// <param name="StagingReady">暂存文件是否已就绪且哈希一致。</param>
public sealed record PeBootPreState(
    bool RamdiskOptionsExists,
    string? PendingBootSequence,
    bool LoaderEntryExists,
    string? LoaderGuid,
    bool StagingReady);

/// <summary>PE 引导计划工件（register/unregister 共用；register 专属字段在 unregister 时为 null）。</summary>
public sealed record PeBootPlan
{
    /// <summary>工件结构版本。</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>计划编号。</summary>
    public required string PlanId { get; init; }

    /// <summary>操作类型（register/unregister）。</summary>
    public required string Operation { get; init; }

    /// <summary>生成时间（UTC）。</summary>
    public required DateTimeOffset GeneratedAtUtc { get; init; }

    /// <summary>条目描述（写入 BCD 的 ASCII 值）。</summary>
    public required string Description { get; init; }

    /// <summary>暂存目录。</summary>
    public required string StagingDirectory { get; init; }

    /// <summary>是否为真实执行计划。</summary>
    public required bool Apply { get; init; }

    /// <summary>动作清单。</summary>
    public required IReadOnlyList<PeBootActionRecord> Actions { get; init; }

    /// <summary>注册前状态（register 专属）。</summary>
    public PeBootPreState? PreState { get; init; }

    /// <summary>暂存 WIM 目标路径（register 专属）。</summary>
    public string? WimTargetPath { get; init; }

    /// <summary>暂存 BOOT.SDI 目标路径（register 专属）。</summary>
    public string? SdiTargetPath { get; init; }

    /// <summary>源 WIM 路径（register 专属）。</summary>
    public string? SourceWimPath { get; init; }

    /// <summary>源 BOOT.SDI 路径（register 专属）。</summary>
    public string? SourceSdiPath { get; init; }

    /// <summary>WIM 字节数（register 专属）。</summary>
    public long? WimBytes { get; init; }

    /// <summary>WIM SHA256（register 专属）。</summary>
    public string? WimSha256 { get; init; }

    /// <summary>BOOT.SDI 字节数（register 专属）。</summary>
    public long? SdiBytes { get; init; }

    /// <summary>BOOT.SDI SHA256（register 专属）。</summary>
    public string? SdiSha256 { get; init; }

    /// <summary>加载器路径（winload.efi 或 winload.exe；register 专属）。</summary>
    public string? LoaderPath { get; init; }

    /// <summary>ramdisk 设备值（register 专属）。</summary>
    public string? RamdiskDeviceValue { get; init; }

    /// <summary>ramdiskoptions 的 SDI 路径值（register 专属）。</summary>
    public string? RamdiskSdiPathValue { get; init; }

    /// <summary>目标加载器条目 GUID（unregister 专属；注册前为 null）。</summary>
    public string? TargetLoaderGuid { get; init; }
}

/// <summary>PE 引导操作报告。</summary>
public sealed record PeBootReport
{
    /// <summary>报告结构版本。</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>操作编号（与计划编号一致）。</summary>
    public required string PlanId { get; init; }

    /// <summary>操作类型（register/unregister）。</summary>
    public required string Operation { get; init; }

    /// <summary>完成时间（UTC）。</summary>
    public required DateTimeOffset CompletedAtUtc { get; init; }

    /// <summary>结果摘要。</summary>
    public required string Summary { get; init; }

    /// <summary>加载器条目 GUID。</summary>
    public string? LoaderGuid { get; init; }

    /// <summary>操作前 {bootmgr} 原始输出。</summary>
    public string? BootManagerBefore { get; init; }

    /// <summary>操作后 {bootmgr} 原始输出。</summary>
    public string? BootManagerAfter { get; init; }

    /// <summary>已执行步骤（人读）。</summary>
    public IReadOnlyList<string> Steps { get; init; } = [];
}

/// <summary>注册状态存档（unregister 判定归属用）。</summary>
public sealed record PeBootStateRecord
{
    /// <summary>存档结构版本。</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>加载器条目 GUID。</summary>
    public required string LoaderGuid { get; init; }

    /// <summary>条目描述。</summary>
    public required string Description { get; init; }

    /// <summary>{ramdiskoptions} 是否由本次注册创建。</summary>
    public required bool RamdiskOptionsCreatedByUs { get; init; }

    /// <summary>暂存目录。</summary>
    public required string StagingDirectory { get; init; }

    /// <summary>注册时间（UTC）。</summary>
    public required DateTimeOffset RegisteredAtUtc { get; init; }
}

/// <summary>暂存文件信息。</summary>
/// <param name="Name">文件名。</param>
/// <param name="Bytes">字节数。</param>
public sealed record PeBootStagedFile(string Name, long Bytes);

/// <summary>PE 引导当前状态。</summary>
public sealed record PeBootStatus
{
    /// <summary>暂存目录。</summary>
    public required string StagingDirectory { get; init; }

    /// <summary>暂存目录是否存在。</summary>
    public required bool StagingExists { get; init; }

    /// <summary>暂存文件列表。</summary>
    public IReadOnlyList<PeBootStagedFile> StagedFiles { get; init; } = [];

    /// <summary>加载器条目是否存在。</summary>
    public required bool LoaderEntryExists { get; init; }

    /// <summary>加载器条目 GUID。</summary>
    public string? LoaderGuid { get; init; }

    /// <summary>待执行的 bootsequence 值。</summary>
    public string? PendingBootSequence { get; init; }

    /// <summary>{ramdiskoptions} 是否存在。</summary>
    public required bool RamdiskOptionsExists { get; init; }

    /// <summary>钩子结果文件内容（存在时）。</summary>
    public string? HookResult { get; init; }
}

/// <summary>PE 引导操作结果。</summary>
/// <param name="Plan">计划（前置校验失败时为 null）。</param>
/// <param name="PlanFile">计划工件路径。</param>
/// <param name="Report">报告（dry-run 或失败时为 null）。</param>
/// <param name="ReportFile">报告工件路径。</param>
/// <param name="Errors">错误列表；为空表示成功。</param>
public sealed record PeBootOutcome(
    PeBootPlan? Plan,
    string? PlanFile,
    PeBootReport? Report,
    string? ReportFile,
    IReadOnlyList<string> Errors)
{
    /// <summary>是否成功。</summary>
    public bool Succeeded => Errors.Count == 0;
}

/// <summary>注册请求。</summary>
/// <param name="WimPath">源 WIM 路径。</param>
/// <param name="SdiPath">源 BOOT.SDI 路径（可选；默认取 WIM 同目录 BOOT.SDI）。</param>
/// <param name="StagingDirectory">暂存目录（必须在系统盘）。</param>
/// <param name="ArtifactDirectory">计划/报告/状态工件目录。</param>
/// <param name="Description">条目描述（可选；默认 "DesktopOps PE"）。</param>
/// <param name="Apply">是否真实执行。</param>
/// <param name="Force">是否覆盖冲突（待执行 bootsequence、暂存不同内容、ramdiskoptions 指向他处）。</param>
public sealed record PeBootRegisterRequest(
    string WimPath,
    string? SdiPath,
    string StagingDirectory,
    string ArtifactDirectory,
    string? Description,
    bool Apply,
    bool Force);

/// <summary>卸载请求。</summary>
/// <param name="ArtifactDirectory">计划/报告/状态工件目录。</param>
/// <param name="Apply">是否真实执行。</param>
public sealed record PeBootUnregisterRequest(
    string ArtifactDirectory,
    bool Apply);
