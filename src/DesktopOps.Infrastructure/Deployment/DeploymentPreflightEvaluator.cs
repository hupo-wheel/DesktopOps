using System.Globalization;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>预检严重级别。</summary>
public enum PreflightSeverity
{
    /// <summary>通过。</summary>
    Pass,

    /// <summary>警告（可继续，但需要用户留意）。</summary>
    Warning,

    /// <summary>阻断（必须修复后才能继续）。</summary>
    Fail
}

/// <summary>一条预检结果。</summary>
/// <param name="Id">检查项标识。</param>
/// <param name="Title">检查项名称（新手可读）。</param>
/// <param name="Severity">严重级别。</param>
/// <param name="Message">结果说明。</param>
/// <param name="FixHint">失败时的修复动作提示（可空）。</param>
public sealed record PreflightCheck(
    string Id,
    string Title,
    PreflightSeverity Severity,
    string Message,
    string? FixHint);

/// <summary>预检输入事实（由界面/服务层采集，只读）。</summary>
public sealed record DeploymentPreflightFacts
{
    /// <summary>当前进程是否已提权。</summary>
    public required bool IsElevated { get; init; }

    /// <summary>系统版本 Build 号（Windows 10 1809+ 为 17763 起）。</summary>
    public int OsBuildNumber { get; init; }

    /// <summary>是否已获取并校验系统镜像。</summary>
    public bool ImageAcquired { get; init; }

    /// <summary>镜像 SHA256 是否为 64 位十六进制。</summary>
    public bool ImageSha256Valid { get; init; }

    /// <summary>目标分区是否已就绪。</summary>
    public bool TargetReady { get; init; }

    /// <summary>目标分区的说明或缺失原因。</summary>
    public string? TargetMessage { get; init; }

    /// <summary>是否已填写安装环境（FirPE 载体）路径。</summary>
    public bool CarrierPathProvided { get; init; }

    /// <summary>安装环境路径是否存在。</summary>
    public bool CarrierPathExists { get; init; }

    /// <summary>是否已填写临时安装文件（暂存）目录。</summary>
    public bool StagingDirectoryProvided { get; init; }

    /// <summary>暂存目录是否位于系统盘。</summary>
    public bool StagingOnSystemDrive { get; init; }

    /// <summary>暂存目录所在盘的可用字节数（未知为 null）。</summary>
    public long? StagingFreeBytes { get; init; }

    /// <summary>完成准备所需的最小字节数（未知为 null）。</summary>
    public long? RequiredStagingBytes { get; init; }

    /// <summary>是否已存在待执行的一次性 PE 启动项。</summary>
    public bool PendingBootSequence { get; init; }

    /// <summary>引导配置（ramdiskoptions 等）是否被其他目标占用。</summary>
    public bool BootConflict { get; init; }

    /// <summary>是否检测到上次安装留下的结果标记。</summary>
    public bool ExistingResultMarker { get; init; }

    /// <summary>是否为虚拟机环境（虚拟机跳过全部驱动流程）。</summary>
    public bool IsVirtualMachine { get; init; }

    /// <summary>虚拟机平台名称（可选）。</summary>
    public string? VirtualMachinePlatform { get; init; }

    /// <summary>存储控制器是否需要阵列驱动（Intel VMD / AMD RAID）。</summary>
    public bool StorageDriverRequired { get; init; }

    /// <summary>阵列/VMD 所需驱动是否已从备份中找到。</summary>
    public bool StorageDriverAvailable { get; init; }

    /// <summary>存储控制器名称（显示用）。</summary>
    public string? StorageControllerName { get; init; }
}

/// <summary>部署前预检评估器（纯函数，只读，不产生任何写操作）。</summary>
public static class DeploymentPreflightEvaluator
{
    /// <summary>最低支持的 Windows 10 版本 Build（1809）。</summary>
    public const int MinimumOsBuild = 17763;

