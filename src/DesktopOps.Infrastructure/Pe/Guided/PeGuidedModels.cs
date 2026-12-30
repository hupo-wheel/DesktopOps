using DesktopOps.Core.Deployment;
using DesktopOps.Core.Unattend;
using DesktopOps.Infrastructure.Deployment;

namespace DesktopOps.Infrastructure.Pe.Guided;

/// <summary>pe-guided 计划运行模式。</summary>
public enum PeGuidedMode
{
    /// <summary>手动：PE 内由用户键入四要素确认串与 BCD 覆盖串后执行。</summary>
    Manual,

    /// <summary>自动：确认串已由主机端预审批固化；PE 侧仍要求命令行 --auto 双重确认。</summary>
    Auto,

    /// <summary>探针：执行 dry-run 计划渲染并回写结果，不做任何变更、不重启。</summary>
    Probe
}

/// <summary>PE 内部署计划（主机端 pe-guided prepare 写入暂存目录；manual 模式不含确认串）。</summary>
public sealed record PeGuidedPlan
{
    /// <summary>计划版本，必须为 1。</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>计划类型标识。</summary>
    public string Kind { get; init; } = PeGuidedPlanValidator.PlanKind;

    /// <summary>生成时间（UTC）。</summary>
    public DateTimeOffset GeneratedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>运行模式。</summary>
    public PeGuidedMode Mode { get; init; } = PeGuidedMode.Manual;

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

    /// <summary>四要素判别串（卷标或 SN 后 4 位；由 prepare 规整）。</summary>
    public string Discriminator { get; init; } = "WINDOWS";

    /// <summary>install 映像索引。</summary>
    public int InstallIndex { get; init; }

    /// <summary>引导固件模式（auto 时由 PE 探测）。</summary>
    public DeployBootMode BootMode { get; init; } = DeployBootMode.Auto;

    /// <summary>安装介质根（如 Z:\win10-22h2；空则链内自动探测）。</summary>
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

    /// <summary>BCD 覆盖授权签名信封（仅 auto 模式固化；内容必须为 BCDSIG-v1 且绑定本计划）。</summary>
    public string? BcdToken { get; init; }

    /// <summary>部署成功后自动重启（仅 auto 模式允许；计划内显式固化）。</summary>
    public bool RebootOnSuccess { get; init; }

    /// <summary>是否在 unattend 中写入首次登录证据标记（specialize 注册 SYSTEM onlogon 任务回写“已到桌面”）。</summary>
    public bool EmitFirstBootEvidence { get; init; }
}

/// <summary>计划校验：结构性错误一律拒绝（fail-closed）。</summary>
public static class PeGuidedPlanValidator
{
    /// <summary>计划类型标识。</summary>
    public const string PlanKind = "desktopops.pe-guided-plan";

    private const long BytesPerGb = 1024L * 1024 * 1024;

