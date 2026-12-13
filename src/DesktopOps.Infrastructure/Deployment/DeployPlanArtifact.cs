namespace DesktopOps.Infrastructure.Deployment;

/// <summary>部署计划中的目标磁盘与分区段。</summary>
/// <param name="DiskNumber">磁盘序号。</param>
/// <param name="WindowsPartitionNumber">Windows 分区号。</param>
/// <param name="EspPartitionNumber">ESP 分区号（Legacy 为 null）。</param>
/// <param name="WindowsCapacityGb">分区容量（GB，向整取）。</param>
/// <param name="Discriminator">主确认串判别串。</param>
public sealed record DeployPlanTargetRecord(
    int DiskNumber,
    int WindowsPartitionNumber,
    int? EspPartitionNumber,
    int WindowsCapacityGb,
    string Discriminator);

/// <summary>部署计划中的镜像段。</summary>
/// <param name="FileName">镜像文件名。</param>
/// <param name="CachePath">缓存文件完整路径。</param>
/// <param name="Sha256">镜像 SHA-256。</param>
/// <param name="Index">选中映像索引。</param>
public sealed record DeployPlanImageRecord(
    string FileName,
    string CachePath,
    string Sha256,
    int Index);

/// <summary>部署计划中的单步记录。</summary>
/// <param name="StepId">步骤编号。</param>
/// <param name="Title">步骤标题。</param>
/// <param name="Outcome">状态（Planned/Executed/Skipped/NotEvaluated/Blocked/Failed）。</param>
/// <param name="CommandLine">命令或动作审计文本。</param>
/// <param name="Message">说明。</param>
public sealed record DeployPlanStepRecord(
    string StepId,
    string Title,
    string Outcome,
    string CommandLine,
    string? Message);

/// <summary>落盘的部署计划工件（dry-run 证据，不含任何凭据）。</summary>
/// <param name="SchemaVersion">工件版本。</param>
/// <param name="PlanId">计划编号。</param>
/// <param name="GeneratedAtUtc">生成时间（UTC）。</param>
/// <param name="DryRun">是否 dry-run（本阶段恒为 true）。</param>
/// <param name="Blocked">是否存在阻断。</param>
/// <param name="BlockedReasons">阻断原因。</param>
/// <param name="Target">目标段。</param>
/// <param name="Image">镜像段。</param>
/// <param name="DriverDirs">启用的驱动目录。</param>
/// <param name="DriverPackages">启用的补丁包。</param>
/// <param name="Steps">步骤链。</param>
public sealed record DeployPlanArtifact(
    int SchemaVersion,
    string PlanId,
    DateTimeOffset GeneratedAtUtc,
    bool DryRun,
    bool Blocked,
    IReadOnlyList<string> BlockedReasons,
    DeployPlanTargetRecord Target,
    DeployPlanImageRecord Image,
    IReadOnlyList<string> DriverDirs,
    IReadOnlyList<string> DriverPackages,
    IReadOnlyList<DeployPlanStepRecord> Steps);

/// <summary>把引擎报告组装为工件，并合并 App 侧附加阻断（如启用的驱动路径不存在）。</summary>
public static class DeployPlanArtifactFactory
{
    /// <summary>当前工件版本。</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>组装工件。</summary>
    /// <param name="report">引擎阶段报告（dry-run）。</param>
    /// <param name="target">目标段。</param>
    /// <param name="image">镜像段。</param>
    /// <param name="driverDirs">启用的驱动目录。</param>
    /// <param name="driverPackages">启用的补丁包。</param>
    /// <param name="extraBlockedReasons">App 侧附加阻断原因。</param>
    /// <returns>工件。</returns>
    public static DeployPlanArtifact Create(
        StageReport report,
        DeployPlanTargetRecord target,
        DeployPlanImageRecord image,
        IReadOnlyList<string> driverDirs,
        IReadOnlyList<string> driverPackages,
        IReadOnlyList<string> extraBlockedReasons)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(driverDirs);
        ArgumentNullException.ThrowIfNull(driverPackages);
        ArgumentNullException.ThrowIfNull(extraBlockedReasons);

        var reasons = report.BlockedReasons.Concat(extraBlockedReasons).ToArray();
        var steps = report.Steps
            .Select(step => new DeployPlanStepRecord(
                step.StepId,
                step.Title,
                step.Outcome.ToString(),
                step.CommandLine,
                step.Message))
            .ToArray();
        return new DeployPlanArtifact(
            CurrentSchemaVersion,
            report.PlanId,
            report.GeneratedAtUtc,
            report.DryRun,
            report.Blocked || reasons.Length > 0,
            reasons,
            target,
            image,
            driverDirs,
            driverPackages,
            steps);
    }
}
