using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Deployment;

namespace DesktopOps.Infrastructure.Pe.Guided;

/// <summary>主机端（向导/界面）组装 PE 部署计划的输入参数。</summary>
public sealed record PeGuidedPlanInput
{
    /// <summary>运行模式。</summary>
    public PeGuidedMode Mode { get; init; } = PeGuidedMode.Manual;

    /// <summary>说明文本。</summary>
    public string? Description { get; init; }

    /// <summary>目标磁盘序号。</summary>
    public int DiskNumber { get; init; } = -1;

    /// <summary>目标 Windows 分区号。</summary>
    public int WindowsPartitionNumber { get; init; }

    /// <summary>ESP 分区号（Legacy 为 null）。</summary>
    public int? EspPartitionNumber { get; init; }

    /// <summary>目标 Windows 分区容量（字节；向下取整为 GB）。</summary>
    public long WindowsPartitionSizeBytes { get; init; }

    /// <summary>目标卷标（规整为四要素判别串；空回退 WINDOWS）。</summary>
    public string? WindowsVolumeLabel { get; init; }

    /// <summary>install 映像索引。</summary>
    public int InstallIndex { get; init; }

    /// <summary>引导固件模式。</summary>
    public DeployBootMode BootMode { get; init; } = DeployBootMode.Auto;

    /// <summary>安装介质根（空则 PE 内自动探测）。</summary>
    public string? MediaRoot { get; init; }

    /// <summary>共享 UNC（与共享盘符成对；空表示本地介质）。</summary>
    public string? ShareUnc { get; init; }

    /// <summary>共享挂载盘符。</summary>
    public string? ShareLetter { get; init; }

    /// <summary>Windows 部署盘符。</summary>
    public string? WindowsLetter { get; init; }

    /// <summary>ESP 盘符。</summary>
    public string? EspLetter { get; init; }

    /// <summary>格式化卷标（最长 11 字符）。</summary>
    public string? WindowsLabel { get; init; }

    /// <summary>离线驱动目录。</summary>
    public IReadOnlyList<string>? DriverDirs { get; init; }

    /// <summary>离线补丁包。</summary>
    public IReadOnlyList<string>? DriverPackages { get; init; }

    /// <summary>四要素主确认串（仅 auto 模式生效；不自动填充）。</summary>
    public string? ConfirmToken { get; init; }

    /// <summary>BCD 覆盖确认串（仅 auto 模式生效；不自动填充）。</summary>
    public string? BcdToken { get; init; }

    /// <summary>部署成功后自动重启（仅 auto 模式生效）。</summary>
    public bool RebootOnSuccess { get; init; }

    /// <summary>是否在 unattend 中写入首次登录证据标记（SYSTEM onlogon 任务回写“已到桌面”）。</summary>
    public bool EmitFirstBootEvidence { get; init; }
}

/// <summary>把向导/界面输入规整为 PE 部署计划；确认串不自动填充（fail-closed）。</summary>
public static class PeGuidedPlanFactory
{
    /// <summary>每 GB 字节数（与计划校验器一致）。</summary>
    public const long BytesPerGb = 1024L * 1024 * 1024;

    /// <summary>构造计划；结构校验仍由 <see cref="PeGuidedPlanValidator.Validate"/> 完成。</summary>
    /// <param name="input">输入参数。</param>
    /// <returns>计划。</returns>
    public static PeGuidedPlan Build(PeGuidedPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var auto = input.Mode == PeGuidedMode.Auto;
        var capacityGb = input.WindowsPartitionSizeBytes <= 0
            ? 0
            : (int)Math.Min(int.MaxValue, input.WindowsPartitionSizeBytes / BytesPerGb);
        return new PeGuidedPlan
        {
            Mode = input.Mode,
            Description = TrimOrNull(input.Description),
            DiskNumber = input.DiskNumber,
            WindowsPartitionNumber = input.WindowsPartitionNumber,
            EspPartitionNumber = input.EspPartitionNumber,
            WindowsCapacityGb = capacityGb,
            Discriminator = DeployConfirmTokens.SanitizeDiscriminator(input.WindowsVolumeLabel),
            InstallIndex = input.InstallIndex,
            BootMode = input.BootMode,
            MediaRoot = TrimOrEmpty(input.MediaRoot),
            ShareUnc = TrimOrEmpty(input.ShareUnc),
            ShareLetter = TrimOrEmpty(input.ShareLetter),
            WindowsLetter = DefaultIfBlank(input.WindowsLetter, "W:"),
            EspLetter = DefaultIfBlank(input.EspLetter, "S:"),
            WindowsLabel = DefaultIfBlank(input.WindowsLabel, "WINDOWS"),
            DriverDirs = CleanList(input.DriverDirs),
            DriverPackages = CleanList(input.DriverPackages),
            ConfirmToken = auto ? TrimOrNull(input.ConfirmToken) : null,
            BcdToken = auto ? TrimOrNull(input.BcdToken) : null,
            RebootOnSuccess = auto && input.RebootOnSuccess,
            EmitFirstBootEvidence = input.EmitFirstBootEvidence
        };
    }

    /// <summary>计算输入对应计划的四要素主确认串；判别串非法时返回 null。</summary>
    /// <param name="input">输入参数。</param>
    /// <returns>确认串；无法构造时为 null。</returns>
    public static string? TryBuildExpectedToken(PeGuidedPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return PeGuidedPlanValidator.TryBuildExpectedToken(Build(input));
    }

    /// <summary>
    /// auto 模式下按当前四要素自动补齐确认串（仅界面授权闭环使用：计划哈希 + 人工授权负责绑定；
    /// <see cref="Build"/> 本身仍不自动填充，保持库级 fail-closed）。
    /// </summary>
    /// <param name="input">输入参数。</param>
    /// <returns>补齐确认串后的输入（非 auto 模式原样返回）。</returns>
    public static PeGuidedPlanInput WithAutoTokens(PeGuidedPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Mode != PeGuidedMode.Auto)
        {
            return input;
        }

        var confirm = string.IsNullOrWhiteSpace(input.ConfirmToken)
            ? TryBuildExpectedToken(input)
            : input.ConfirmToken;
        var bcd = string.IsNullOrWhiteSpace(input.BcdToken)
            ? DeployConfirmTokens.BcdOverwriteToken
            : input.BcdToken;
        return input with { ConfirmToken = confirm, BcdToken = bcd };
    }

    private static string? TrimOrNull(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string TrimOrEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();

    private static string DefaultIfBlank(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string[] CleanList(IReadOnlyList<string>? values)
        => values is null
            ? []
            : values
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => item.Trim())
                .ToArray();
}
