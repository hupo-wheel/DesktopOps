using System.Globalization;

namespace DesktopOps.Core.Deployment;

/// <summary>拒绝规则分集；编号按分集独立分段，禁止跨集穿插混排。</summary>
public enum DeployRuleSegment
{
    /// <summary>通用集：适用 F/C/R 三方案。</summary>
    Common,

    /// <summary>方案 R 专属集。</summary>
    PlanR,

    /// <summary>制备阶段集（缓存、features、闸门）。</summary>
    Preparation
}

/// <summary>规则严重度。</summary>
public enum DeployRuleSeverity
{
    /// <summary>违反即阻断。</summary>
    Blocked,

    /// <summary>仅警告，不阻断。</summary>
    Warning,

    /// <summary>说明性要求。</summary>
    Informational
}

/// <summary>规则评估结论。</summary>
public enum DeployRuleOutcome
{
    /// <summary>通过。</summary>
    Pass,

    /// <summary>警告（不阻断）。</summary>
    Warning,

    /// <summary>阻断。</summary>
    Blocked,

    /// <summary>本阶段不评估（执行前复核项）。</summary>
    NotEvaluated
}

/// <summary>单条拒绝规则。</summary>
/// <param name="Id">规则编号（分集内独立编号）。</param>
/// <param name="Segment">所属分集。</param>
/// <param name="Severity">严重度。</param>
/// <param name="Title">规则标题。</param>
public sealed record DeployRule(
    string Id,
    DeployRuleSegment Segment,
    DeployRuleSeverity Severity,
    string Title);

/// <summary>单条规则的评估结果。</summary>
/// <param name="Rule">规则。</param>
/// <param name="Outcome">结论。</param>
/// <param name="Message">说明。</param>
public sealed record DeployRuleEvaluation(
    DeployRule Rule,
    DeployRuleOutcome Outcome,
    string Message);

/// <summary>规则目录：三个分集各自连续编号。</summary>
public static class DeployRuleCatalog
{
    /// <summary>通用集 C01-C08。</summary>
    public static IReadOnlyList<DeployRule> Common { get; } =
    [
        new("C01", DeployRuleSegment.Common, DeployRuleSeverity.Blocked, "目标主机必须显式指定且非本机"),
        new("C02", DeployRuleSegment.Common, DeployRuleSeverity.Blocked, "目标磁盘必须为 GPT 且系统以 UEFI 启动"),
        new("C03", DeployRuleSegment.Common, DeployRuleSeverity.Blocked, "目标磁盘必须在线且可写"),
        new("C04", DeployRuleSegment.Common, DeployRuleSeverity.Blocked, "目标磁盘为当前运行系统盘：规划态仅警告，执行态（WinPE）阻断"),
        new("C05", DeployRuleSegment.Common, DeployRuleSeverity.Blocked, "Windows 分区容量不得低于清单下限"),
        new("C06", DeployRuleSegment.Common, DeployRuleSeverity.Informational, "映像格式 wim/esd 均可由 /Apply-Image 直接应用"),
        new("C07", DeployRuleSegment.Common, DeployRuleSeverity.Blocked, "执行前必须提供四要素方案 R 主确认串"),
        new("C08", DeployRuleSegment.Common, DeployRuleSeverity.Blocked, "缓存命中必须通过元数据与实际文件哈希双重校验"),
        new("C09", DeployRuleSegment.Common, DeployRuleSeverity.Blocked, "CLI 必须以管理员运行并以 DISM 为索引主路径：非提权硬阻断（退出码 2），禁止 XML 回退冒充主路径")
    ];

    /// <summary>方案 R 专属集 R01-R06。</summary>
    public static IReadOnlyList<DeployRule> PlanR { get; } =
    [
        new("R01", DeployRuleSegment.PlanR, DeployRuleSeverity.Blocked, "恰好唯一合法 ESP 才自动采用；0 个阻断；多个必须用户指定"),
        new("R02", DeployRuleSegment.PlanR, DeployRuleSeverity.Blocked, "选定 ESP 必须写入部署计划，执行前复测一致"),
        new("R03", DeployRuleSegment.PlanR, DeployRuleSeverity.Warning, "保留布局必须存在 MSR 分区"),
        new("R04", DeployRuleSegment.PlanR, DeployRuleSeverity.Warning, "恢复分区应紧邻 Windows 分区且满足最小空间"),
        new("R05", DeployRuleSegment.PlanR, DeployRuleSeverity.Blocked, "BCD 覆盖风险必须提供 CNG 签名的 BCDSIG-v1 授权信封（绑定计划哈希，旧静态口令已废弃）"),
        new("R06", DeployRuleSegment.PlanR, DeployRuleSeverity.Blocked, "方案 R 主确认串必须为 DEPLOY-R-<disk>-<part>-<labelOrSn>-<gb> 四要素")
    ];

