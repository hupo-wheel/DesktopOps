using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Manifests.P4C;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.App.Services;

/// <summary>一次部署计划生成结果。</summary>
/// <param name="Artifact">工件。</param>
/// <param name="ArtifactPath">工件 JSON 路径。</param>
public sealed record DeployPlanResult(DeployPlanArtifact Artifact, string ArtifactPath);

/// <summary>向导会话 → 部署阶段 dry-run 计划（零写盘，不触碰目标磁盘）。</summary>
public sealed class DeployPlanService
{
    private readonly WizardSession _session;
    private readonly DesktopOpsPaths _paths;
    private readonly IProcessRunner _runner;
    private readonly IStructuredLogger _logger;

    /// <summary>创建计划服务。</summary>
    /// <param name="session">向导共享状态。</param>
    /// <param name="paths">目录布局。</param>
    /// <param name="runner">进程执行器（引擎 dry-run 只渲染，不启动变更命令）。</param>
    /// <param name="logger">结构化日志。</param>
    public DeployPlanService(
        WizardSession session,
        DesktopOpsPaths paths,
        IProcessRunner runner,
        IStructuredLogger logger)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(logger);
        _session = session;
        _paths = paths;
        _runner = runner;
        _logger = logger;
    }

    /// <summary>生成部署计划（dry-run）并落盘工件。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>计划结果。</returns>
    /// <exception cref="InvalidOperationException">会话前置条件未满足。</exception>
    /// <exception cref="P4CManifestException">部署或驱动清单非法。</exception>
    public async Task<DeployPlanResult> GenerateAsync(CancellationToken cancellationToken = default)
    {
        var image = _session.AcquiredImage
            ?? throw new InvalidOperationException("尚未获取镜像：请先完成「系统镜像」步骤。");
        var index = _session.SelectedIndex
            ?? throw new InvalidOperationException("尚未选择映像索引：请先在「系统镜像」步骤选择要安装的版本。");
        var state = _session.DeployTarget;
        var snapshot = state.Snapshot
            ?? throw new InvalidOperationException("尚未完成本机磁盘探测：请先在「安装位置」步骤探测并选择目标分区。");
        if (state.DiskNumber is not int diskNumber || state.WindowsPartitionNumber is not int partitionNumber)
        {
            throw new InvalidOperationException("尚未选择目标磁盘与 Windows 分区：请先在「安装位置」步骤完成选择。");
        }

        var partition = snapshot.Partitions.FirstOrDefault(item =>
                item.DiskNumber == diskNumber && item.PartitionNumber == partitionNumber)
            ?? throw new InvalidOperationException("所选 Windows 分区不在探测快照中：请回到「安装位置」步骤重新选择。");
        var volume = DeployTargetPlanner.VolumeForPartition(snapshot, partition);
        var sizeBytes = partition.Size ?? volume?.Size ?? 0;

        var manifestRoot = Path.Combine(AppContext.BaseDirectory, "manifests", "p4c");
        var manifests = P4CManifestLoader.Load(manifestRoot);
        var stage = manifests.Deploy.Stage
            ?? throw new P4CManifestException("deploy.yaml", "stage 段缺失。");
        var drivers = P4CDriverManifestLoader.LoadOptional(manifestRoot);
        var driverDirs = drivers?.Directories
            .Where(item => item.Enabled)
            .Select(item => item.Path!.Trim())
            .ToArray() ?? [];
        var driverPackages = drivers?.Packages
            .Where(item => item.Enabled)
            .Select(item => item.Path!.Trim())
            .ToArray() ?? [];

        // 真实执行时驱动注入发生在格式化之后；启用的路径缺失必须在计划态阻断。
        var extraReasons = new List<string>();
        foreach (var directory in driverDirs)
        {
            if (!Directory.Exists(directory))
            {
                extraReasons.Add("启用的驱动目录不存在：" + directory);
            }
        }

        foreach (var package in driverPackages)
        {
            if (!File.Exists(package))
            {
                extraReasons.Add("启用的驱动包不存在：" + package);
            }
        }

        var request = DeployStageRequestFactory.Create(new DeployStagePlanInput
        {
            DiskNumber = diskNumber,
            WindowsPartitionNumber = partitionNumber,
            EspPartitionNumber = state.EspPartitionNumber,
            WindowsPartitionSizeBytes = sizeBytes,
            WindowsVolumeLabel = volume?.FileSystemLabel,
            InstallIndex = index.Index,
            MediaRoot = string.Empty,
            TemplatesRoot = Path.Combine(AppContext.BaseDirectory, "templates", "diskpart"),
            DriverDirs = driverDirs,
            DriverPackages = driverPackages,
            ShareUnc = stage.ShareUnc ?? string.Empty,
            ShareLetter = stage.ShareLetter ?? "Z:",
            WindowsLetter = stage.WindowsLetter ?? "W:",
            EspLetter = stage.EspLetter ?? "S:",
            WindowsLabel = stage.WindowsLabel ?? "WINDOWS",
            EmitFirstBootEvidence = true,
            FirstLogonCleanup = DeploymentCleanupDefaults.CreateDefault()
        });

        var executor = new DeployStageExecutor(_runner, new ProcessEnvironmentProbe(_runner));
        var report = await executor
            .RunAsync(request, new StageExecutionOptions { DryRun = true }, cancellationToken)
            .ConfigureAwait(false);

        var artifact = DeployPlanArtifactFactory.Create(
            report,
            new DeployPlanTargetRecord(
                diskNumber,
                partitionNumber,
                state.EspPartitionNumber,
                request.WindowsCapacityGb,
                request.Discriminator),
            new DeployPlanImageRecord(image.FileName, image.FilePath, image.Sha256, index.Index),
            driverDirs,
            driverPackages,
            extraReasons);
        var artifactPath = DeployPlanArtifactStore.Save(_paths.DeployPlansDirectory, artifact);
        await _logger.LogAsync(
            LogEntry.Create(
                LogLevel.Information,
                "deploy.plan.generated",
                artifact.PlanId,
                new Dictionary<string, object?>
                {
                    ["dryRun"] = artifact.DryRun,
                    ["blocked"] = artifact.Blocked,
                    ["steps"] = artifact.Steps.Count,
                    ["artifact"] = artifactPath
                }),
            cancellationToken).ConfigureAwait(false);
        return new DeployPlanResult(artifact, artifactPath);
    }
}
