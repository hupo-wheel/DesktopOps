using System.Text.Json.Serialization;
using DesktopOps.Core.Deployment;
using DesktopOps.Core.Drivers;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>闭环部署计划运行模式（语义与 pe-guided 的 Manual/Auto/Probe 一致，作为 v2 的规范枚举）。</summary>
public enum DeploymentPlanMode
{
    /// <summary>手动：PE 内由用户键入确认串后执行。</summary>
    Manual,

    /// <summary>自动：确认串由主机端授权固化；PE 侧仍需命令行 --auto 双重确认。</summary>
    Auto,

    /// <summary>探针：执行 dry-run 渲染并回写结果，不做任何变更、不重启。</summary>
    Probe
}

/// <summary>授权来源（决定人工确认发生在向导的哪一步）。</summary>
public enum AuthorizationSource
{
    /// <summary>新手三步第 ③ 步「开始重装」的一次性授权。</summary>
    NoviceStep3,

    /// <summary>专家模式「生成与审阅」页的最终确认。</summary>
    ExpertFinal
}

/// <summary>Windows 安装镜像来源文件格式。</summary>
public enum ImageSourceFormat
{
    /// <summary>整张 ISO 光盘镜像。</summary>
    Iso,

    /// <summary>install.wim。</summary>
    Wim,

    /// <summary>install.esd。</summary>
    Esd
}

/// <summary>FirPE 载体来源类型。</summary>
public enum FirpeCarrierKind
{
    /// <summary>本地 FirPE 源码目录（含 BOOT\11PEX64.WIM 等结构）。</summary>
    Directory,

    /// <summary>FirPE 制作出的 ISO 镜像。</summary>
    Iso,

    /// <summary>已注入过的成品 ISO（幂等复用）。</summary>
    InjectedIso
}

/// <summary>自清理动作类型。</summary>
public enum DeploymentCleanupActionKind
{
    /// <summary>删除目录。</summary>
    DeleteDir,

    /// <summary>删除文件。</summary>
    DeleteFile,

    /// <summary>删除注册表项。</summary>
    DeleteReg
}

/// <summary>闭环部署计划（deploy-plan.json schemaVersion=2）。</summary>
/// <remarks>
/// 本类型是「唯一事实源」：向导是它的视图，执行中心是它的状态机，FirPE 注入与 PE 内部署都从它派生。
/// 它是 pe-guided v1 计划（PeGuidedPlan）的严格超集——v1 的全部字段原样保留，仅 schemaVersion 升为 2，
/// 并新增身份、授权、镜像、unattend、载体、暂存、引导、清理与进度节点。
/// </remarks>
public sealed record DeploymentPlan
{
    /// <summary>计划结构版本，必须为 2。</summary>
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>计划类型标识。</summary>
    public string Kind { get; init; } = PlanKind;

    /// <summary>作业标识（一个重装任务贯穿向导/注入/引导/清理的稳定 ID）。</summary>
    public string JobId { get; init; } = string.Empty;

    /// <summary>计划编号（单次生成实例，供审计与工件目录命名）。</summary>
    public string PlanId { get; init; } = string.Empty;

    /// <summary>生成时间（UTC）。</summary>
    public DateTimeOffset GeneratedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>计划关键字段整体哈希，用于绑定授权、防篡改与 PE 侧复核。</summary>
    public string? PlanSha256 { get; init; }

    /// <summary>运行模式。</summary>
    public DeploymentPlanMode Mode { get; init; } = DeploymentPlanMode.Manual;

    /// <summary>说明文本。</summary>
    public string? Description { get; init; }

    /// <summary>目标磁盘序号。</summary>
    public int DiskNumber { get; init; }

    /// <summary>目标 Windows 分区号。</summary>
    public int WindowsPartitionNumber { get; init; }

    /// <summary>ESP 分区号（Legacy 为 null）。</summary>
    public int? EspPartitionNumber { get; init; }

    /// <summary>目标 Windows 分区容量（GB，用于四要素确认串）。</summary>
    public int WindowsCapacityGb { get; init; }

    /// <summary>四要素判别串（卷标或 SN 后 4 位）。</summary>
    public string Discriminator { get; init; } = "WINDOWS";

    /// <summary>install 映像索引。</summary>
    public int InstallIndex { get; init; }