    /// <summary>制备阶段集 P01-P06。</summary>
    public static IReadOnlyList<DeployRule> Preparation { get; } =
    [
        new("P01", DeployRuleSegment.Preparation, DeployRuleSeverity.Blocked, "ISO 只读挂载必须 finally 卸载，禁止残留"),
        new("P02", DeployRuleSegment.Preparation, DeployRuleSeverity.Informational, "wimcache 以 ISO SHA256 为键，ISO 变化即整条失效重建"),
        new("P03", DeployRuleSegment.Preparation, DeployRuleSeverity.Blocked, "缓存盘空间不足必须阻断并提示所需空间"),
        new("P04", DeployRuleSegment.Preparation, DeployRuleSeverity.Warning, "features 仅 NetFx3：缺源跳过并警告，禁止联网下载"),
        new("P05", DeployRuleSegment.Preparation, DeployRuleSeverity.Warning, "MCT 加密 esd 不支持离线挂载：NetFx3 跳过并进入人工待办"),
        new("P06", DeployRuleSegment.Preparation, DeployRuleSeverity.Blocked, "破坏性操作必须走三重闸门（dry-run 与 allow-mutations 互斥）")
    ];

    /// <summary>全部分集（按 Common → PlanR → Preparation 连续排列）。</summary>
    public static IReadOnlyList<DeployRule> All { get; } =
        [.. Common, .. PlanR, .. Preparation];
}

/// <summary>规则评估输入；默认值对应方案 R 规划态（dry-run）的典型通过场景。</summary>
public sealed record DeployRuleInputs
{
    /// <summary>目标主机显式且非本机。</summary>
    public bool TargetExplicitNonLocal { get; init; } = true;

    /// <summary>系统以 UEFI 启动。</summary>
    public bool IsUefi { get; init; } = true;

    /// <summary>目标磁盘为 GPT。</summary>
    public bool DiskIsGpt { get; init; } = true;

    /// <summary>目标磁盘在线且可写。</summary>
    public bool DiskOnlineWritable { get; init; } = true;

    /// <summary>目标磁盘为当前运行系统盘。</summary>
    public bool TargetIsRunningSystem { get; init; }

    /// <summary>是否规划态（dry-run）。</summary>
    public bool PlanMode { get; init; } = true;

    /// <summary>Windows 分区容量（字节）。</summary>
    public long WindowsPartitionSizeBytes { get; init; } = 128L * 1024 * 1024 * 1024;

    /// <summary>Windows 分区容量下限（字节）。</summary>
    public long WindowsMinimumSizeBytes { get; init; } = P4CDeployPolicy.WindowsMinimumSizeGb * 1024L * 1024 * 1024;

    /// <summary>映像格式。</summary>
    public ImageFileFormat Format { get; init; } = ImageFileFormat.Wim;

    /// <summary>ESP 决策。</summary>
    public EspSelectionKind EspDecision { get; init; } = EspSelectionKind.AutoSelected;

    /// <summary>MSR 分区存在。</summary>
    public bool MsrPresent { get; init; } = true;

    /// <summary>恢复分区存在。</summary>
    public bool RecoveryPresent { get; init; } = true;

    /// <summary>恢复分区紧邻 Windows 分区。</summary>
    public bool RecoveryAdjacentToWindows { get; init; } = true;

    /// <summary>恢复分区容量（字节）。</summary>
    public long? RecoverySizeBytes { get; init; } = 1024L * 1024 * 1024;

    /// <summary>恢复分区可用空间（字节）。</summary>
    public long? RecoveryFreeBytes { get; init; } = 600L * 1024 * 1024;

    /// <summary>恢复分区容量下限（字节）。</summary>
    public long RecoveryMinimumSizeBytes { get; init; } = P4CDeployPolicy.RecoveryMinimumSizeMb * 1024L * 1024;

