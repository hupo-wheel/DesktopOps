namespace DesktopOps.Core.Deployment;

/// <summary>映像文件格式；部署主链路中 wim 与 esd 一视同仁。</summary>
public enum ImageFileFormat
{
    /// <summary>install.wim。</summary>
    Wim,

    /// <summary>install.esd（MCT 常为加密 ESD；/Apply-Image 可直接应用，但不可离线挂载）。</summary>
    Esd
}

/// <summary>wimcache 缓存条目状态。</summary>
public enum ImageCacheState
{
    /// <summary>未命中。</summary>
    Miss,

    /// <summary>命中且校验通过。</summary>
    Valid,

    /// <summary>条目存在但元数据或文件哈希校验失败，必须重建。</summary>
    Invalid,

    /// <summary>空间不足，阻断。</summary>
    SpaceBlocked
}

/// <summary>features 处置结果（含第四态：esd 格式不支持离线挂载）。</summary>
public enum DeployFeatureOutcome
{
    /// <summary>将离线启用（规划态）。</summary>
    WillApply,

    /// <summary>已安装。</summary>
    AlreadyInstalled,

    /// <summary>跳过：缺源。</summary>
    SkippedMissingSource,

    /// <summary>跳过：映像格式不支持离线挂载。</summary>
    SkippedUnsupportedFormat,

    /// <summary>失败。</summary>
    Failed,

    /// <summary>待提权复核后再判定（规划态不提前承诺）。</summary>
    NotEvaluated
}

/// <summary>单条 feature 的计划项。</summary>
/// <param name="Name">功能名。</param>
/// <param name="Outcome">处置结果。</param>
/// <param name="Message">说明。</param>
/// <param name="CommandPreview">预演命令（未执行）。</param>
public sealed record DeployFeaturePlanItem(
    string Name,
    DeployFeatureOutcome Outcome,
    string Message,
    string? CommandPreview = null);

/// <summary>ISO 探测结果段。</summary>
public sealed record DeployIsoSection(
    string IsoPath,
    string Sha256,
    string DriveLetter,
    string ImageFile,
    long ImageFileSizeBytes,
    ImageFileFormat Format,
    bool HasSxs,
    int ImageCount,
    int? SelectedIndex,
    string InspectionSource,
    IReadOnlyList<string> Warnings);

/// <summary>缓存检查结果段。</summary>
public sealed record DeployCacheSection(
    ImageCacheState State,
    string CacheKey,
    string EntryDirectory,
    long RequiredBytes,
    long? FreeBytes,
    string Message);

/// <summary>目标磁盘与 Windows 分区段。</summary>
public sealed record DeployDiskSection(
    int DiskNumber,
    string? PartitionStyle,
    bool? IsBoot,
    bool? IsSystem,
    long? SizeBytes,
    int WindowsPartitionNumber,
    long WindowsPartitionSizeBytes,
    string? WindowsVolumeLabel,
    string? WindowsDriveLetter,
    bool MsrPresent,
    bool RecoveryPresent,
    bool RecoveryAdjacent);

/// <summary>ESP 决策段。</summary>
public sealed record DeployEspSection(
    EspSelectionKind Decision,
    EspCandidate? Selected,
    IReadOnlyList<EspCandidate> Candidates,
    string Message);

/// <summary>diskpart 模板预览段。</summary>
public sealed record DeployTemplateSection(string TemplatePath, string RenderedPreview);

/// <summary>确认要求段（四要素主确认串 + BCD 签名授权信封）。</summary>
public sealed record DeployConfirmSection(
    string? RConfirmTokenSample,
    string RConfirmFormat,
    string BcdApprovalMode,
    bool BcdApprovalRequired);

/// <summary>deploy --plan 产出的完整计划报告（JSON 证据）。</summary>
public sealed record DeployPlanReport(
    string PlanId,
    bool DryRun,
    string Host,
    string Mode,
    DateTimeOffset GeneratedAtUtc,
    DeployIsoSection Iso,
    DeployCacheSection Cache,
    DeployDiskSection Disk,
    DeployEspSection Esp,
    IReadOnlyList<DeployRuleEvaluation> Rules,
    IReadOnlyList<DeployFeaturePlanItem> Features,
    DeployTemplateSection Template,
    DeployConfirmSection Confirm,
    bool Blocked,
    IReadOnlyList<string> BlockedReasons);
