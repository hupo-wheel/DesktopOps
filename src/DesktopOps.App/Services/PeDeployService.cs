using DesktopOps.Core.Logging;
using DesktopOps.Core.Settings;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Manifests.P4C;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Pe;
using DesktopOps.Infrastructure.Pe.Bcd;
using DesktopOps.Infrastructure.Pe.Guided;
using DesktopOps.Infrastructure.Pe.Injection;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.App.Services;

/// <summary>当前向导会话的 PE 部署目标摘要（零写盘）。</summary>
public sealed record PeDeployTargetInfo
{
    /// <summary>是否具备生成计划所需的前置条件。</summary>
    public required bool Ready { get; init; }

    /// <summary>就绪时为目标摘要，未就绪时为缺失原因。</summary>
    public required string Message { get; init; }

    /// <summary>四要素主确认串（未就绪时为 null）。</summary>
    public string? ExpectedToken { get; init; }
}

/// <summary>PE 部署计划生成选项（界面输入）。</summary>
public sealed record PeDeployPlanOptions
{
    /// <summary>运行模式。</summary>
    public PeGuidedMode Mode { get; init; } = PeGuidedMode.Manual;

    /// <summary>暂存目录（必须在系统盘）。</summary>
    public required string StagingDirectory { get; init; }

    /// <summary>说明文本。</summary>
    public string? Description { get; init; }

    /// <summary>四要素主确认串（仅 auto 模式生效）。</summary>
    public string? ConfirmToken { get; init; }

    /// <summary>BCD 覆盖确认串（仅 auto 模式生效）。</summary>
    public string? BcdToken { get; init; }

    /// <summary>部署成功后自动重启（仅 auto 模式生效）。</summary>
    public bool RebootOnSuccess { get; init; }

    /// <summary>是否在 unattend 中写入首次登录证据标记（SYSTEM onlogon 任务回写“已到桌面”）。</summary>
    public bool EmitFirstBootEvidence { get; init; }

    /// <summary>注入后的 WIM 路径（可选；用于 PeCarrier 节点）。</summary>
    public string? WimPath { get; init; }

    /// <summary>注入后的 BOOT.SDI 路径（可选；用于 PeCarrier 节点）。</summary>
    public string? SdiPath { get; init; }

    /// <summary>载体来源类型（可选；用于 PeCarrier 节点）。</summary>
    public FirpeCarrierKind? CarrierKind { get; init; }
}

/// <summary>PE 部署计划生成结果。</summary>
/// <param name="Succeeded">是否成功。</param>
/// <param name="PlanFile">计划文件路径（deploy-plan.json）。</param>
/// <param name="TemplatesDirectory">模板目标目录。</param>
/// <param name="CopiedTemplates">复制的 diskpart 模板数量。</param>
/// <param name="Plan">生效计划（前置条件不足时为 null）。</param>
/// <param name="Errors">错误列表。</param>
public sealed record PeDeployPrepareResult(
    bool Succeeded,
    string PlanFile,
    string TemplatesDirectory,
    int CopiedTemplates,
    PeGuidedPlan? Plan,
    IReadOnlyList<string> Errors);

/// <summary>v2 闭环部署计划生成结果。</summary>
/// <param name="Succeeded">是否成功。</param>
/// <param name="PlanFile">计划文件路径（deploy-plan.json v2）。</param>
/// <param name="TemplatesDirectory">模板目标目录。</param>
/// <param name="CopiedTemplates">复制的 diskpart 模板数量。</param>
/// <param name="Plan">生效 v2 计划（前置条件不足时为 null）。</param>
/// <param name="Errors">错误列表。</param>
public sealed record DeploymentPrepareResult(
    bool Succeeded,
    string PlanFile,
    string TemplatesDirectory,
    int CopiedTemplates,
    DeploymentPlan? Plan,
    IReadOnlyList<string> Errors);