    /// <summary>构造计划对应的四要素主确认串；判别串非法时返回 null。</summary>
    /// <param name="plan">计划。</param>
    /// <returns>确认串；无法构造时为 null。</returns>
    public static string? TryBuildExpectedToken(PeGuidedPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        try
        {
            return DeployConfirmTokens.BuildRToken(
                plan.DiskNumber,
                plan.WindowsPartitionNumber,
                plan.Discriminator,
                plan.WindowsCapacityGb * BytesPerGb);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>校验计划（含 BCD 授权信封的结构与计划绑定校验）。</summary>
    /// <param name="plan">计划。</param>
    /// <returns>错误列表；为空表示通过。</returns>
    public static IReadOnlyList<string> Validate(PeGuidedPlan plan)
        => Validate(plan, validateBcdApproval: true);

    /// <summary>校验计划结构；<paramref name="validateBcdApproval"/> 为 false 时跳过 v1 BCD 授权信封检查（供 v2 校验器调用）。</summary>
    /// <param name="plan">计划。</param>
    /// <param name="validateBcdApproval">是否校验 v1 BCD 授权信封。</param>
    /// <returns>错误列表；为空表示通过。</returns>
    public static IReadOnlyList<string> Validate(PeGuidedPlan plan, bool validateBcdApproval)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var errors = new List<string>();
        if (plan.SchemaVersion != 1)
        {
            errors.Add("schemaVersion 必须为 1。");
        }

        if (!string.Equals(plan.Kind, PlanKind, StringComparison.Ordinal))
        {
            errors.Add("kind 必须为 " + PlanKind + "。");
        }

        if (plan.DiskNumber < 0)
        {
            errors.Add("磁盘序号不能为负数。");
        }

        if (plan.WindowsPartitionNumber < 1)
        {
            errors.Add("Windows 分区号必须大于等于 1。");
        }

        if (plan.EspPartitionNumber is < 1)
        {
            errors.Add("ESP 分区号必须大于等于 1（Legacy 请留空）。");
        }

        if (plan.BootMode == DeployBootMode.Uefi && plan.EspPartitionNumber is null)
        {
            errors.Add("UEFI 引导必须提供 ESP 分区号。");
        }

        if (plan.WindowsCapacityGb < 1)
        {
            errors.Add("Windows 分区容量不得小于 1 GB。");
        }

        if (plan.InstallIndex < 1)
        {
            errors.Add("install 索引必须大于等于 1。");
        }

        if (string.IsNullOrWhiteSpace(plan.Discriminator) || TryBuildExpectedToken(plan) is null)
        {
            errors.Add("判别串非法（仅允许字母、数字、点、下划线或中日韩字符，长度 1-32）。");
        }

        if (string.IsNullOrWhiteSpace(plan.WindowsLetter))
        {
            errors.Add("Windows 盘符不能为空。");
        }

        if (plan.BootMode != DeployBootMode.Legacy && string.IsNullOrWhiteSpace(plan.EspLetter))
        {
            errors.Add("ESP 盘符不能为空。");
        }

        if (string.IsNullOrWhiteSpace(plan.WindowsLabel) || plan.WindowsLabel.Length > 11)
        {
            errors.Add("格式化卷标不能为空且不超过 11 字符。");
        }

        var hasUnc = !string.IsNullOrWhiteSpace(plan.ShareUnc);
        var hasLetter = !string.IsNullOrWhiteSpace(plan.ShareLetter);
        if (hasUnc != hasLetter)
        {
            errors.Add("shareUnc 与 shareLetter 必须成对提供。");
        }

        switch (plan.Mode)
        {
            case PeGuidedMode.Auto:
                var expected = TryBuildExpectedToken(plan);
                if (string.IsNullOrWhiteSpace(plan.ConfirmToken))
                {
                    errors.Add("auto 模式必须在计划中固化四要素主确认串。");
                }
                else if (expected is not null && !DeployConfirmTokens.MatchesRToken(plan.ConfirmToken, expected))
                {
                    errors.Add("auto 模式固化的主确认串与计划参数不匹配（期望 " + expected + "）。");
                }

                if (validateBcdApproval)
                {
                    if (string.IsNullOrWhiteSpace(plan.BcdToken))
                    {
                        errors.Add("auto 模式必须在计划中固化 BCDSIG-v1 签名授权信封（deploy bcd-authorize 签发或 CNG 签名确认）。");
                    }
                    else
                    {
                        var parse = BcdApprovalEnvelope.Parse(plan.BcdToken);
                        if (!parse.Valid)
                        {
                            errors.AddRange(parse.Errors.Select(error => "BCD 授权信封非法：" + error));
                        }
                        else
                        {
                            var context = BcdApprovalPlanBinding.CreateV1Context(plan);
                            errors.AddRange(BcdApprovalEnvelope.ValidateBinding(parse.Payload!, context)
                                .Select(error => "BCD 授权信封绑定校验失败：" + error));
                        }
                    }
                }

                break;
            case PeGuidedMode.Manual:
            case PeGuidedMode.Probe:
                if (plan.ConfirmToken is not null || plan.BcdToken is not null)
                {
                    errors.Add("manual/probe 模式不得固化确认串（确认串只能在 PE 内键入或用于 auto 预审批）。");
                }

                if (plan.RebootOnSuccess)
                {
                    errors.Add("仅 auto 模式允许固化“成功后自动重启”。");
                }

                break;
            default:
                errors.Add("未知运行模式：" + plan.Mode + "。");
                break;
        }

        return errors;
    }
}

/// <summary>pe-guided 执行请求（PE 侧）。</summary>
public sealed record PeGuidedRunRequest
{
    /// <summary>显式计划文件路径（可选）。</summary>
    public string? PlanPath { get; init; }

    /// <summary>显式暂存目录（可选；缺省枚举默认暂存根）。</summary>
    public string? StagingDirectory { get; init; }

    /// <summary>显式 diskpart 模板根（可选；缺省取暂存目录下 templates\diskpart）。</summary>
    public string? TemplatesRoot { get; init; }

    /// <summary>介质根覆盖（可选；优先于计划）。</summary>
    public string? MediaRootOverride { get; init; }

    /// <summary>命令行 --auto（钩子传参；auto 模式计划必须同时具备）。</summary>
    public bool AutoFlag { get; init; }

    /// <summary>是否在 unattend 中写入首次登录证据标记（specialize 注册 SYSTEM onlogon 任务回传“已到桌面”标记）。</summary>
    public bool EmitFirstBootEvidence { get; init; }