    /// <summary>引导固件模式（auto 时由 PE 探测）。</summary>
    public DeployBootMode BootMode { get; init; } = DeployBootMode.Auto;

    /// <summary>安装介质根（空则链内自动探测）。</summary>
    public string MediaRoot { get; init; } = string.Empty;

    /// <summary>共享 UNC（空表示本地介质，跳过 net use）。</summary>
    public string ShareUnc { get; init; } = string.Empty;

    /// <summary>共享挂载盘符（与 ShareUnc 成对）。</summary>
    public string ShareLetter { get; init; } = string.Empty;

    /// <summary>Windows 部署盘符。</summary>
    public string WindowsLetter { get; init; } = "W:";

    /// <summary>ESP 盘符。</summary>
    public string EspLetter { get; init; } = "S:";

    /// <summary>格式化卷标（diskpart 限制最长 11 字符）。</summary>
    public string WindowsLabel { get; init; } = "WINDOWS";

    /// <summary>离线驱动目录（DISM /Add-Driver /Recurse）。</summary>
    public IReadOnlyList<string> DriverDirs { get; init; } = [];

    /// <summary>离线补丁包（.msu/.cab）。</summary>
    public IReadOnlyList<string> DriverPackages { get; init; } = [];

    /// <summary>四要素主确认串（仅 auto 模式固化）。</summary>
    public string? ConfirmToken { get; init; }

    /// <summary>旧 BCD 覆盖确认串字段（已废弃：仅用于迁移拒绝，新路径使用 <see cref="BcdApproval"/>）。</summary>
    public string? BcdToken { get; init; }

    /// <summary>BCD 覆盖授权签名信封（BCDSIG-v1；仅 auto 模式固化，签名绑定计划哈希与目标）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public DeploymentBcdApproval? BcdApproval { get; init; }

    /// <summary>部署成功后自动重启（仅 auto 模式允许）。</summary>
    public bool RebootOnSuccess { get; init; }

    /// <summary>是否在 unattend 中写入首次登录证据标记（specialize 注册 SYSTEM onlogon 任务回写“已到桌面”）。</summary>
    public bool EmitFirstBootEvidence { get; init; }

    /// <summary>人工授权记录（缺失表示未授权，不能走一键闭环）。</summary>
    public DeploymentAuthorization? Authorization { get; init; }

    /// <summary>Windows 安装镜像信息（缺失表示未就绪）。</summary>
    public DeploymentImage? Image { get; init; }

    /// <summary>真实 unattend 引用（缺失表示尚未生成）。</summary>
    public DeploymentUnattend? Unattend { get; init; }

    /// <summary>FirPE 载体与注入产物身份（缺失表示载体未就绪）。</summary>
    public DeploymentPeCarrier? PeCarrier { get; init; }

    /// <summary>暂存目录与期望文件清单（缺失表示未 staged）。</summary>
    public DeploymentStaging? Staging { get; init; }

    /// <summary>一次性引导策略。</summary>
    public DeploymentBoot? Boot { get; init; }

    /// <summary>首次进系统自清理动作清单。</summary>
    public DeploymentCleanup? Cleanup { get; init; }

    /// <summary>首登延后驱动集与显卡保护节点（可选；WhenWritingDefault 保证旧计划哈希不变）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public DeploymentDriverFirstLogon? DriverFirstLogon { get; init; }

    /// <summary>PE 内进度心跳位置与阶段列表。</summary>
    public DeploymentProgress? Progress { get; init; }

    /// <summary>当前计划结构版本。</summary>
    public const int CurrentSchemaVersion = 2;

    /// <summary>计划类型标识。</summary>
    public const string PlanKind = "desktopops.deployment-plan";

    /// <summary>降维为 pe-guided v1 计划（丢弃 v2 特有节点；供旧流程读取器复用）。</summary>
    public Pe.Guided.PeGuidedPlan ToPeGuidedPlan()
        => new()
        {
            Mode = MapModeToV1(Mode),
            Description = Description,
            DiskNumber = DiskNumber,
            WindowsPartitionNumber = WindowsPartitionNumber,
            EspPartitionNumber = EspPartitionNumber,
            WindowsCapacityGb = WindowsCapacityGb,
            Discriminator = Discriminator,
            InstallIndex = InstallIndex,
            BootMode = BootMode,
            MediaRoot = MediaRoot,
            ShareUnc = ShareUnc,
            ShareLetter = ShareLetter,
            WindowsLetter = WindowsLetter,
            EspLetter = EspLetter,
            WindowsLabel = WindowsLabel,
            DriverDirs = DriverDirs,
            DriverPackages = DriverPackages,
            ConfirmToken = ConfirmToken,
            BcdToken = BcdApproval?.Token,
            RebootOnSuccess = RebootOnSuccess,
            EmitFirstBootEvidence = EmitFirstBootEvidence
        };