    /// <summary>恢复分区最小可用空间（字节）。</summary>
    public long RecoveryMinimumFreeBytes { get; init; } = P4CDeployPolicy.RecoveryMinimumFreeMb * 1024L * 1024;

    /// <summary>缓存状态。</summary>
    public ImageCacheState CacheState { get; init; } = ImageCacheState.Miss;

    /// <summary>缓存所需空间（字节）。</summary>
    public long CacheRequiredBytes { get; init; }

    /// <summary>ISO 卸载在 finally 中保证。</summary>
    public bool IsoUnmountGuaranteed { get; init; } = true;

    /// <summary>features 缺源（跳过不阻断）。</summary>
    public bool FeaturesMissingSource { get; init; }

    /// <summary>features 因 esd 格式不支持离线挂载而跳过。</summary>
    public bool FeaturesRequireOfflineSkip { get; init; }

    /// <summary>已提供方案 R 主确认串。</summary>
    public bool ConfirmTokenProvided { get; init; }

    /// <summary>已提供 BCD 覆盖确认串。</summary>
    public bool BcdOverwriteProvided { get; init; }

    /// <summary>三重闸门已满足（dry-run 或已授权）。</summary>
    public bool TripleGateSatisfied { get; init; } = true;

    /// <summary>已以管理员身份运行（DISM 主路径可用）。</summary>
    public bool IsElevated { get; init; } = true;
}

/// <summary>按分集顺序评估全部拒绝规则。</summary>
public static class DeployRuleEvaluator
{
    /// <summary>评估规则。</summary>
    /// <param name="inputs">评估输入。</param>
    /// <returns>与 <see cref="DeployRuleCatalog.All"/> 一一对应的评估结果。</returns>
    public static IReadOnlyList<DeployRuleEvaluation> Evaluate(DeployRuleInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        return DeployRuleCatalog.All
            .Select(rule => EvaluateRule(rule, inputs))
            .ToArray();
    }

    /// <summary>是否存在阻断结论。</summary>
    /// <param name="evaluations">评估结果。</param>
    /// <returns>存在 Blocked 时为 true。</returns>
    public static bool IsBlocked(IReadOnlyList<DeployRuleEvaluation> evaluations)
    {
        ArgumentNullException.ThrowIfNull(evaluations);
        return evaluations.Any(item => item.Outcome == DeployRuleOutcome.Blocked);
    }

