using DesktopOps.Core.Deployment;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>从 UI 会话与清单参数组装部署阶段请求的输入。</summary>
public sealed record DeployStagePlanInput
{
    /// <summary>目标磁盘序号。</summary>
    public required int DiskNumber { get; init; }

    /// <summary>目标 Windows 分区号。</summary>
    public required int WindowsPartitionNumber { get; init; }

    /// <summary>ESP 分区号（UEFI 必需；Legacy 可为 null）。</summary>
    public int? EspPartitionNumber { get; init; }

    /// <summary>Windows 分区容量（字节，用于四要素确认串）。</summary>
    public required long WindowsPartitionSizeBytes { get; init; }

    /// <summary>Windows 分区卷标（构造判别串；null 回退为 WINDOWS）。</summary>
    public string? WindowsVolumeLabel { get; init; }

    /// <summary>install 映像索引。</summary>
    public required int InstallIndex { get; init; }

    /// <summary>安装介质根（空则由引擎在 PE 内自动探测）。</summary>
    public string? MediaRoot { get; init; }

    /// <summary>diskpart 模板根目录。</summary>
    public required string TemplatesRoot { get; init; }

    /// <summary>启用的离线驱动目录。</summary>
    public IReadOnlyList<string> DriverDirs { get; init; } = [];

    /// <summary>启用的离线补丁包。</summary>
    public IReadOnlyList<string> DriverPackages { get; init; } = [];

    /// <summary>共享 UNC（P4-C 已验证执行链参数）。</summary>
    public required string ShareUnc { get; init; }

    /// <summary>共享挂载盘符。</summary>
    public required string ShareLetter { get; init; }

    /// <summary>Windows 部署盘符。</summary>
    public required string WindowsLetter { get; init; }

    /// <summary>ESP 盘符。</summary>
    public required string EspLetter { get; init; }

    /// <summary>格式化卷标（diskpart 限制最长 11 字符）。</summary>
    public required string WindowsLabel { get; init; }

    /// <summary>引导固件模式；默认 Auto（引擎探测）。</summary>
    public DeployBootMode BootMode { get; init; } = DeployBootMode.Auto;

    /// <summary>是否在 unattend 中写入首次登录证据标记（SYSTEM onlogon 任务回写“已到桌面”）。</summary>
    public bool EmitFirstBootEvidence { get; init; }

    /// <summary>首登证据共享 UNC（可选；空则仅写新系统本地证据文件）。</summary>
    public string? FirstBootEvidenceShareUnc { get; init; }

    /// <summary>首登自清理动作清单（可选）。</summary>
    public DeploymentCleanup? FirstLogonCleanup { get; init; }
}

/// <summary>把 UI 输入组装为 <see cref="DeployStageRequest"/>；不执行任何探测或写操作。</summary>
public static class DeployStageRequestFactory
{
    private const long BytesPerGb = 1024L * 1024L * 1024L;

    /// <summary>组装部署阶段请求。</summary>
    /// <param name="input">输入。</param>
    /// <returns>部署阶段请求（确认串为空，仅用于 dry-run 计划）。</returns>
    /// <exception cref="ArgumentException">输入不足（容量小于 1 GB、索引非法、模板根为空等）。</exception>
    public static DeployStageRequest Create(DeployStagePlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.DiskNumber < 0)
        {
            throw new ArgumentException("磁盘序号不能为负数。", nameof(input));
        }

        if (input.WindowsPartitionNumber < 1)
        {
            throw new ArgumentException("Windows 分区号必须大于等于 1。", nameof(input));
        }

        if (input.EspPartitionNumber is < 0)
        {
            throw new ArgumentException("ESP 分区号不能为负数。", nameof(input));
        }

        if (input.WindowsPartitionSizeBytes < BytesPerGb)
        {
            throw new ArgumentException("目标 Windows 分区容量不足 1 GB，无法构造部署确认串。", nameof(input));
        }

        if (input.InstallIndex < 1)
        {
            throw new ArgumentException("install 索引必须大于等于 1。", nameof(input));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(input.TemplatesRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.ShareUnc);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.ShareLetter);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.WindowsLetter);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.EspLetter);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.WindowsLabel);

        return new DeployStageRequest
        {
            MediaRoot = input.MediaRoot?.Trim() ?? string.Empty,
            ShareUnc = input.ShareUnc.Trim(),
            ShareLetter = input.ShareLetter.Trim(),
            DiskNumber = input.DiskNumber,
            WindowsPartitionNumber = input.WindowsPartitionNumber,
            EspPartitionNumber = input.EspPartitionNumber ?? 0,
            BootMode = input.BootMode,
            WindowsCapacityGb = (int)(input.WindowsPartitionSizeBytes / BytesPerGb),
            Discriminator = DeployConfirmTokens.SanitizeDiscriminator(input.WindowsVolumeLabel),
            InstallIndex = input.InstallIndex,
            WindowsLetter = input.WindowsLetter.Trim(),
            EspLetter = input.EspLetter.Trim(),
            WindowsLabel = input.WindowsLabel.Trim(),
            TemplatesRoot = input.TemplatesRoot.Trim(),
            DriverDirs = input.DriverDirs,
            DriverPackages = input.DriverPackages,
            EmitFirstBootEvidence = input.EmitFirstBootEvidence,
            FirstBootEvidenceShareUnc = string.IsNullOrWhiteSpace(input.FirstBootEvidenceShareUnc)
                ? null
                : input.FirstBootEvidenceShareUnc.Trim(),
            FirstLogonCleanup = input.FirstLogonCleanup
        };
    }
}