    /// <summary>逐项评估预检。</summary>
    /// <param name="facts">输入事实。</param>
    /// <returns>预检结果列表（顺序固定）。</returns>
    public static IReadOnlyList<PreflightCheck> Evaluate(DeploymentPreflightFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return
        [
            CheckAdmin(facts),
            CheckOs(facts),
            CheckImage(facts),
            CheckTarget(facts),
            CheckDrivers(facts),
            CheckCarrier(facts),
            CheckStaging(facts),
            CheckBoot(facts),
            CheckResidual(facts)
        ];
    }

    private static PreflightCheck CheckAdmin(DeploymentPreflightFacts facts)
        => facts.IsElevated
            ? new("admin", "管理员权限", PreflightSeverity.Pass, "已以管理员身份运行。", null)
            : new(
                "admin",
                "管理员权限",
                PreflightSeverity.Fail,
                "当前不是以管理员身份运行。",
                "请关闭程序，右键选择“以管理员身份运行”后再试。");

    private static PreflightCheck CheckOs(DeploymentPreflightFacts facts)
    {
        var build = facts.OsBuildNumber;
        if (build <= 0)
        {
            return new("os", "系统版本", PreflightSeverity.Warning,
                "无法读取系统版本号；若为 Windows 10 1809 及以上通常可以继续。", null);
        }

        return build >= MinimumOsBuild
            ? new("os", "系统版本", PreflightSeverity.Pass,
                string.Create(CultureInfo.InvariantCulture, $"当前系统版本受支持（Build {build}）。"), null)
            : new("os", "系统版本", PreflightSeverity.Fail,
                string.Create(CultureInfo.InvariantCulture, $"当前系统版本过低（Build {build}），需要 Windows 10 1809（Build {MinimumOsBuild}）或更高版本。"),
                "本工具不支持在此系统上执行闭环重装。");
    }

    private static PreflightCheck CheckImage(DeploymentPreflightFacts facts)
    {
        if (!facts.ImageAcquired)
        {
            return new("image", "系统镜像", PreflightSeverity.Fail,
                "还没有获取系统镜像。", "请回到「选系统」完成镜像获取与校验。");
        }

        return facts.ImageSha256Valid
            ? new("image", "系统镜像", PreflightSeverity.Pass, "系统镜像已获取并通过校验。", null)
            : new("image", "系统镜像", PreflightSeverity.Fail,
                "系统镜像的校验码无效，可能文件不完整。", "请回到「选系统」重新获取镜像。");
    }

    private static PreflightCheck CheckTarget(DeploymentPreflightFacts facts)
        => facts.TargetReady
            ? new("target", "安装位置", PreflightSeverity.Pass,
                facts.TargetMessage ?? "已选定要安装到的分区。", null)
            : new("target", "安装位置", PreflightSeverity.Fail,
                string.IsNullOrWhiteSpace(facts.TargetMessage) ? "还没有选定要安装到的分区。" : facts.TargetMessage!,
                "请回到「装到哪」完成磁盘探测并选定分区。");

    private static PreflightCheck CheckDrivers(DeploymentPreflightFacts facts)
    {
        if (facts.IsVirtualMachine)
        {
            var platform = string.IsNullOrWhiteSpace(facts.VirtualMachinePlatform)
                ? "虚拟机"
                : facts.VirtualMachinePlatform;
            return new("drivers", "驱动与存储控制器", PreflightSeverity.Pass,
                "检测到虚拟机环境（" + platform + "）：将跳过全部驱动相关步骤。", null);
        }

        if (!facts.StorageDriverRequired)
        {
            var name = string.IsNullOrWhiteSpace(facts.StorageControllerName)
                ? string.Empty
                : "（" + facts.StorageControllerName + "）";
            return new("drivers", "驱动与存储控制器", PreflightSeverity.Pass,
                "存储控制器无需额外阵列驱动" + name + "；将自动备份当前系统驱动，"
                + "若备份中含 Intel RST/VMD 或 AMD RAID 驱动，会一并离线注入新系统（双模式防护：日后 BIOS 改回阵列模式也能启动）。",
                null);
        }

        if (facts.StorageDriverAvailable)
        {
            var name = string.IsNullOrWhiteSpace(facts.StorageControllerName)
                ? "Intel VMD / AMD RAID"
                : facts.StorageControllerName;
            return new("drivers", "驱动与存储控制器", PreflightSeverity.Pass,
                "检测到 " + name + "：已从当前系统驱动备份中找到匹配阵列驱动，将注入 PE 启动镜像与新系统。", null);
        }

        return new("drivers", "驱动与存储控制器", PreflightSeverity.Fail,
            "检测到 " + (facts.StorageControllerName ?? "Intel VMD / AMD RAID") + "，但备份中未找到匹配阵列驱动；PE 可能无法识别目标磁盘。",
            "请先在当前系统安装对应的 Intel VMD / AMD RAID 驱动，或在 BIOS 中切换 AHCI 后重试。");
    }