/// <summary>执行中心 → PE 引导部署：计划生成（prepare）与一次性 PE 引导注册/卸载/状态。</summary>
public sealed class PeDeployService
{
    private readonly WizardSession _session;
    private readonly DesktopOpsPaths _paths;
    private readonly IProcessRunner _runner;
    private readonly IFirpeInjector _injector;
    private readonly IStructuredLogger _logger;
    private readonly DeploymentJobCoordinator _jobs;
    private readonly SettingsService? _settings;
    private string? _currentJobId;
    private string? _currentPlanFile;

    /// <summary>创建服务。</summary>
    /// <param name="session">向导共享状态。</param>
    /// <param name="paths">目录布局。</param>
    /// <param name="runner">进程执行器（bcdedit 经 IProcessRunner）。</param>
    /// <param name="injector">FirPE 载体注入编排（探测/注入/回滚）。</param>
    /// <param name="logger">结构化日志。</param>
    /// <param name="settings">设置服务（读取向导模式，决定授权来源；可选）。</param>
    public PeDeployService(
        WizardSession session,
        DesktopOpsPaths paths,
        IProcessRunner runner,
        IFirpeInjector injector,
        IStructuredLogger logger,
        SettingsService? settings = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(injector);
        ArgumentNullException.ThrowIfNull(logger);
        _session = session;
        _paths = paths;
        _runner = runner;
        _injector = injector;
        _logger = logger;
        _jobs = new DeploymentJobCoordinator(_paths.JobsDirectory);
        _settings = settings;
    }

    /// <summary>引导工件目录（计划/报告/状态）。</summary>
    public string ArtifactDirectory => _paths.PeBootDirectory;

    /// <summary>PE 清单目录（manifests/pe，内含 firpe.yaml 与钩子资产）。</summary>
    public static string PeManifestDirectory => Path.Combine(AppContext.BaseDirectory, "manifests", "pe");

    /// <summary>载体注入产物目录（产出注入后的 WIM / BOOT.SDI）。</summary>
    public string PeBuildsDirectory => _paths.PeBuildsDirectory;

    /// <summary>探测 FirPE 载体：结构校验 + 源指纹（只读，不写盘）。</summary>
    /// <param name="source">载体来源。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>探测结果。</returns>
    public Task<CarrierProbeResult> ProbeCarrierAsync(
        FirpeCarrierSource source,
        CancellationToken cancellationToken = default)
        => _injector.ProbeAsync(source, PeManifestDirectory, cancellationToken);

    /// <summary>注入部署载荷到 FirPE 载体（在副本上注入，产出 WIM/BOOT.SDI；dry-run 仅探测）。</summary>
    /// <param name="request">注入请求。</param>
    /// <param name="progress">进度报告（可选）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>注入结果。</returns>
    public Task<InjectOutcome> InjectCarrierAsync(
        InjectRequest request,
        IProgress<InjectProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => _injector.InjectAsync(request, progress, cancellationToken);

    /// <summary>预览当前向导会话的部署目标（只读向导会话，不写盘、不加载清单）。</summary>
    public PeDeployTargetInfo DescribeTarget()
    {
        try
        {
            var target = ResolveTarget();
            var expected = PeGuidedPlanFactory.TryBuildExpectedToken(new PeGuidedPlanInput
            {
                Mode = PeGuidedMode.Manual,
                DiskNumber = target.DiskNumber,
                WindowsPartitionNumber = target.PartitionNumber,
                EspPartitionNumber = target.EspPartitionNumber,
                WindowsPartitionSizeBytes = target.SizeBytes,
                WindowsVolumeLabel = target.VolumeLabel,
                InstallIndex = target.InstallIndex
            });
            var discriminator = PeGuidedPlanFactory.Build(new PeGuidedPlanInput
            {
                WindowsVolumeLabel = target.VolumeLabel
            }).Discriminator;
            var capacityGb = target.SizeBytes <= 0
                ? 0
                : (int)Math.Min(int.MaxValue, target.SizeBytes / PeGuidedPlanFactory.BytesPerGb);
            var esp = target.EspPartitionNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "无";
            var message =
                "目标：磁盘 " + target.DiskNumber
                + " / 分区 " + target.PartitionNumber
                + "；ESP：" + esp
                + "；容量 " + capacityGb + " GB"
                + "；判别串 " + discriminator
                + "；映像索引 " + target.InstallIndex + "（" + target.ImageFileName + "）"
                + "；固件模式 " + target.BootMode
                + "；期望确认串 " + (expected ?? "（非法）");
            return new PeDeployTargetInfo { Ready = true, Message = message, ExpectedToken = expected };
        }
        catch (InvalidOperationException exception)
        {
            return new PeDeployTargetInfo { Ready = false, Message = exception.Message };
        }
    }

    /// <summary>生成 PE 部署计划（复制 diskpart 模板 + 写入 deploy-plan.json；不触碰磁盘与 BCD）。</summary>
    /// <param name="options">生成选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>生成结果。</returns>
    public async Task<PeDeployPrepareResult> PrepareAsync(
        PeDeployPlanOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.StagingDirectory))
        {
            return FailPrepare("暂存目录不能为空。");
        }