    private static Pe.Guided.PeGuidedMode MapModeToV1(DeploymentPlanMode mode) => mode switch
    {
        DeploymentPlanMode.Auto => Pe.Guided.PeGuidedMode.Auto,
        DeploymentPlanMode.Probe => Pe.Guided.PeGuidedMode.Probe,
        _ => Pe.Guided.PeGuidedMode.Manual
    };

    private static DeploymentPlanMode MapModeFromV1(Pe.Guided.PeGuidedMode mode) => mode switch
    {
        Pe.Guided.PeGuidedMode.Auto => DeploymentPlanMode.Auto,
        Pe.Guided.PeGuidedMode.Probe => DeploymentPlanMode.Probe,
        _ => DeploymentPlanMode.Manual
    };

    /// <summary>从 pe-guided v1 计划迁移为 v2 计划（v2 特有节点置空，需补全授权/镜像/unattend 等后才能闭环）。</summary>
    /// <param name="plan">v1 计划。</param>
    /// <param name="jobId">作业标识。</param>
    /// <returns>v2 计划。</returns>
    public static DeploymentPlan FromPeGuidedPlan(Pe.Guided.PeGuidedPlan plan, string jobId)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new DeploymentPlan
        {
            JobId = jobId,
            GeneratedAtUtc = plan.GeneratedAtUtc,
            Mode = MapModeFromV1(plan.Mode),
            Description = plan.Description,
            DiskNumber = plan.DiskNumber,
            WindowsPartitionNumber = plan.WindowsPartitionNumber,
            EspPartitionNumber = plan.EspPartitionNumber,
            WindowsCapacityGb = plan.WindowsCapacityGb,
            Discriminator = plan.Discriminator,
            InstallIndex = plan.InstallIndex,
            BootMode = plan.BootMode,
            MediaRoot = plan.MediaRoot,
            ShareUnc = plan.ShareUnc,
            ShareLetter = plan.ShareLetter,
            WindowsLetter = plan.WindowsLetter,
            EspLetter = plan.EspLetter,
            WindowsLabel = plan.WindowsLabel,
            DriverDirs = plan.DriverDirs,
            DriverPackages = plan.DriverPackages,
            ConfirmToken = plan.ConfirmToken,
            BcdToken = plan.BcdToken,
            RebootOnSuccess = plan.RebootOnSuccess,
            EmitFirstBootEvidence = plan.EmitFirstBootEvidence
        };
    }
}

/// <summary>BCD 覆盖授权签名信封（不参与计划内容哈希；由 CNG 私钥签发并绑定计划内容）。</summary>
/// <param name="Token">BCDSIG-v1 签名信封全文。</param>
public sealed record DeploymentBcdApproval(string Token);

/// <summary>人工授权记录（绑定计划哈希，计划任何变更即失效）。</summary>
/// <param name="Source">授权来源。</param>
/// <param name="ConfirmedAtUtc">确认时间（UTC）。</param>
/// <param name="PlanSha256">绑定的计划哈希。</param>
/// <param name="ExpiresAtUtc">可选失效时间（默认不设，长期有效直至计划变更）。</param>
/// <param name="SingleUseNonce">一次性随机串，供 PE 判重放。</param>
public sealed record DeploymentAuthorization(
    AuthorizationSource Source,
    DateTimeOffset ConfirmedAtUtc,
    string PlanSha256,
    DateTimeOffset? ExpiresAtUtc,
    string SingleUseNonce);

/// <summary>Windows 安装镜像信息。</summary>
/// <param name="FileName">镜像文件名。</param>
/// <param name="SourceFormat">来源格式。</param>
/// <param name="Sha256">镜像整体 SHA256（十六进制）。</param>
/// <param name="SizeBytes">镜像字节数。</param>
/// <param name="MediaRelativePath">PE 内介质根相对路径（如 media）。</param>
/// <param name="WimRelativePath">介质根下 install 映像相对路径（如 sources\install.wim）。</param>
/// <param name="WimSha256">解出后 install 映像的 SHA256（可选）。</param>
public sealed record DeploymentImage(
    string FileName,
    ImageSourceFormat SourceFormat,
    string? Sha256,
    long SizeBytes,
    string MediaRelativePath,
    string WimRelativePath,
    string? WimSha256);