    private static PreflightCheck CheckCarrier(DeploymentPreflightFacts facts)
    {
        if (!facts.CarrierPathProvided)
        {
            return new("carrier", "安装环境", PreflightSeverity.Fail,
                "还没有指定 FirPE 安装环境。", "请填写 FirPE 安装源（解压目录或 ISO 文件）。");
        }

        return facts.CarrierPathExists
            ? new("carrier", "安装环境", PreflightSeverity.Pass, "已找到 FirPE 安装环境。", null)
            : new("carrier", "安装环境", PreflightSeverity.Fail,
                "找不到指定的 FirPE 安装环境文件。", "请检查路径是否正确，或重新选择 FirPE 来源。");
    }

    private static PreflightCheck CheckStaging(DeploymentPreflightFacts facts)
    {
        if (!facts.StagingDirectoryProvided)
        {
            return new("staging", "临时安装文件", PreflightSeverity.Fail,
                "还没有指定临时安装文件目录。", "请使用默认的 C:\\DesktopOpsPE，或选择其他系统盘目录。");
        }

        if (!facts.StagingOnSystemDrive)
        {
            return new("staging", "临时安装文件", PreflightSeverity.Fail,
                "临时安装文件目录不在系统盘。", "请把目录改到系统盘（如 C:\\DesktopOpsPE）。");
        }

        if (facts.StagingFreeBytes is long free && facts.RequiredStagingBytes is long required && free < required)
        {
            return new("staging", "临时安装文件", PreflightSeverity.Fail,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"系统盘空间不足：可用 {free / (1024d * 1024 * 1024):F1} GB，至少需要 {required / (1024d * 1024 * 1024):F1} GB。"),
                "请清理系统盘空间，或更换暂存目录后重试。");
        }

        return new("staging", "临时安装文件", PreflightSeverity.Pass, "临时安装文件目录可用。", null);
    }

    private static PreflightCheck CheckBoot(DeploymentPreflightFacts facts)
    {
        if (facts.BootConflict)
        {
            return new("boot", "开机启动项", PreflightSeverity.Fail,
                "开机启动项被其他程序占用，本程序不会擅自覆盖。",
                "在“高级设置”中勾选“覆盖冲突”后重试，或先取消其他程序的引导设置。");
        }

        return facts.PendingBootSequence
            ? new("boot", "开机启动项", PreflightSeverity.Warning,
                "检测到已有一个待执行的一次性启动项。",
                "如果是本程序之前设置的，可直接继续；否则请先取消它。")
            : new("boot", "开机启动项", PreflightSeverity.Pass, "开机启动项正常。", null);
    }

    private static PreflightCheck CheckResidual(DeploymentPreflightFacts facts)
        => facts.ExistingResultMarker
            ? new("residual", "上次安装记录", PreflightSeverity.Warning,
                "检测到上次安装留下的结果文件。",
                "如确认要重新安装，可继续；完成后会覆盖旧记录。")
            : new("residual", "上次安装记录", PreflightSeverity.Pass, "未发现残留的安装记录。", null);
}