    private static DeployRuleEvaluation EvaluateRule(DeployRule rule, DeployRuleInputs inputs) => rule.Id switch
    {
        "C01" => Verdict(
            rule,
            inputs.TargetExplicitNonLocal,
            "目标主机已显式指定且非本机。",
            "必须显式指定远程目标主机，禁止本机与默认目标。"),
        "C02" => Verdict(
            rule,
            inputs.IsUefi && inputs.DiskIsGpt,
            "系统以 UEFI 启动且目标磁盘为 GPT。",
            "目标磁盘必须为 GPT 且系统以 UEFI 启动。"),
        "C03" => Verdict(
            rule,
            inputs.DiskOnlineWritable,
            "目标磁盘在线且可写。",
            "目标磁盘离线或只读。"),
        "C04" => EvaluateRunningSystem(rule, inputs),
        "C05" => Verdict(
            rule,
            inputs.WindowsPartitionSizeBytes >= inputs.WindowsMinimumSizeBytes,
            string.Create(
                CultureInfo.InvariantCulture,
                $"Windows 分区 {inputs.WindowsPartitionSizeBytes / (1024d * 1024 * 1024):0.#} GB，满足下限 {inputs.WindowsMinimumSizeBytes / (1024d * 1024 * 1024):0} GB。"),
            "Windows 分区容量低于下限。"),
        "C06" => new DeployRuleEvaluation(
            rule,
            DeployRuleOutcome.Pass,
            inputs.Format == ImageFileFormat.Wim
                ? "install.wim：/Apply-Image 直接应用。"
                : "install.esd：/Apply-Image 官方支持直接应用，与 wim 一视同仁。"),
        "C07" => inputs.PlanMode
            ? new DeployRuleEvaluation(rule, DeployRuleOutcome.NotEvaluated, "执行前需输入四要素主确认串。")
            : Verdict(rule, inputs.ConfirmTokenProvided, "四要素主确认串已提供。", "缺少四要素主确认串。"),
        "C08" => EvaluateCacheIntegrity(rule, inputs),
        "R01" => EvaluateEsp(rule, inputs),
        "R02" => new DeployRuleEvaluation(
            rule,
            DeployRuleOutcome.NotEvaluated,
            "执行前复测选定 ESP 的磁盘序号/分区号/容量，与部署计划不一致即阻断。"),
        "R03" => VerdictWarning(
            rule,
            inputs.MsrPresent,
            "MSR 分区存在。",
            "未发现 MSR：保留布局假设不成立，建议改用 F/C 或人工确认。"),
        "R04" => EvaluateRecovery(rule, inputs),
        "R05" => inputs.PlanMode
            ? new DeployRuleEvaluation(rule, DeployRuleOutcome.NotEvaluated, "执行前需提供 CNG 签发的 BCDSIG-v1 签名授权信封（绑定计划哈希/目标/作业，有效期上限按信任锚：人工 10 分钟、无人值守 45 分钟）。")
            : Verdict(rule, inputs.BcdOverwriteProvided, "BCD 签名授权信封已提供并通过验签。", "缺少或无效的 BCDSIG-v1 签名授权信封。"),
        "R06" => inputs.PlanMode
            ? new DeployRuleEvaluation(rule, DeployRuleOutcome.NotEvaluated, "执行前校验四要素主确认串与磁盘/分区/卷标/容量完全一致。")
            : Verdict(rule, inputs.ConfirmTokenProvided, "四要素主确认串已校验。", "缺少或校验失败的四要素主确认串。"),
        "P01" => Verdict(
            rule,
            inputs.IsoUnmountGuaranteed,
            "ISO 挂载在 finally 中卸载并复测无残留。",
            "ISO 挂载未保证 finally 卸载。"),
        "P02" => new DeployRuleEvaluation(
            rule,
            DeployRuleOutcome.Pass,
            "缓存键取 ISO 自生成 SHA256；ISO 变化即整条缓存失效重建。"),
        "P03" => inputs.CacheState == ImageCacheState.SpaceBlocked
            ? new DeployRuleEvaluation(
                rule,
                DeployRuleOutcome.Blocked,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"缓存盘空间不足：需要 {inputs.CacheRequiredBytes / (1024d * 1024 * 1024):0.#} GB。"))
            : new DeployRuleEvaluation(rule, DeployRuleOutcome.Pass, "缓存盘空间满足（或无需缓存写入）。"),
        "P04" => VerdictWarningNotBlocking(
            rule,
            inputs.FeaturesMissingSource,
            "NetFx3 缺源：跳过并进入人工待办（不阻断；禁止联网下载）。",
            "NetFx3 源位于 sources\\sxs，可供离线启用。"),
        "P05" => VerdictWarningNotBlocking(
            rule,
            inputs.FeaturesRequireOfflineSkip,
            "esd 格式不支持离线挂载：NetFx3 跳过并进入人工待办（不阻断、不转换、不联网）。",
            "wim 格式支持离线启用 NetFx3。"),
        "P06" => Verdict(
            rule,
            inputs.TripleGateSatisfied,
            "三重闸门满足：规划态 dry-run 零写盘。",
            "未满足三重闸门。"),
        "C09" => Verdict(
            rule,
            inputs.IsElevated,
            "已以管理员身份运行：DISM 索引为主路径。",
            "未以管理员运行：硬阻断（退出码 2）；禁止用 XML 回退结果冒充 DISM 主路径。"),
        _ => throw new InvalidOperationException("未实现的规则：" + rule.Id)
    };

    private static DeployRuleEvaluation EvaluateRunningSystem(DeployRule rule, DeployRuleInputs inputs)
    {
        if (!inputs.TargetIsRunningSystem)
        {
            return new DeployRuleEvaluation(rule, DeployRuleOutcome.Pass, "目标磁盘不是当前运行系统盘。");
        }

        return inputs.PlanMode
            ? new DeployRuleEvaluation(
                rule,
                DeployRuleOutcome.Warning,
                "规划态：目标为当前运行系统盘，仅警告（在线探测无法区分 PE 目标）；执行态在 WinPE 中此规则将阻断。")
            : new DeployRuleEvaluation(rule, DeployRuleOutcome.Blocked, "执行态禁止对当前运行系统盘部署。");
    }

    private static DeployRuleEvaluation EvaluateCacheIntegrity(DeployRule rule, DeployRuleInputs inputs)
        => inputs.CacheState switch
        {
            ImageCacheState.Valid => new DeployRuleEvaluation(
                rule,
                DeployRuleOutcome.Pass,
                "缓存命中且元数据与实际文件哈希校验一致。"),
            ImageCacheState.Invalid => new DeployRuleEvaluation(
                rule,
                DeployRuleOutcome.Blocked,
                "缓存条目校验失败：元数据或实际文件哈希不一致，必须整条重建。"),
            _ => new DeployRuleEvaluation(
                rule,
                DeployRuleOutcome.NotEvaluated,
                "当前无缓存条目；导入时将执行元数据与实际文件哈希校验。")
        };

    private static DeployRuleEvaluation EvaluateEsp(DeployRule rule, DeployRuleInputs inputs)
        => inputs.EspDecision switch
        {
            EspSelectionKind.AutoSelected => new DeployRuleEvaluation(
                rule,
                DeployRuleOutcome.Pass,
                "恰好唯一合法 ESP，自动采用。"),
            EspSelectionKind.UserSelected => new DeployRuleEvaluation(
                rule,
                DeployRuleOutcome.Pass,
                "多个合法 ESP 中由用户显式指定。"),
            EspSelectionKind.NeedsUserSelection => new DeployRuleEvaluation(
                rule,
                DeployRuleOutcome.Blocked,
                "存在多个合法 ESP：禁止自动挑选，需用户指定后重跑计划。"),
            _ => new DeployRuleEvaluation(
                rule,
                DeployRuleOutcome.Blocked,
                "未发现合法 ESP：方案 R 无法继续。")
        };

    private static DeployRuleEvaluation EvaluateRecovery(DeployRule rule, DeployRuleInputs inputs)
    {
        if (!inputs.RecoveryPresent)
        {
            return new DeployRuleEvaluation(rule, DeployRuleOutcome.Warning, "未发现恢复分区：WinRE 需后续人工处理。");
        }

        if (!inputs.RecoveryAdjacentToWindows)
        {
            return new DeployRuleEvaluation(rule, DeployRuleOutcome.Warning, "恢复分区未紧邻 Windows 分区：请人工确认恢复环境可用性。");
        }

        if (inputs.RecoverySizeBytes is { } size && size < inputs.RecoveryMinimumSizeBytes)
        {
            return new DeployRuleEvaluation(
                rule,
                DeployRuleOutcome.Warning,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"恢复分区容量 {size / (1024d * 1024 * 1024):0.##} GB 低于建议值 {inputs.RecoveryMinimumSizeBytes / (1024d * 1024 * 1024):0.##} GB。"));
        }

        if (inputs.RecoveryFreeBytes is { } free && free < inputs.RecoveryMinimumFreeBytes)
        {
            return new DeployRuleEvaluation(
                rule,
                DeployRuleOutcome.Warning,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"恢复分区可用空间 {free / (1024d * 1024 * 1024):0.##} GB 低于建议值 {inputs.RecoveryMinimumFreeBytes / (1024d * 1024):0} MB。"));
        }

        return new DeployRuleEvaluation(rule, DeployRuleOutcome.Pass, "恢复分区紧邻 Windows 分区且空间满足。");
    }

    private static DeployRuleEvaluation Verdict(DeployRule rule, bool passed, string passMessage, string failMessage)
        => new(rule, passed ? DeployRuleOutcome.Pass : DeployRuleOutcome.Blocked, passed ? passMessage : failMessage);

    private static DeployRuleEvaluation VerdictWarning(DeployRule rule, bool passed, string passMessage, string warningMessage)
        => new(rule, passed ? DeployRuleOutcome.Pass : DeployRuleOutcome.Warning, passed ? passMessage : warningMessage);

    private static DeployRuleEvaluation VerdictWarningNotBlocking(
        DeployRule rule,
        bool warningCondition,
        string warningMessage,
        string passMessage)
        => new(rule, warningCondition ? DeployRuleOutcome.Warning : DeployRuleOutcome.Pass, warningCondition ? warningMessage : passMessage);
}