/// <summary>真实 unattend 引用（内容存同目录文件，不进 JSON 明文）。</summary>
/// <param name="RelativePath">相对计划目录的 unattend 文件路径。</param>
/// <param name="Sha256">unattend 文件 SHA256。</param>
/// <param name="HasSecrets">是否含账户/域凭据（需 ACL 收紧与日志脱敏）。</param>
public sealed record DeploymentUnattend(
    string RelativePath,
    string? Sha256,
    bool HasSecrets);

/// <summary>FirPE 载体与注入产物身份。</summary>
/// <param name="Kind">载体来源类型。</param>
/// <param name="SourceFingerprint">源结构指纹（必备文件 + WIM 大小/哈希 + 清单版本）。</param>
/// <param name="InjectFingerprint">注入内容指纹（载荷树哈希 + 钩子哈希 + 清单版本）。</param>
/// <param name="WimFileName">注入后 WIM 文件名。</param>
/// <param name="WimSha256">注入后 WIM SHA256。</param>
/// <param name="SdiSha256">BOOT.SDI SHA256。</param>
/// <param name="HookStage">钩子阶段（如 onBootFinished）。</param>
/// <param name="IsoPath">成品 ISO 路径（可选；未重打包时为 null）。</param>
public sealed record DeploymentPeCarrier(
    FirpeCarrierKind Kind,
    string? SourceFingerprint,
    string? InjectFingerprint,
    string WimFileName,
    string? WimSha256,
    string? SdiSha256,
    string HookStage,
    string? IsoPath);

/// <summary>暂存目录内期望文件（供 PE 侧启动自检完整性）。</summary>
/// <param name="RelativePath">相对暂存目录路径。</param>
/// <param name="Sha256">文件 SHA256（可选）。</param>
/// <param name="SizeBytes">文件字节数。</param>
public sealed record DeploymentExpectedFile(string RelativePath, string? Sha256, long SizeBytes);

/// <summary>暂存目录与期望文件清单。</summary>
/// <param name="Directory">暂存目录（PE 内可见）。</param>
/// <param name="ExpectedFiles">期望文件清单。</param>
public sealed record DeploymentStaging(string Directory, IReadOnlyList<DeploymentExpectedFile> ExpectedFiles);

/// <summary>一次性引导策略。</summary>
/// <param name="Description">引导条目描述。</param>
/// <param name="OneShot">是否一次性引导。</param>
/// <param name="ClearEspBootSequenceOnSuccess">成功后清除 ESP BCD 的 bootsequence，避免 0xc000000f 复发。</param>
public sealed record DeploymentBoot(
    string Description,
    bool OneShot,
    bool ClearEspBootSequenceOnSuccess);

/// <summary>自清理动作。</summary>
/// <param name="Id">动作标识。</param>
/// <param name="Kind">动作类型。</param>
/// <param name="Target">目标路径或注册表项。</param>
/// <param name="IgnoreErrors">失败是否忽略（清理不阻断主流程）。</param>
public sealed record DeploymentCleanupAction(
    string Id,
    DeploymentCleanupActionKind Kind,
    string Target,
    bool IgnoreErrors);

/// <summary>首次进系统自清理动作清单。</summary>
/// <param name="FirstLogon">首登执行的动作。</param>
/// <param name="ReportRelativePath">清理结果报告相对路径。</param>
public sealed record DeploymentCleanup(
    IReadOnlyList<DeploymentCleanupAction> FirstLogon,
    string? ReportRelativePath)
{
    /// <summary>是否在新系统首次登录时执行 Windows Update 驱动更新（过滤/隐藏 AMD 显卡驱动）。</summary>
    public bool RunWindowsUpdateDrivers { get; init; }
}

/// <summary>PE 内进度心跳与阶段。</summary>
/// <param name="HeartbeatRelativePath">心跳文件相对路径。</param>
/// <param name="Stages">阶段标识列表。</param>
public sealed record DeploymentProgress(
    string HeartbeatRelativePath,
    IReadOnlyList<string> Stages);