    /// <summary>首登证据共享 UNC（可选；空则仅写新系统本地证据文件）。</summary>
    public string? FirstBootEvidenceShareUnc { get; init; }

    /// <summary>忽略既有部署结果标记强制重跑。</summary>
    public bool Force { get; init; }
}

/// <summary>交互抽象（CLI 传控制台；单测传伪输入）。</summary>
/// <param name="ReadLine">读取一行；EOF 返回 null。</param>
/// <param name="WriteLine">输出一行。</param>
public sealed record PeGuidedInteraction(Func<string?> ReadLine, Action<string> WriteLine)
{
    /// <summary>控制台交互。</summary>
    public static PeGuidedInteraction ConsoleInteraction { get; }
        = new(System.Console.ReadLine, System.Console.WriteLine);
}

/// <summary>pe-guided 执行结果。</summary>
/// <param name="Succeeded">是否成功完成（无阻断、退出码 0）。</param>
/// <param name="Blocked">是否存在守门阻断。</param>
/// <param name="ExitCode">建议退出码：0 成功；1 失败；2 守门阻断；3 非 PE；4 环境错误。</param>
/// <param name="Summary">结论摘要。</param>
/// <param name="Report">部署链报告（执行器返回；环境错误时为 null）。</param>
/// <param name="Plan">生效计划。</param>
/// <param name="PlanFile">计划文件路径（无计划手动模式为 null）。</param>
/// <param name="ResultFiles">已回写的结果文件路径。</param>
/// <param name="RebootIssued">是否已发起重启。</param>
/// <param name="Errors">错误列表。</param>
public sealed record PeGuidedOutcome(
    bool Succeeded,
    bool Blocked,
    int ExitCode,
    string Summary,
    StageReport? Report,
    PeGuidedPlan? Plan,
    string? PlanFile,
    IReadOnlyList<string> ResultFiles,
    bool RebootIssued,
    IReadOnlyList<string> Errors);

/// <summary>主机端 prepare 请求。</summary>
public sealed record PeGuidedPrepareRequest
{
    /// <summary>目标暂存目录（PE 内可见，如 C:\DesktopOpsPE）。</summary>
    public required string StagingDirectory { get; init; }

    /// <summary>diskpart 模板源目录（仓库 templates\diskpart）。</summary>
    public required string TemplatesRoot { get; init; }

    /// <summary>计划。</summary>
    public required PeGuidedPlan Plan { get; init; }

    /// <summary>CNG 确认弹窗父窗口句柄（0 表示无父窗口）。</summary>
    public nint ParentWindowHandle { get; init; }
}

/// <summary>主机端 prepare 结果。</summary>
/// <param name="Succeeded">是否成功。</param>
/// <param name="PlanFile">计划文件路径。</param>
/// <param name="TemplatesDirectory">模板目标目录。</param>
/// <param name="CopiedTemplates">复制的模板文件数。</param>
/// <param name="Errors">错误列表。</param>
public sealed record PeGuidedPrepareOutcome(
    bool Succeeded,
    string PlanFile,
    string TemplatesDirectory,
    int CopiedTemplates,
    IReadOnlyList<string> Errors);

/// <summary>主机端 prepare（v2 闭环计划）请求。</summary>
public sealed record DeploymentPlanPrepareRequest
{
    /// <summary>v2 闭环计划。</summary>
    public required DeploymentPlan Plan { get; init; }

    /// <summary>目标暂存目录。</summary>
    public required string StagingDirectory { get; init; }

    /// <summary>diskpart 模板源目录。</summary>
    public required string TemplatesRoot { get; init; }

    /// <summary>真实 unattend XML 全文（可选；缺省不写，PE 侧用内置默认）。</summary>
    public string? UnattendContent { get; init; }

    /// <summary>外置首登脚本（随暂存目录写入 firstlogon\ 子目录，PE 侧在格式化前读入并落盘到目标系统）。</summary>
    public IReadOnlyList<FirstLogonScriptFile> FirstLogonScripts { get; init; } = [];

    /// <summary>CNG 确认弹窗父窗口句柄（0 表示无父窗口）。</summary>
    public nint ParentWindowHandle { get; init; }
}

/// <summary>主机端 prepare（v2 闭环计划）结果。</summary>
/// <param name="Succeeded">是否成功。</param>
/// <param name="PlanFile">计划文件路径。</param>
/// <param name="TemplatesDirectory">模板目标目录。</param>
/// <param name="CopiedTemplates">复制的模板文件数。</param>
/// <param name="Errors">错误列表。</param>
public sealed record DeploymentPlanPrepareOutcome(
    bool Succeeded,
    string PlanFile,
    string TemplatesDirectory,
    int CopiedTemplates,
    IReadOnlyList<string> Errors);