        var planInput = BuildPlanInput(options, out var errors);
        if (planInput is null)
        {
            return new PeDeployPrepareResult(false, string.Empty, string.Empty, 0, null, errors);
        }

        var plan = PeGuidedPlanFactory.Build(planInput);
        var orchestrator = new PeGuidedOrchestrator(_runner, new ProcessEnvironmentProbe(_runner), null, _logger);
        var outcome = await orchestrator.PrepareAsync(
            new PeGuidedPrepareRequest
            {
                StagingDirectory = options.StagingDirectory.Trim(),
                TemplatesRoot = Path.Combine(AppContext.BaseDirectory, "templates", "diskpart"),
                Plan = plan
            },
            cancellationToken).ConfigureAwait(false);
        return new PeDeployPrepareResult(
            outcome.Succeeded,
            outcome.PlanFile,
            outcome.TemplatesDirectory,
            outcome.CopiedTemplates,
            plan,
            outcome.Errors);
    }

    /// <summary>生成 v2 闭环部署计划（写真实 unattend + deploy-plan.json v2；不触碰磁盘与 BCD）。</summary>
    /// <param name="options">生成选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>生成结果。</returns>
    public async Task<DeploymentPrepareResult> PrepareDeploymentAsync(
        PeDeployPlanOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.StagingDirectory))
        {
            return new DeploymentPrepareResult(false, string.Empty, string.Empty, 0, null, ["暂存目录不能为空。"]);
        }

        var planInput = BuildPlanInput(options, out var errors);
        if (planInput is null)
        {
            return new DeploymentPrepareResult(false, string.Empty, string.Empty, 0, null, errors);
        }

        var unattendContent = _session.LastGeneratedXml;
        var jobId = "deploy-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var stagingDirectory = Path.GetFullPath(options.StagingDirectory.Trim());
        var plan = DeploymentPlanFactory.Build(new DeploymentPlanInput
        {
            Base = planInput,
            JobId = jobId,
            Image = BuildImageNode(),
            Unattend = unattendContent is null
                ? null
                : new DeploymentUnattend("unattend.xml", null, HasSecrets: true),
            PeCarrier = BuildPeCarrierNode(options),
            Staging = new DeploymentStaging(stagingDirectory, BuildExpectedFiles(unattendContent is not null)),
            Boot = new DeploymentBoot(
                string.IsNullOrWhiteSpace(options.Description) ? DefaultBootDescription : options.Description!.Trim(),
                OneShot: true,
                ClearEspBootSequenceOnSuccess: true),
            Cleanup = DeploymentCleanupDefaults.CreateDefault()
        });

        var orchestrator = new PeGuidedOrchestrator(_runner, new ProcessEnvironmentProbe(_runner), null, _logger);
        var outcome = await orchestrator.PrepareDeploymentPlanAsync(
            new DeploymentPlanPrepareRequest
            {
                StagingDirectory = options.StagingDirectory.Trim(),
                TemplatesRoot = Path.Combine(AppContext.BaseDirectory, "templates", "diskpart"),
                Plan = plan,
                UnattendContent = unattendContent
            },
            cancellationToken).ConfigureAwait(false);
        if (outcome.Succeeded)
        {
            _currentJobId = jobId;
            _currentPlanFile = outcome.PlanFile;
            try
            {
                _jobs.BeginStaged(jobId, outcome.PlanFile);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 作业状态记录失败不阻断计划生成（计划文件已落盘）。
            }
        }

        return new DeploymentPrepareResult(
            outcome.Succeeded,
            outcome.PlanFile,
            outcome.TemplatesDirectory,
            outcome.CopiedTemplates,
            plan,
            outcome.Errors);
    }

    private const string DefaultBootDescription = "DesktopOps PE 部署";
    private const string DefaultHookStage = "onBootFinished";

    private DeploymentImage? BuildImageNode()
    {
        var image = _session.AcquiredImage;
        var index = _session.SelectedIndex;
        if (image is null || index is null)
        {
            return null;
        }

        var format = image.FileName.EndsWith(".esd", StringComparison.OrdinalIgnoreCase)
            ? ImageSourceFormat.Esd
            : image.FileName.EndsWith(".wim", StringComparison.OrdinalIgnoreCase)
                ? ImageSourceFormat.Wim
                : ImageSourceFormat.Iso;
        return new DeploymentImage(
            image.FileName,
            format,
            IsSha256Hex(image.Sha256) ? image.Sha256 : null,
            image.SizeBytes,
            "media",
            "sources\\install.wim",
            null);
    }

    private static DeploymentPeCarrier? BuildPeCarrierNode(PeDeployPlanOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.WimPath))
        {
            return null;
        }

        return new DeploymentPeCarrier(
            options.CarrierKind ?? FirpeCarrierKind.Directory,
            null,
            null,
            Path.GetFileName(options.WimPath.Trim()),
            null,
            null,
            DefaultHookStage,
            null);
    }

    private static List<DeploymentExpectedFile> BuildExpectedFiles(bool hasUnattend)
    {
        var files = new List<DeploymentExpectedFile>
        {
            new(DeploymentPlanStore.PlanFileName, null, 0)
        };
        if (hasUnattend)
        {
            files.Add(new("unattend.xml", null, 0));
        }

        var templatesDirectory = Path.Combine(AppContext.BaseDirectory, "templates", "diskpart");
        if (Directory.Exists(templatesDirectory))
        {
            foreach (var file in Directory.EnumerateFiles(templatesDirectory, "*.tpl")
                         .OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
            {
                files.Add(new(
                    "templates\\diskpart\\" + Path.GetFileName(file),
                    null,
                    new FileInfo(file).Length));
            }
        }

        return files;
    }

    private static bool IsSha256Hex(string? value)
        => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private PeGuidedPlanInput? BuildPlanInput(PeDeployPlanOptions options, out IReadOnlyList<string> errors)
    {
        TargetSnapshot target;
        try
        {
            target = ResolveTarget();
        }
        catch (InvalidOperationException exception)
        {
            errors = [exception.Message];
            return null;
        }

        try
        {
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
            var missing = new List<string>();
            foreach (var directory in driverDirs)
            {
                if (!Directory.Exists(directory))
                {
                    missing.Add("启用的驱动目录不存在：" + directory);
                }
            }

            foreach (var package in driverPackages)
            {
                if (!File.Exists(package))
                {
                    missing.Add("启用的驱动包不存在：" + package);
                }
            }

            if (missing.Count > 0)
            {
                errors = missing;
                return null;
            }

            errors = [];
            return new PeGuidedPlanInput
            {
                Mode = options.Mode,
                Description = options.Description,
                DiskNumber = target.DiskNumber,
                WindowsPartitionNumber = target.PartitionNumber,
                EspPartitionNumber = target.EspPartitionNumber,
                WindowsPartitionSizeBytes = target.SizeBytes,
                WindowsVolumeLabel = target.VolumeLabel,
                InstallIndex = target.InstallIndex,
                BootMode = target.BootMode,
                MediaRoot = string.Empty,
                ShareUnc = string.Empty,
                ShareLetter = string.Empty,
                WindowsLetter = DefaultIfBlank(stage.WindowsLetter, "W:"),
                EspLetter = DefaultIfBlank(stage.EspLetter, "S:"),
                WindowsLabel = DefaultIfBlank(stage.WindowsLabel, "WINDOWS"),
                DriverDirs = driverDirs,
                DriverPackages = driverPackages,
                ConfirmToken = options.ConfirmToken,
                BcdToken = options.BcdToken,
                RebootOnSuccess = options.RebootOnSuccess,
                EmitFirstBootEvidence = options.EmitFirstBootEvidence
            };
        }
        catch (Exception exception) when (
            exception is P4CManifestException
                or IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
        {
            errors = [exception.Message];
            return null;
        }
    }

    /// <summary>查询当前 PE 引导状态（只读 bcdedit，不写盘）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>引导状态。</returns>
    public Task<PeBootStatus> GetBootStatusAsync(CancellationToken cancellationToken = default)
        => CreateBootOrchestrator().GetStatusAsync(_paths.PeBootDirectory, cancellationToken);

    /// <summary>注册一次性 PE 引导（Apply=false 仅演练并落盘计划；Apply=true 写入 BCD）。</summary>
    /// <param name="request">注册请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>操作结果。</returns>
    public async Task<PeBootOutcome> RegisterBootAsync(
        PeBootRegisterRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Apply)
        {
            // 真实写 BCD 前先把人工确认落进 v2 计划的授权记录（绑定计划内容哈希）。
            var authError = TryAuthorizeStagedPlan(request.StagingDirectory);
            if (authError is not null)
            {
                return new PeBootOutcome(null, null, null, null, [authError]);
            }
        }

        var outcome = await CreateBootOrchestrator().RegisterAsync(request, cancellationToken).ConfigureAwait(false);
        if (request.Apply && outcome.Succeeded)
        {
            AdvanceCurrentJob(DeploymentJobState.BootRegistered);
        }

        return outcome;
    }

    /// <summary>给暂存目录的 v2 计划写入一次性授权（v1 计划或无计划时跳过；已授权时幂等保留）。</summary>
    private string? TryAuthorizeStagedPlan(string stagingDirectory)
    {
        try
        {
            var planFile = ResolveStagedPlanFile(stagingDirectory);
            if (planFile is null)
            {
                return null;
            }

            var plan = DeploymentPlanStore.TryLoad(planFile, out var loadError);
            if (plan is null)
            {
                return "读取待授权部署计划失败：" + loadError;
            }

            if (plan.SchemaVersion < DeploymentPlan.CurrentSchemaVersion
                || !string.Equals(plan.Kind, DeploymentPlan.PlanKind, StringComparison.Ordinal))
            {
                return null; // v1 计划（pe-guided v1）：无 v2 授权节点，保持原行为。
            }

            if (plan.Authorization is not null)
            {
                return null; // 已授权：幂等保留首次授权记录。
            }

            var source = _settings?.WizardMode == WizardMode.Expert
                ? AuthorizationSource.ExpertFinal
                : AuthorizationSource.NoviceStep3;
            var authorized = DeploymentPlanHasher.Authorize(plan, source, DateTimeOffset.UtcNow);
            var errors = DeploymentPlanValidator.Validate(authorized);
            if (errors.Count > 0)
            {
                return "部署计划授权校验失败：" + string.Join("；", errors);
            }

            DeploymentPlanStore.Save(authorized, Path.GetDirectoryName(planFile)!);
            return null;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "写入部署计划授权失败：" + exception.Message;
        }
    }

    private string? ResolveStagedPlanFile(string stagingDirectory)
    {
        if (!string.IsNullOrWhiteSpace(stagingDirectory))
        {
            var candidate = Path.Combine(Path.GetFullPath(stagingDirectory.Trim()), DeploymentPlanStore.PlanFileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return !string.IsNullOrWhiteSpace(_currentPlanFile) && File.Exists(_currentPlanFile)
            ? _currentPlanFile
            : null;
    }

    private void AdvanceCurrentJob(DeploymentJobState target, string? resultPath = null)
    {
        try
        {
            var jobId = _currentJobId ?? _jobs.FindLatest(out _)?.JobId;
            if (jobId is null)
            {
                return;
            }

            // 状态机拒绝非法迁移（例如已终态）；作业记录失败不阻断引导流程。
            _jobs.TryAdvance(jobId, target, out _, resultPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 作业状态记录失败不阻断引导注册流程。
        }
    }

    /// <summary>卸载由本应用注册的 PE 引导（Apply=false 仅演练）。</summary>
    /// <param name="apply">是否真实执行。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>操作结果。</returns>
    public Task<PeBootOutcome> UnregisterBootAsync(
        bool apply,
        CancellationToken cancellationToken = default)
        => CreateBootOrchestrator().UnregisterAsync(
            new PeBootUnregisterRequest(_paths.PeBootDirectory, apply),
            cancellationToken);

    private PeBootOrchestrator CreateBootOrchestrator()
        => new(new BcdService(_runner, _logger), _logger);

    private TargetSnapshot ResolveTarget()
    {
        var image = _session.AcquiredImage
            ?? throw new InvalidOperationException("尚未获取镜像：请先在第 2 步完成镜像获取与索引选择。");
        var index = _session.SelectedIndex
            ?? throw new InvalidOperationException("尚未选择映像索引：请先在第 2 步选择映像。");
        var state = _session.DeployTarget;
        var snapshot = state.Snapshot
            ?? throw new InvalidOperationException("尚未完成本机磁盘探测：请先在第 3 步探测并选择目标分区。");
        if (state.DiskNumber is not int diskNumber || state.WindowsPartitionNumber is not int partitionNumber)
        {
            throw new InvalidOperationException("尚未选择目标磁盘与 Windows 分区：请先在第 3 步完成选择。");
        }

        var partition = snapshot.Partitions.FirstOrDefault(item =>
                item.DiskNumber == diskNumber && item.PartitionNumber == partitionNumber)
            ?? throw new InvalidOperationException("所选 Windows 分区不在探测快照中：请回到第 3 步重新选择。");
        var volume = DeployTargetPlanner.VolumeForPartition(snapshot, partition);
        var sizeBytes = partition.Size ?? volume?.Size ?? 0;
        var bootMode = snapshot.FirmwareType?.Trim().ToUpperInvariant() switch
        {
            "UEFI" => DeployBootMode.Uefi,
            "LEGACY" or "BIOS" => DeployBootMode.Legacy,
            _ => DeployBootMode.Auto
        };
        return new TargetSnapshot(
            diskNumber,
            partitionNumber,
            state.EspPartitionNumber,
            sizeBytes,
            volume?.FileSystemLabel,
            index.Index,
            image.FileName,
            bootMode);
    }

    private static PeDeployPrepareResult FailPrepare(string error)
        => new(false, string.Empty, string.Empty, 0, null, [error]);

    private static string DefaultIfBlank(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private sealed record TargetSnapshot(
        int DiskNumber,
        int PartitionNumber,
        int? EspPartitionNumber,
        long SizeBytes,
        string? VolumeLabel,
        int InstallIndex,
        string ImageFileName,
        DeployBootMode BootMode);
}
