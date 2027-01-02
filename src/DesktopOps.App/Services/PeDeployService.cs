using System.Globalization;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using DesktopOps.App.ViewModels;
using DesktopOps.Core.Deployment;
using DesktopOps.Core.Drivers;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Settings;
using DesktopOps.Core.Software;
using DesktopOps.Core.Unattend;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Drivers;
using DesktopOps.Infrastructure.Imaging;
using DesktopOps.Infrastructure.Manifests.P4C;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Pe;
using DesktopOps.Infrastructure.Pe.Bcd;
using DesktopOps.Infrastructure.Pe.Guided;
using DesktopOps.Infrastructure.Pe.Injection;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Security;
using DesktopOps.Infrastructure.Software;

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

    /// <summary>覆盖设置中的允许官方驱动下载开关（默认 null 取设置，设置默认关闭）。</summary>
    public bool? AllowVendorDriverDownload { get; init; }

    /// <summary>覆盖设置中的完全离线模式开关（默认 null 取设置）。</summary>
    public bool? OfflineMode { get; init; }

    /// <summary>部署后自动打开的软件安装清单（软件 ID）；null 表示沿用向导会话中的选择（会话未配置时取目录 DefaultSelected）。</summary>
    public IReadOnlyList<string>? PostInstallSoftwareIds { get; init; }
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

/// <summary>执行中心状态快照（四态 + 回读结果 + 报告文本）。</summary>
/// <param name="State">四态。</param>
/// <param name="Job">最近的作业（可空）。</param>
/// <param name="StagingDirectory">暂存目录。</param>
/// <param name="HasResult">是否回读到 deploy-result.json。</param>
/// <param name="ResultSucceeded">结果是否成功。</param>
/// <param name="ResultSummary">结果摘要。</param>
/// <param name="LastProgress">最近一次 PE 进度心跳文本（可空）。</param>
/// <param name="ReportText">「重装报告」对话框全文。</param>
public sealed record DeploymentCenterSnapshot(
    DeploymentCenterState State,
    DeploymentJob? Job,
    string? StagingDirectory,
    bool HasResult,
    bool ResultSucceeded,
    string? ResultSummary,
    string? LastProgress,
    string ReportText);

/// <summary>执行中心 → PE 引导部署：计划生成（prepare）与一次性 PE 引导注册/卸载/状态。</summary>
public sealed class PeDeployService
{
    private readonly WizardSession _session;
    private readonly DesktopOpsPaths _paths;
    private readonly IProcessRunner _runner;
    private readonly IFirpeInjector _injector;
    private readonly IStructuredLogger _logger;
    private readonly DeploymentJobCoordinator _jobs;
    private readonly DeploymentDraftStore _drafts;
    private readonly DeploymentMediaStager _mediaStager;
    private readonly SettingsService? _settings;
    private readonly DriverPreparationService? _driverPreparation;
    private readonly VirtualMachineDetector? _virtualMachine;
    private readonly StorageControllerProbe? _storageControllers;
    private DriverPreparationResult? _lastDriverPreparation;
    private string? _currentJobId;
    private string? _currentPlanFile;
    private int _preparingMedia;

    /// <summary>创建服务。</summary>
    /// <param name="session">向导共享状态。</param>
    /// <param name="paths">目录布局。</param>
    /// <param name="runner">进程执行器（bcdedit 经 IProcessRunner）。</param>
    /// <param name="injector">FirPE 载体注入编排（探测/注入/回滚）。</param>
    /// <param name="logger">结构化日志。</param>
    /// <param name="settings">设置服务（读取向导模式，决定授权来源；可选）。</param>
    /// <param name="isoMounter">ISO 只读挂载器（安装介质落位时从 ISO 提取 install 映像；可选）。</param>
    public PeDeployService(
        WizardSession session,
        DesktopOpsPaths paths,
        IProcessRunner runner,
        IFirpeInjector injector,
        IStructuredLogger logger,
        SettingsService? settings = null,
        IIsoMounter? isoMounter = null,
        DriverPreparationService? driverPreparation = null,
        VirtualMachineDetector? virtualMachine = null,
        StorageControllerProbe? storageControllers = null)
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
        _drafts = new DeploymentDraftStore(_paths.JobsDirectory);
        _settings = settings;
        _driverPreparation = driverPreparation;
        _virtualMachine = virtualMachine;
        _storageControllers = storageControllers;
        // 候选卷 = 就绪盘符 + 向导快照中的 NTFS 挂载点（挂载点卷无盘符也可选为介质落位目标）。
        _mediaStager = new DeploymentMediaStager(
            isoMounter,
            () => DeploymentMediaStager.EnumerateDrivesAndMountPoints(session.DeployTarget.Snapshot));
    }

    /// <summary>引导工件目录（计划/报告/状态）。</summary>
    public string ArtifactDirectory => _paths.PeBootDirectory;

    /// <summary>PE 清单目录（manifests/pe，内含 firpe.yaml 与钩子资产）。</summary>
    public static string PeManifestDirectory => Path.Combine(AppContext.BaseDirectory, "manifests", "pe");

    /// <summary>载体注入产物目录（产出注入后的 WIM / BOOT.SDI）。</summary>
    public string PeBuildsDirectory => _paths.PeBuildsDirectory;

    /// <summary>最近一次驱动准备结果（虚拟机跳过、备份、存储控制器与版本选择）。</summary>
    public DriverPreparationResult? LastDriverPreparation => _lastDriverPreparation;

    /// <summary>CNG 确认弹窗父窗口句柄提供器（App 启动时设置为当前主窗口）。</summary>
    public Func<nint>? ParentWindowHandleProvider { get; set; }

    private nint ResolveParentWindowHandle() => ParentWindowHandleProvider?.Invoke() ?? 0;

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

        planInput = PeGuidedPlanFactory.WithAutoConfirmToken(planInput);
        var plan = PeGuidedPlanFactory.Build(planInput);
        if (plan.Mode == PeGuidedMode.Auto)
        {
            try
            {
                using var bcd = new CngBcdApprovalService(
                    _runner,
                    _paths,
                    null,
                    BcdApprovalProtectionMode.Unattended);
                var signed = await bcd.SignAsync(
                    new CngBcdApprovalRequest(
                        BcdApprovalPlanBinding.CreateV1Context(plan),
                        0),
                    cancellationToken).ConfigureAwait(false);
                plan = plan with { BcdToken = signed.Token };
                await bcd.StageTrustAnchorAsync(options.StagingDirectory.Trim(), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (BcdApprovalException exception)
            {
                return new PeDeployPrepareResult(
                    false,
                    string.Empty,
                    string.Empty,
                    0,
                    null,
                    ["CNG 签发 BCD 授权信封失败：" + exception.Message]);
            }
        }

        var trustStager = new CngBcdApprovalService(
            _runner,
            _paths,
            null,
            plan.Mode == PeGuidedMode.Auto
                ? BcdApprovalProtectionMode.Unattended
                : BcdApprovalProtectionMode.Interactive);
        var orchestrator = new PeGuidedOrchestrator(
            _runner, new ProcessEnvironmentProbe(_runner), null, _logger, null, trustStager);
        var outcome = await orchestrator.PrepareAsync(
            new PeGuidedPrepareRequest
            {
                StagingDirectory = options.StagingDirectory.Trim(),
                TemplatesRoot = Path.Combine(AppContext.BaseDirectory, "templates", "diskpart"),
                Plan = plan,
                ParentWindowHandle = ResolveParentWindowHandle()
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
    /// <param name="progress">阶段文本回调（可选；用于界面显示介质落位进度）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>生成结果。</returns>
    public async Task<DeploymentPrepareResult> PrepareDeploymentAsync(
        PeDeployPlanOptions options,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.StagingDirectory))
        {
            return new DeploymentPrepareResult(false, string.Empty, string.Empty, 0, null, ["暂存目录不能为空。"]);
        }

        OptimizationSelectionMaterializer.EnsureMaterialized(_session, AppContext.BaseDirectory);

        // 闭环默认 auto：确认串留空时按当前四要素自动生成并固化进计划（计划哈希 + 人工授权负责绑定）。
        _lastDriverPreparation = null;
        var planInput = BuildPlanInput(options, out var errors);
        if (planInput is null)
        {
            return new DeploymentPrepareResult(false, string.Empty, string.Empty, 0, null, errors);
        }

        planInput = PeGuidedPlanFactory.WithAutoConfirmToken(planInput);

        // 介质落位：把 install 映像放到非目标分区的 DesktopOpsMedia\sources\（格式化目标分区后 PE 仍可读取）。
        MediaStageResult? mediaStage = null;
        if (options.Mode != PeGuidedMode.Probe)
        {
            progress?.Report("正在准备安装介质（落位到非目标分区）…");
            var staged = await StageMediaAsync(progress, cancellationToken).ConfigureAwait(false);
            if (!staged.Succeeded)
            {
                return new DeploymentPrepareResult(false, string.Empty, string.Empty, 0, null, staged.Errors);
            }

            mediaStage = staged;
            progress?.Report("安装介质已就绪：" + staged.MediaRoot + (staged.Reused ? "（复用已有）" : "（已复制）"));

            // 部署后自动安装载荷：把自包含 DesktopOps 与勾选软件快照复制到同一非目标介质。
            progress?.Report("正在准备部署后自动安装所需的应用与软件清单…");
            var postInstallIds = await ResolvePostInstallSoftwareIdsAsync(options, cancellationToken).ConfigureAwait(false);
            PostDeployPayloadStageResult payloadStage;
            try
            {
                payloadStage = await new PostDeployPayloadStager().StageAsync(
                    AppContext.BaseDirectory,
                    staged.MediaRoot,
                    postInstallIds,
                    appVersion: "0.2.0-p2",
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                return new DeploymentPrepareResult(
                    false,
                    string.Empty,
                    string.Empty,
                    0,
                    null,
                    ["准备部署后自动安装载荷失败：" + exception.Message]);
            }

            if (!payloadStage.Succeeded)
            {
                return new DeploymentPrepareResult(
                    false,
                    string.Empty,
                    string.Empty,
                    0,
                    null,
                    payloadStage.Errors.Count > 0 ? payloadStage.Errors : ["准备部署后自动安装载荷失败。"]);
            }

            progress?.Report("部署后自动安装载荷已就绪：" + payloadStage.AppTargetDirectory
                + "（软件 " + postInstallIds.Count + " 项）");

            if (_driverPreparation is not null)
            {
                var optimizationSwitchOff = !IsWindowsUpdateDriverDisabledByOptimization();
                var storageBeforeBackup = await TryProbeStorageBeforeBackupAsync(cancellationToken).ConfigureAwait(false);
                if (storageBeforeBackup is { RequiresDriverInjection: true })
                {
                    // 5.3 先写盘后校验修复：WimPath 有效性与可写性前置到任何驱动导出之前
                    var wimPrecheckError = ValidatePeWimForWrite(options.WimPath);
                    if (wimPrecheckError is not null)
                    {
                        return new DeploymentPrepareResult(false, string.Empty, string.Empty, 0, null, [wimPrecheckError]);
                    }
                }

                progress?.Report("正在自动探测硬件并备份当前系统驱动…");
                var mediaDriveRoot = Path.GetPathRoot(staged.MediaRoot);
                var backupDirectory = string.IsNullOrWhiteSpace(mediaDriveRoot)
                    ? Path.Combine(_paths.RootDirectory, "driver-backup")
                    : Path.Combine(mediaDriveRoot, "DesktopOpsDrivers");
                _lastDriverPreparation = await _driverPreparation
                    .PrepareAsync(
                        new DriverPreparationRequest(
                            backupDirectory,
                            AllowWindowsUpdateDrivers: optimizationSwitchOff)
                        {
                            FeedOptions = BuildDriverFeedOptions(options),
                            OptimizationSwitchOff = optimizationSwitchOff
                        },
                        cancellationToken)
                    .ConfigureAwait(false);
                progress?.Report(_lastDriverPreparation.SkippedAllDrivers
                    ? "检测到虚拟机环境：已跳过全部驱动相关步骤。"
                    : "驱动备份完成：" + (_lastDriverPreparation.Backup?.Packages.Count ?? 0) + " 个驱动包。");

                if (!_lastDriverPreparation.SkippedAllDrivers
                    && _lastDriverPreparation.StorageDriverDirectories.Count > 0)
                {
                    if (string.IsNullOrWhiteSpace(options.WimPath) || !File.Exists(options.WimPath))
                    {
                        return new DeploymentPrepareResult(
                            false,
                            string.Empty,
                            string.Empty,
                            0,
                            null,
                            ["检测到 Intel VMD / AMD RAID，需要把阵列驱动注入 PE 启动镜像，但未提供有效的 FirPE WIM 路径。"]);
                    }

                    var peInjector = new PeDriverInjector(_runner);
                    // 5.2 WIM 索引不硬编码 1：Get-WimInfo 解析并按规则选择；索引解析失败明确跳过 PE 注入且不阻断计划生成（不回落 1）。
                    var resolution = await peInjector
                        .ResolveWimIndexAsync(options.WimPath, ResolvePeWimSelection(), cancellationToken)
                        .ConfigureAwait(false);
                    if (!resolution.Succeeded || resolution.Index is null)
                    {
                        progress?.Report("PE 阵列驱动注入未执行：" + resolution.Message + "（未回落索引 1，继续使用备份驱动生成计划）。");
                    }
                    else
                    {
                        foreach (var driverDirectory in _lastDriverPreparation.StorageDriverDirectories)
                        {
                            var injectMount = Path.Combine(
                                _paths.RootDirectory,
                                "pe-driver-mount-" + Guid.NewGuid().ToString("N")[..8]);
                            var injected = await peInjector
                                .InjectAsync(options.WimPath, resolution.Index.Value, driverDirectory, injectMount, cancellationToken)
                                .ConfigureAwait(false);
                            if (!injected.Succeeded)
                            {
                                return new DeploymentPrepareResult(
                                    false,
                                    string.Empty,
                                    string.Empty,
                                    0,
                                    null,
                                    [injected.Message]);
                            }
                        }

                        progress?.Report("阵列驱动已注入 PE 启动镜像（索引 " + resolution.Index.Value + "）。");
                    }
                }

                planInput = BuildPlanInput(options, out errors);
                if (planInput is null)
                {
                    return new DeploymentPrepareResult(false, string.Empty, string.Empty, 0, null, errors);
                }

                planInput = PeGuidedPlanFactory.WithAutoConfirmToken(planInput);
            }
        }

        progress?.Report("正在生成 v2 部署计划…");
        var unattendContent = string.IsNullOrWhiteSpace(_session.LastGeneratedXml)
            ? null
            : _session.LastGeneratedXml;
        IReadOnlyList<FirstLogonScriptFile> firstLogonScripts = unattendContent is null
            ? []
            : _session.LastGeneratedScripts;
        var jobId = "deploy-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var stagingDirectory = Path.GetFullPath(options.StagingDirectory.Trim());
        var plan = DeploymentPlanFactory.Build(new DeploymentPlanInput
        {
            Base = planInput,
            JobId = jobId,
            Image = BuildImageNode(mediaStage),
            Unattend = unattendContent is null
                ? null
                : new DeploymentUnattend("unattend.xml", null, HasSecrets: true),
            PeCarrier = BuildPeCarrierNode(options),
            Staging = new DeploymentStaging(stagingDirectory, BuildExpectedFiles(unattendContent is not null, firstLogonScripts)),
            Boot = new DeploymentBoot(
                string.IsNullOrWhiteSpace(options.Description) ? DefaultBootDescription : options.Description!.Trim(),
                OneShot: true,
                ClearEspBootSequenceOnSuccess: true),
            Cleanup = DeploymentCleanupDefaults.CreateDefault() with
            {
                RunWindowsUpdateDrivers = _lastDriverPreparation is { SkippedAllDrivers: false }
            },
            DriverFirstLogon = BuildDriverFirstLogonNode()
        });

        var trustStager = new CngBcdApprovalService(
            _runner,
            _paths,
            null,
            plan.Mode == DeploymentPlanMode.Auto
                ? BcdApprovalProtectionMode.Unattended
                : BcdApprovalProtectionMode.Interactive);
        var orchestrator = new PeGuidedOrchestrator(
            _runner, new ProcessEnvironmentProbe(_runner), null, _logger, null, trustStager);
        var outcome = await orchestrator.PrepareDeploymentPlanAsync(
            new DeploymentPlanPrepareRequest
            {
                StagingDirectory = options.StagingDirectory.Trim(),
                TemplatesRoot = Path.Combine(AppContext.BaseDirectory, "templates", "diskpart"),
                Plan = plan,
                UnattendContent = unattendContent,
                FirstLogonScripts = firstLogonScripts,
                ParentWindowHandle = ResolveParentWindowHandle()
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

            // 计划书容灾副本：PE 内盘符漂移/磁盘离线时，系统盘暂存目录可能不可达，介质卷上的副本仍可命中。
            var reserveError = TryStagePlanReserveCopy(stagingDirectory, mediaStage?.MediaRoot);
            if (reserveError is not null)
            {
                progress?.Report("计划书容灾副本未写入（不影响主暂存）：" + reserveError);
            }
            else if (mediaStage is not null)
            {
                progress?.Report("计划书容灾副本已写入介质卷：" + PlanReserveDirectoryOf(mediaStage.MediaRoot));
            }

            PersistJobDraft(jobId, options);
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

    private DeploymentImage? BuildImageNode(MediaStageResult? mediaStage)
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
        var sha = IsSha256Hex(image.Sha256) ? image.Sha256 : null;
        var mediaRelative = string.IsNullOrWhiteSpace(mediaStage?.MediaRoot) ? "media" : mediaStage!.MediaRoot;
        var wimRelative = string.IsNullOrWhiteSpace(mediaStage?.InstallRelativePath)
            ? "sources\\install.wim"
            : mediaStage!.InstallRelativePath;

        // WIM/ESD 源落位后内容不变（WimSha256 即缓存文件哈希）；ISO 源从光盘解出，内容哈希未知。
        var wimSha = format != ImageSourceFormat.Iso ? sha : null;
        return new DeploymentImage(image.FileName, format, sha, image.SizeBytes, mediaRelative, wimRelative, wimSha);
    }

    /// <summary>
    /// 解析部署后自动安装的软件标识：调用方显式传入时优先；否则读取向导会话选择，
    /// 会话未配置（null）时取软件目录 DefaultSelected 中可自动执行的条目，并过滤掉不可自动执行的条目。
    /// </summary>
    private async Task<IReadOnlyList<string>> ResolvePostInstallSoftwareIdsAsync(
        PeDeployPlanOptions options,
        CancellationToken cancellationToken)
    {
        if (options.PostInstallSoftwareIds is { } explicitIds)
        {
            return explicitIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        var catalog = new ManifestSoftwareCatalogProvider(
            Path.Combine(AppContext.BaseDirectory, "manifests", "software", "catalog.yaml"));
        var resolved = await PostInstallSoftwareViewModel
            .ResolveEffectiveSelectionAsync(_session, catalog, cancellationToken)
            .ConfigureAwait(false);
        if (resolved.Count == 0)
        {
            return resolved;
        }

        SoftwareCatalogResult catalogResult;
        try
        {
            catalogResult = await catalog.GetCatalogAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return resolved;
        }

        if (!catalogResult.Available || catalogResult.Items.Count == 0)
        {
            return resolved;
        }

        var selectable = catalogResult.Items
            .Where(PostInstallSoftwareViewModel.IsAutoInstallable)
            .Select(item => item.Id)
            .ToHashSet(StringComparer.Ordinal);
        return resolved.Where(selectable.Contains).ToList();
    }

    private async Task<MediaStageResult> StageMediaAsync(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var image = _session.AcquiredImage;
        if (image is null)
        {
            return new MediaStageResult(false, string.Empty, string.Empty, null, 0, false, ["尚未获取镜像：无法落位安装介质。"]);
        }

        string? driveRoot;
        try
        {
            driveRoot = ResolveTarget().DriveRoot;
        }
        catch (InvalidOperationException exception)
        {
            return new MediaStageResult(false, string.Empty, string.Empty, null, 0, false, [exception.Message]);
        }

        if (string.IsNullOrWhiteSpace(driveRoot))
        {
            return new MediaStageResult(false, string.Empty, string.Empty, null, 0, false,
                ["无法确定目标分区盘符：无法为安装介质选择非目标分区。"]);
        }

        Interlocked.Increment(ref _preparingMedia);
        try
        {
            return await _mediaStager.StageAsync(
                    new MediaStageRequest(image.FilePath, driveRoot, image.Sha256),
                    progress,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _preparingMedia);
        }
    }

    /// <summary>是否正在把镜像复制到暂存介质（此时退出不清理缓存，避免打断复制）。</summary>
    /// <returns>正在复制安装介质时返回 true。</returns>
    public bool IsPreparingDeploymentMedia => Volatile.Read(ref _preparingMedia) > 0;

    /// <summary>把尚未注册引导的已准备作业回退为草稿；已注册引导或安装中的作业不会被静默重置。</summary>
    /// <returns>是否已重置为草稿。</returns>
    public bool ResetPreparation()
    {
        DeploymentJob? job;
        try
        {
            job = _jobs.FindLatest(out _);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        if (job is not null)
        {
            if (job.State is DeploymentJobState.BootRegistered or DeploymentJobState.Installing
                or DeploymentJobState.Succeeded or DeploymentJobState.Cleaned)
            {
                return false;
            }

            if ((job.State is DeploymentJobState.Staged or DeploymentJobState.CarrierReady)
                && _jobs.TryAdvance(job.JobId, DeploymentJobState.Draft, out _) is null)
            {
                return false;
            }
        }

        _lastDriverPreparation = null;
        _currentJobId = null;
        _currentPlanFile = null;
        return true;
    }

    /// <summary>若向导会话已切换到另一镜像，把此前已准备但尚未注册引导的作业回退为草稿。</summary>
    private void ReconcilePreparedJobWithSession()
    {
        var image = _session.AcquiredImage;
        if (image is null)
        {
            return;
        }

        DeploymentJob? job;
        try
        {
            job = _jobs.FindLatest(out _);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (job is null || job.State is not (DeploymentJobState.Staged or DeploymentJobState.CarrierReady))
        {
            return;
        }

        var draft = _drafts.TryLoad(job.JobId, out _);
        if (draft is null
            || (string.IsNullOrWhiteSpace(draft.ImageSha256) && string.IsNullOrWhiteSpace(draft.ImageFilePath)))
        {
            return;
        }

        var sameSha = !string.IsNullOrWhiteSpace(draft.ImageSha256)
            && string.Equals(draft.ImageSha256, image.Sha256, StringComparison.OrdinalIgnoreCase);
        var samePath = false;
        try
        {
            samePath = !string.IsNullOrWhiteSpace(draft.ImageFilePath)
                && string.Equals(
                    Path.GetFullPath(draft.ImageFilePath),
                    Path.GetFullPath(image.FilePath),
                    StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        if (sameSha || samePath)
        {
            return;
        }

        if (_jobs.TryAdvance(job.JobId, DeploymentJobState.Draft, out _) is not null)
        {
            _lastDriverPreparation = null;
            _currentJobId = null;
            _currentPlanFile = null;
        }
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

    private static List<DeploymentExpectedFile> BuildExpectedFiles(
        bool hasUnattend,
        IReadOnlyList<FirstLogonScriptFile> firstLogonScripts)
    {
        var files = new List<DeploymentExpectedFile>
        {
            new(DeploymentPlanStore.PlanFileName, null, 0)
        };
        if (hasUnattend)
        {
            files.Add(new("unattend.xml", null, 0));
        }

        foreach (var script in firstLogonScripts)
        {
            files.Add(new(PeGuidedOrchestrator.FirstLogonScriptsDirectoryName + "\\" + script.FileName, null, 0));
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
                .ToList() ?? [];
            var driverPackages = drivers?.Packages
                .Where(item => item.Enabled)
                .Select(item => item.Path!.Trim())
                .ToList() ?? [];
            var p4cAudioDeferred = new List<DeferredDriverDirectory>();
            if (_lastDriverPreparation is { SkippedAllDrivers: true })
            {
                driverDirs.Clear();
                driverPackages.Clear();
            }
            else
            {
                // 用户自备离线驱动同样过音频分类门禁：AudioCompanion 移入首登延后集，绝不放进 D09b。
                var manifestDriversDir = Path.Combine(AppContext.BaseDirectory, "manifests", "drivers");
                var classifier = new AudioComponentClassifier(DriverManifestLoader.LoadAudioCompanionManifest(manifestDriversDir));
                driverDirs.RemoveAll(dir =>
                {
                    if (!Directory.Exists(dir))
                    {
                        return false; // 不存在的目录保留原路径，走下方统一缺失阻断提示
                    }

                    var classification = classifier.ClassifyDirectory(dir);
                    if (classification.Kind != AudioComponentKind.AudioCompanion)
                    {
                        return false;
                    }

                    p4cAudioDeferred.Add(new DeferredDriverDirectory(
                        dir, DriverFirstLogonKind.AudioCompanion, [], "用户自备目录：" + classification.Reason));
                    return true;
                });

                if (_lastDriverPreparation is { OfflineBackupDirectories.Count: > 0 } or { DownloadedDriverDirectories.Count: > 0 })
                {
                    foreach (var dir in _lastDriverPreparation.OfflineBackupDirectories)
                    {
                        if (!driverDirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                        {
                            driverDirs.Add(dir);
                        }
                    }

                    foreach (var dir in _lastDriverPreparation.DownloadedDriverDirectories)
                    {
                        if (!driverDirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                        {
                            driverDirs.Add(dir);
                        }
                    }
                }
                else if (_lastDriverPreparation?.Backup is { Packages.Count: > 0 } backup
                    && _lastDriverPreparation.DeferredDriverDirectories.Count == 0)
                {
                    driverDirs.Add(backup.DestinationDirectory);
                }
            }

            _lastP4cAudioDeferred = p4cAudioDeferred;

            // 真实执行时驱动注入发生在格式化之后；启用的路径缺失必须在计划态阻断。
            var missing = new List<string>();
            if (_lastDriverPreparation is
                {
                    SkippedAllDrivers: false,
                    StorageController.RequiresDriverInjection: true,
                    StorageDriverAvailable: false
                })
            {
                missing.Add("检测到 Intel VMD / AMD RAID 存储控制器，但备份中未找到匹配的阵列驱动：请先在当前系统安装对应驱动或提供离线驱动目录。");
            }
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
            // 真实写 BCD 前先把人工确认（及 auto 的 CNG 签名 BCD 授权信封）落进 v2 计划（绑定计划内容哈希）。
            var authError = await TryAuthorizeStagedPlanAsync(request.StagingDirectory, cancellationToken).ConfigureAwait(false);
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

    /// <summary>
    /// 给暂存目录的 v2 计划写入一次性授权：auto 需 CNG 签名 BCDSIG-v1 信封（绑定计划哈希/目标/作业，弹窗确认）；
    /// manual 仅写人工授权并确保信任公钥已暂存（PE 内由用户粘贴主机端签发信封）；失败/取消不写部分授权。
    /// </summary>
    private async Task<string?> TryAuthorizeStagedPlanAsync(string stagingDirectory, CancellationToken cancellationToken)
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
                return null; // v1 计划（pe-guided v1）：无 v2 授权节点。
            }

            if (plan.Mode == DeploymentPlanMode.Probe)
            {
                return null; // probe 只读预演，不需要 BCD 授权。
            }

            if (plan.Mode == DeploymentPlanMode.Auto
                && plan.Authorization is not null
                && plan.BcdApproval is not null)
            {
                return null; // 已完整授权：幂等保留首次授权记录。
            }

            var stagingDirectoryFull = Path.GetDirectoryName(planFile)!;
            var source = _settings?.WizardMode == WizardMode.Expert
                ? AuthorizationSource.ExpertFinal
                : AuthorizationSource.NoviceStep3;
            var parentWindowHandle = ResolveParentWindowHandle();
            if (plan.Mode == DeploymentPlanMode.Auto)
            {
                using var bcd = new CngBcdApprovalService(
                    _runner,
                    _paths,
                    null,
                    BcdApprovalProtectionMode.Unattended);
                var context = BcdApprovalPlanBinding.CreateV2Context(plan);
                var signed = await bcd.SignAsync(
                    new CngBcdApprovalRequest(context, 0),
                    cancellationToken).ConfigureAwait(false);
                var authorized = plan.Authorization is null
                    ? DeploymentPlanHasher.Authorize(plan, source, DateTimeOffset.UtcNow)
                    : plan;
                var updated = authorized with { BcdApproval = new DeploymentBcdApproval(signed.Token) };
                var errors = DeploymentPlanValidator.Validate(updated);
                if (errors.Count > 0)
                {
                    return "部署计划授权校验失败：" + string.Join("；", errors);
                }

                await bcd.StageTrustAnchorAsync(stagingDirectoryFull, cancellationToken).ConfigureAwait(false);
                DeploymentPlanStore.Save(updated, stagingDirectoryFull);
                await RefreshPlanReserveCopyAsync(updated, stagingDirectoryFull, cancellationToken)
                    .ConfigureAwait(false);
                return null;
            }

            // manual：先确保 CNG 密钥/信任公钥存在并暂存，成功后再写人工授权（失败不写部分授权）。
            using var manualBcd = new CngBcdApprovalService(_runner, _paths);
            await manualBcd.EnsureAndStageTrustAnchorAsync(stagingDirectoryFull, parentWindowHandle, cancellationToken)
                .ConfigureAwait(false);
            if (plan.Authorization is not null)
            {
                return null;
            }

            var authorizedManual = DeploymentPlanHasher.Authorize(plan, source, DateTimeOffset.UtcNow);
            var manualErrors = DeploymentPlanValidator.Validate(authorizedManual);
            if (manualErrors.Count > 0)
            {
                return "部署计划授权校验失败：" + string.Join("；", manualErrors);
            }

            DeploymentPlanStore.Save(authorizedManual, stagingDirectoryFull);
            await RefreshPlanReserveCopyAsync(authorizedManual, stagingDirectoryFull, cancellationToken)
                .ConfigureAwait(false);
            return null;
        }
        catch (BcdApprovalException exception)
        {
            return "CNG 签发/暂存 BCD 授权失败：" + exception.Message;
        }
        catch (FilePermissionLockException exception)
        {
            return "收紧 BCD 授权信任锚 ACL 失败（fail-closed）：" + exception.Message;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "写入部署计划授权失败：" + exception.Message;
        }
    }

    /// <summary>
    /// 授权回写后刷新介质卷上的计划书容灾副本：容灾副本写于 prepare（签名之前），
    /// 不同步就会让 PE 命中一份没有 BCDSIG-v1 信封的旧计划而在守门处被拒。失败仅记日志（主暂存目录已是权威副本）。
    /// </summary>
    private async Task RefreshPlanReserveCopyAsync(
        DeploymentPlan plan,
        string stagingDirectory,
        CancellationToken cancellationToken)
    {
        var mediaRoot = plan.Image?.MediaRelativePath;
        if (string.IsNullOrWhiteSpace(mediaRoot) || !Path.IsPathRooted(mediaRoot))
        {
            return; // 无已落位的介质根（probe 模式或镜像未复制）：不存在需要跟随更新的容灾副本。
        }

        var error = TryStagePlanReserveCopy(stagingDirectory, mediaRoot);
        if (error is null)
        {
            return;
        }

        await _logger.LogAsync(
            LogEntry.Create(
                LogLevel.Warning,
                "pe.plan-reserve-copy-refresh-failed",
                null,
                new Dictionary<string, object?>
                {
                    ["reserve"] = PlanReserveDirectoryOf(mediaRoot),
                    ["detail"] = error
                }),
            cancellationToken).ConfigureAwait(false);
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
    public async Task<PeBootOutcome> UnregisterBootAsync(
        bool apply,
        CancellationToken cancellationToken = default)
    {
        var outcome = await CreateBootOrchestrator().UnregisterAsync(
            new PeBootUnregisterRequest(_paths.PeBootDirectory, apply),
            cancellationToken).ConfigureAwait(false);
        if (apply && outcome.Succeeded)
        {
            // 取消引导后作业回到“已就绪未注册”（BootRegistered → Staged 为合法回退）。
            AdvanceCurrentJob(DeploymentJobState.Staged);
        }

        return outcome;
    }

    /// <summary>读取当前活动草稿（jobs\draft\draft.json；无草稿时返回默认草稿）。</summary>
    /// <returns>草稿。</returns>
    public DeploymentDraft LoadDraft()
        => _drafts.TryLoad(DeploymentDraft.DefaultJobId, out _) ?? DeploymentDraft.CreateDefault();

    /// <summary>保存部署草稿（失败不抛出，避免打断界面操作）。</summary>
    /// <param name="draft">草稿。</param>
    public void SaveDraft(DeploymentDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        try
        {
            _drafts.Save(draft);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    /// <summary>读取执行中心状态快照（作业状态机 + 引导状态 + deploy-result.json 回读）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>状态快照。</returns>
    public async Task<DeploymentCenterSnapshot> GetCenterSnapshotAsync(CancellationToken cancellationToken = default)
    {
        ReconcilePreparedJobWithSession();
        var job = _jobs.FindLatest(out _);
        var staging = ResolveJobStaging(job) ?? PeBootOrchestrator.DefaultStagingDirectory;
        var result = ReadStagedResult(staging);
        var bootPending = false;
        try
        {
            var status = await GetBootStatusAsync(cancellationToken).ConfigureAwait(false);
            bootPending = !string.IsNullOrWhiteSpace(status.PendingBootSequence);
        }
        catch (Exception exception) when (
            exception is BcdException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
        }

        var state = DeploymentCenterStateResolver.Resolve(
            new DeploymentCenterFacts(job, bootPending, result.Exists, result.Succeeded));
        var progress = DeploymentProgressStore.TryLoad(staging, out _);
        var lastProgress = progress is null
            ? null
            : progress.Title + "（" + progress.StageId + "，" + progress.Outcome + "）";
        var evidenceText = ReadFirstBootEvidence();
        return new DeploymentCenterSnapshot(
            state,
            job,
            staging,
            result.Exists,
            result.Succeeded,
            result.Summary,
            lastProgress,
            BuildReportText(state, job, staging, result, evidenceText, lastProgress));
    }

    /// <summary>请求立即重启进入自动安装环境（调用方必须先经人工确认）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否成功发起重启与失败说明。</returns>
    public async Task<(bool Succeeded, string? Error)> RebootForInstallAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _runner.RunAsync(new ProcessRequest
            {
                FileName = "shutdown.exe",
                Arguments = ["/r", "/t", "5", "/c", "DesktopOps: 重启进入自动安装环境"],
                Timeout = TimeSpan.FromSeconds(30)
            }, cancellationToken).ConfigureAwait(false);
            return result.Succeeded
                ? (true, null)
                : (false, "重启命令返回退出码 " + result.ExitCode.ToString(CultureInfo.InvariantCulture) + "。");
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            return (false, exception.Message);
        }
    }

    /// <summary>只读预检：采集当前事实并交由 DeploymentPreflightEvaluator 评估（不产生任何写操作）。</summary>
    /// <param name="carrierPath">FirPE 载体路径（界面当前值）。</param>
    /// <param name="stagingDirectory">暂存目录（界面当前值）。</param>
    /// <param name="bootConflict">是否已知存在引导配置冲突。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>预检结果列表。</returns>
    public async Task<IReadOnlyList<PreflightCheck>> EvaluatePreflightAsync(
        string? carrierPath,
        string stagingDirectory,
        bool bootConflict = false,
        CancellationToken cancellationToken = default)
    {
        var image = _session.AcquiredImage;
        var target = DescribeTarget();
        var carrier = carrierPath?.Trim().Trim('"') ?? string.Empty;
        var carrierProvided = carrier.Length > 0;
        var carrierExists = false;
        if (carrierProvided)
        {
            try
            {
                carrierExists = File.Exists(carrier) || Directory.Exists(carrier);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }
        }

        var stagingProvided = !string.IsNullOrWhiteSpace(stagingDirectory);
        var stagingOnSystem = false;
        if (stagingProvided)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(stagingDirectory.Trim()));
                var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
                stagingOnSystem = root is not null && string.Equals(root, systemRoot, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }

        var bootPending = false;
        try
        {
            var status = await GetBootStatusAsync(cancellationToken).ConfigureAwait(false);
            bootPending = !string.IsNullOrWhiteSpace(status.PendingBootSequence);
        }
        catch (Exception exception) when (
            exception is BcdException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
        }

        var job = _jobs.FindLatest(out _);
        var staging = ResolveJobStaging(job) ?? PeBootOrchestrator.DefaultStagingDirectory;
        var hasResult = ReadStagedResult(staging).Exists
            || File.Exists(Path.Combine(PeBootOrchestrator.DefaultStagingDirectory, PeGuidedPlanStore.ResultFileName));

        var isVirtualMachine = false;
        string? virtualMachinePlatform = null;
        if (_virtualMachine is not null)
        {
            var vm = await _virtualMachine.DetectAsync(cancellationToken).ConfigureAwait(false);
            isVirtualMachine = vm.IsVirtualMachine;
            virtualMachinePlatform = vm.Platform;
        }

        var storageDriverRequired = false;
        var storageDriverAvailable = false;
        string? storageControllerName = null;
        if (!isVirtualMachine && _storageControllers is not null)
        {
            var storage = await _storageControllers.DetectAsync(cancellationToken).ConfigureAwait(false);
            storageDriverRequired = storage.RequiresDriverInjection;
            // 当前系统能识别该控制器，说明驱动已加载；部署准备阶段会实际导出并再次校验。
            storageDriverAvailable = storage.RequiresDriverInjection;
            storageControllerName = storage.Kind switch
            {
                DesktopOps.Core.Drivers.StorageControllerKind.IntelVmd => "Intel VMD",
                DesktopOps.Core.Drivers.StorageControllerKind.AmdRaid => "AMD RAID",
                DesktopOps.Core.Drivers.StorageControllerKind.Ahci => "AHCI",
                DesktopOps.Core.Drivers.StorageControllerKind.Nvme => "NVMe",
                _ => null
            };
        }

        var facts = new DeploymentPreflightFacts
        {
            IsVirtualMachine = isVirtualMachine,
            VirtualMachinePlatform = virtualMachinePlatform,
            StorageDriverRequired = storageDriverRequired,
            StorageDriverAvailable = storageDriverAvailable,
            StorageControllerName = storageControllerName,
            IsElevated = IsCurrentProcessElevated(),
            OsBuildNumber = Environment.OSVersion.Version.Build,
            ImageAcquired = image is not null,
            ImageSha256Valid = image is { Sha256.Length: 64 } && image.Sha256.All(char.IsAsciiHexDigit),
            TargetReady = target.Ready,
            TargetMessage = target.Message,
            CarrierPathProvided = carrierProvided,
            CarrierPathExists = carrierExists,
            StagingDirectoryProvided = stagingProvided,
            StagingOnSystemDrive = stagingOnSystem,
            PendingBootSequence = bootPending,
            BootConflict = bootConflict,
            ExistingResultMarker = hasResult
        };
        return DeploymentPreflightEvaluator.Evaluate(facts);
    }

    private void PersistJobDraft(string jobId, PeDeployPlanOptions options)
    {
        try
        {
            var baseline = _drafts.TryLoadLatest(out _) ?? DeploymentDraft.CreateDefault(jobId);
            var draft = WizardDraftBinder.Capture(_session, baseline);
            draft.JobId = jobId;
            draft.StagingDirectory = options.StagingDirectory.Trim();
            if (!string.IsNullOrWhiteSpace(options.Description))
            {
                draft.Description = options.Description.Trim();
            }

            draft.CarrierKindIndex = (int)(options.CarrierKind ?? FirpeCarrierKind.Directory);
            draft.InjectedWimPath = options.WimPath;
            draft.InjectedSdiPath = options.SdiPath;
            draft.ModeIndex = options.Mode switch
            {
                PeGuidedMode.Probe => 1,
                PeGuidedMode.Auto => 2,
                _ => 0
            };
            draft.RebootOnSuccess = options.RebootOnSuccess;
            draft.EmitFirstBootEvidence = options.EmitFirstBootEvidence;
            draft.ConfirmToken = options.ConfirmToken ?? string.Empty;
            if (draft.SoftwareSelection is null && options.PostInstallSoftwareIds is not null)
            {
                draft.SoftwareSelection = options.PostInstallSoftwareIds
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(id => id.Trim())
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
            }

            _drafts.Save(draft);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    private List<DeferredDriverDirectory> _lastP4cAudioDeferred = [];

    private DeploymentDriverFirstLogon? BuildDriverFirstLogonNode()
    {
        if (_lastDriverPreparation is not { SkippedAllDrivers: false } prep)
        {
            return null;
        }

        var deferred = new List<DeferredDriverDirectory>();
        foreach (var item in prep.DeferredDriverDirectories.Concat(_lastP4cAudioDeferred))
        {
            if (deferred.Any(d => string.Equals(d.Directory, item.Directory, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            deferred.Add(item with { Locator = VolumePathLocator.TryCreate(item.Directory) });
        }

        if (deferred.Count == 0 && prep.GpuProtection is null)
        {
            return null;
        }

        var reportLocator = prep.Backup is { DestinationDirectory: not null } backup
            && !string.IsNullOrWhiteSpace(backup.DestinationDirectory)
            ? VolumePathLocator.TryCreate(Path.Combine(backup.DestinationDirectory, DriverDecisionReportStore.FileName))
            : null;
        return new DeploymentDriverFirstLogon(deferred, prep.GpuProtection)
        {
            DecisionReportLocator = reportLocator
        };
    }

    private DriverFeedOptions BuildDriverFeedOptions(PeDeployPlanOptions options)
    {
        var persisted = _settings?.Drivers;
        var allowDownload = options.AllowVendorDriverDownload ?? persisted?.AllowVendorDriverDownload ?? false;
        var offline = options.OfflineMode ?? persisted?.OfflineMode ?? false;
        return new DriverFeedOptions
        {
            AllowVendorDriverDownload = allowDownload,
            OfflineMode = offline,
            DownloadTimeout = TimeSpan.FromMinutes(Math.Clamp(persisted?.DownloadTimeoutMinutes ?? 10, 1, 120)),
            MaxRetries = Math.Clamp(persisted?.MaxRetries ?? 2, 0, 5),
            RetryBackoff = TimeSpan.FromSeconds(2),
            MaxDownloadBytes = Math.Max(32, persisted?.MaxDownloadMegabytes ?? 512) * 1024L * 1024L
        };
    }

    private async Task<StorageControllerInfo?> TryProbeStorageBeforeBackupAsync(CancellationToken cancellationToken)
    {
        if (_storageControllers is null)
        {
            return null;
        }

        try
        {
            return await _storageControllers.DetectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? ValidatePeWimForWrite(string? wimPath)
    {
        if (string.IsNullOrWhiteSpace(wimPath) || !File.Exists(wimPath))
        {
            return "检测到 Intel VMD / AMD RAID 存储控制器，但未提供有效的 FirPE WIM 路径（已在驱动备份导出前阻断，目标盘无写入残留）。";
        }

        try
        {
            using var stream = new FileStream(wimPath, FileMode.Open, FileAccess.Write, FileShare.Read);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "FirPE WIM 不可写（驱动备份前预检失败）：" + exception.Message;
        }
    }

    private static PeWimIndexSelection ResolvePeWimSelection()
    {
        try
        {
            var manifest = P4CDriverManifestLoader.LoadOptional(Path.Combine(AppContext.BaseDirectory, "manifests", "p4c"));
            var configured = manifest?.WimIndexSelection;
            if (configured is not null)
            {
                var names = (configured.NameContains ?? [])
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Select(n => n.Trim())
                    .ToList();
                return new PeWimIndexSelection(names.Count > 0 ? names : PeWimIndexSelection.Default.NameContains, configured.ExplicitIndex);
            }
        }
        catch (P4CManifestException)
        {
        }

        return PeWimIndexSelection.Default;
    }

    private bool IsWindowsUpdateDriverDisabledByOptimization()
    {
        if (_session.Optimization.CatalogSelection is null && !_session.Optimization.CatalogConfigured)
        {
            OptimizationSelectionMaterializer.EnsureMaterialized(_session, AppContext.BaseDirectory);
        }

        var selection = _session.Optimization.CatalogSelection;
        if (selection is null || selection.EnabledItems.Count == 0)
        {
            return false;
        }

        var conflictItems = DriverManifestLoader.LoadWindowsUpdateDisabledOptimizationItems(
            Path.Combine(AppContext.BaseDirectory, "manifests", "drivers"));
        return conflictItems.Any(item => selection.EnabledItems.Contains(item, StringComparer.Ordinal));
    }

    private static string? ResolveJobStaging(DeploymentJob? job)
        => !string.IsNullOrWhiteSpace(job?.PlanPath) ? Path.GetDirectoryName(job!.PlanPath) : null;

    /// <summary>从 deploy-result.json 回读的完整结果（含退出码、错误列表与逐步状态）。</summary>
    private sealed record StagedResultDetail(
        bool Exists,
        bool Succeeded,
        int? ExitCode,
        string? Summary,
        IReadOnlyList<string> Errors,
        IReadOnlyList<ResultStepLine> Steps);

    private sealed record ResultStepLine(string StepId, string Title, string Outcome);

    private static StagedResultDetail ReadStagedResult(string? stagingDirectory)
    {
        if (string.IsNullOrWhiteSpace(stagingDirectory))
        {
            return EmptyResult;
        }

        var path = Path.Combine(stagingDirectory, PeGuidedPlanStore.ResultFileName);
        if (!File.Exists(path))
        {
            return EmptyResult;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            var succeeded = root.TryGetProperty("succeeded", out var okElement)
                && okElement.ValueKind == JsonValueKind.True;
            var summary = JsonString(root, "summary");
            var exitCode = root.TryGetProperty("exitCode", out var codeElement)
                && codeElement.ValueKind == JsonValueKind.Number
                ? (int?)codeElement.GetInt32()
                : null;
            var errors = JsonStringArray(root, "errors");
            var steps = new List<ResultStepLine>();
            if (root.TryGetProperty("report", out var reportElement)
                && reportElement.ValueKind == JsonValueKind.Object
                && reportElement.TryGetProperty("steps", out var stepsElement)
                && stepsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var step in stepsElement.EnumerateArray())
                {
                    steps.Add(new ResultStepLine(
                        JsonString(step, "stepId") ?? string.Empty,
                        JsonString(step, "title") ?? string.Empty,
                        JsonString(step, "outcome") ?? string.Empty));
                }
            }

            return new StagedResultDetail(true, succeeded, exitCode, summary, errors, steps);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return EmptyResult;
        }
    }

    private static readonly StagedResultDetail EmptyResult = new(false, false, null, null, [], []);

    /// <summary>读取上次安装留下的首登证据（firstboot-ok.txt）与自清理报告（cleanup-report.json）。</summary>
    /// <returns>面向用户的证据文本；未找到时返回 null。</returns>
    private static string? ReadFirstBootEvidence()
    {
        string directory;
        try
        {
            var commonAppData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            directory = string.IsNullOrWhiteSpace(commonAppData)
                ? @"C:\ProgramData\DesktopOps"
                : Path.Combine(commonAppData, "DesktopOps");
        }
        catch (Exception exception) when (exception is ArgumentException or PlatformNotSupportedException)
        {
            directory = @"C:\ProgramData\DesktopOps";
        }

        try
        {
            var markerPath = Path.Combine(directory, FirstLogonScriptBuilder.EvidenceFileName);
            var reportPath = Path.Combine(directory, FirstLogonScriptBuilder.CleanupReportFileName);
            var markerFound = File.Exists(markerPath);
            string? reportText = null;
            if (File.Exists(reportPath))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(reportPath));
                var root = document.RootElement;
                var task = JsonString(root, "task") ?? FirstLogonScriptBuilder.TaskName;
                var jobId = JsonString(root, "jobId");
                var completed = JsonString(root, "completedAtUtc");
                var evidence = JsonString(root, "evidence");

                var builder = new StringBuilder();
                builder.Append("任务 " + task);
                if (!string.IsNullOrWhiteSpace(jobId))
                {
                    builder.Append("（作业 " + jobId + "）");
                }

                builder.Append("；完成时间（UTC）" + (completed ?? "未知"));
                builder.Append("；首登证据 " + (evidence ?? "未知"));
                if (root.TryGetProperty("actions", out var actionsElement)
                    && actionsElement.ValueKind == JsonValueKind.Array)
                {
                    var parts = new List<string>();
                    foreach (var action in actionsElement.EnumerateArray())
                    {
                        parts.Add(JsonString(action, "id") + "：" + JsonString(action, "status"));
                    }

                    if (parts.Count > 0)
                    {
                        builder.Append("；清理 " + string.Join("、", parts));
                    }
                }

                reportText = builder.ToString();
            }

            if (!markerFound && reportText is null)
            {
                return null;
            }

            return (markerFound ? "首登证据：已到达桌面（firstboot-ok）。" : string.Empty)
                + (reportText is null ? string.Empty : " 自清理报告：" + reportText);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string? JsonString(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static List<string> JsonStringArray(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                items.Add(item.GetString()!);
            }
        }

        return items;
    }

    private static string? DescribeStagingSpace(string? stagingDirectory)
    {
        if (string.IsNullOrWhiteSpace(stagingDirectory))
        {
            return null;
        }

        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(stagingDirectory.Trim()));
            if (string.IsNullOrWhiteSpace(root))
            {
                return null;
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return null;
            }

            return (drive.AvailableFreeSpace / 1024.0 / 1024.0 / 1024.0).ToString("0.0", CultureInfo.CurrentCulture) + " GB 可用";
        }
        catch (Exception exception) when (
            exception is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static string BuildReportText(
        DeploymentCenterState state,
        DeploymentJob? job,
        string? staging,
        StagedResultDetail result,
        string? evidenceText,
        string? lastProgress)
    {
        var builder = new StringBuilder();
        builder.AppendLine("状态：" + state switch
        {
            DeploymentCenterState.Draft => "尚未开始准备",
            DeploymentCenterState.Prepared => "安装文件已准备好，尚未设置开机启动项",
            DeploymentCenterState.BootRegistered => "已设置开机启动项，等待重启安装",
            DeploymentCenterState.Completed => "安装已完成",
            _ => "安装未完成"
        });
        if (job is not null)
        {
            builder.AppendLine("作业：" + job.JobId + "（" + job.State + "）");
            builder.AppendLine("更新时间（本地）：" + job.UpdatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture));
        }

        if (!string.IsNullOrWhiteSpace(staging))
        {
            var space = DescribeStagingSpace(staging);
            builder.AppendLine("安装文件目录：" + staging + (space is null ? string.Empty : "（" + space + "）"));
        }

        if (result.Exists)
        {
            builder.AppendLine("安装结果：已读到结果文件（" + (result.Succeeded ? "成功" : "失败")
                + (result.ExitCode is int code ? "，退出码 " + code.ToString(CultureInfo.InvariantCulture) : string.Empty) + "）");
            if (!string.IsNullOrWhiteSpace(result.Summary))
            {
                builder.AppendLine("结果摘要：" + result.Summary);
            }

            if (result.Steps.Count > 0)
            {
                builder.AppendLine("执行步骤：");
                foreach (var step in result.Steps)
                {
                    builder.AppendLine("  · [" + TranslateOutcome(step.Outcome) + "] " + step.Title + "（" + step.StepId + "）");
                }
            }

            if (result.Errors.Count > 0)
            {
                builder.AppendLine("错误：");
                foreach (var error in result.Errors)
                {
                    builder.AppendLine("  - " + error);
                }
            }
        }
        else
        {
            builder.AppendLine("安装结果：尚未读到安装结果文件");
        }

        if (!string.IsNullOrWhiteSpace(lastProgress))
        {
            builder.AppendLine("最近进度：" + lastProgress);
        }

        if (!string.IsNullOrWhiteSpace(evidenceText))
        {
            builder.AppendLine("首次启动证据：" + evidenceText);
        }

        if (state == DeploymentCenterState.BootRegistered)
        {
            builder.AppendLine("说明：若已重启但仍回到当前系统，开机启动项可能已失效，请取消本次引导后重新开始。");
        }
        else if (state == DeploymentCenterState.Failed)
        {
            builder.AppendLine("说明：电脑没有完成安装。可以点击“重试安装”重新准备；若多次失败，请打开日志查看原因。");
        }

        return builder.ToString().TrimEnd();
    }

    private static string TranslateOutcome(string? outcome) => outcome switch
    {
        "executed" => "已执行",
        "skipped" => "跳过",
        "planned" => "计划",
        "notEvaluated" => "待复核",
        "blocked" => "阻断",
        "failed" => "失败",
        _ => outcome ?? "未知"
    };

    private static bool IsCurrentProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private PeBootOrchestrator CreateBootOrchestrator()
        => new(new BcdService(_runner, _logger), _logger);

    private TargetSnapshot ResolveTarget()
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
        var driveRoot = !string.IsNullOrWhiteSpace(volume?.DriveLetter)
            ? volume!.DriveLetter!.TrimEnd(':') + ":"
            : volume?.Path?.TrimEnd('\\');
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
            bootMode,
            driveRoot);
    }

    private static PeDeployPrepareResult FailPrepare(string error)
        => new(false, string.Empty, string.Empty, 0, null, [error]);

    /// <summary>介质卷上的计划书容灾目录（介质根去掉 DesktopOpsMedia 后的同级 DesktopOpsPE）。</summary>
    /// <param name="mediaRoot">介质根（如 D:\DesktopOpsMedia 或 C:\Mount\Data\DesktopOpsMedia）。</param>
    /// <returns>容灾目录；无法推导时返回空串。</returns>
    internal static string PlanReserveDirectoryOf(string mediaRoot)
    {
        if (string.IsNullOrWhiteSpace(mediaRoot))
        {
            return string.Empty;
        }

        var trimmed = mediaRoot.TrimEnd('\\');
        var parent = Path.GetDirectoryName(trimmed);
        if (string.IsNullOrEmpty(parent))
        {
            return string.Empty;
        }

        return Path.Combine(parent, "DesktopOpsPE");
    }

    /// <summary>把暂存目录内容（计划 + 模板 + 信任公钥）复制到介质卷的容灾目录（best-effort）。</summary>
    /// <param name="stagingDirectory">主暂存目录。</param>
    /// <param name="mediaRoot">介质根（可为 null：Probe 模式不落位介质）。</param>
    /// <returns>失败原因；成功或无需执行时为 null。</returns>
    internal static string? TryStagePlanReserveCopy(string stagingDirectory, string? mediaRoot)
    {
        var reserve = PlanReserveDirectoryOf(mediaRoot ?? string.Empty);
        if (reserve.Length == 0)
        {
            return null;
        }

        try
        {
            var stagingFull = Path.GetFullPath(stagingDirectory.Trim());
            var reserveFull = Path.GetFullPath(reserve);
            if (string.Equals(stagingFull.TrimEnd('\\'), reserveFull.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                return null; // 介质与暂存同卷同目录：无需副本。
            }

            Directory.CreateDirectory(reserveFull);
            foreach (var file in Directory.EnumerateFiles(stagingFull, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(stagingFull, file);
                if (!relative.StartsWith("security", StringComparison.OrdinalIgnoreCase)
                    && !relative.StartsWith("templates", StringComparison.OrdinalIgnoreCase)
                    && !relative.StartsWith("firstlogon", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(relative, "deploy-plan.json", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(relative, "unattend.xml", StringComparison.OrdinalIgnoreCase))
                {
                    continue; // 只复制计划链所需工件（PE 侧暂存自检要求首登脚本随计划同卷可用），驱动备份等大目录留在原卷。
                }

                var target = Path.Combine(reserveFull, relative);
                var targetDirectory = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(targetDirectory))
                {
                    Directory.CreateDirectory(targetDirectory);
                }

                File.Copy(file, target, overwrite: true);
            }

            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return exception.Message;
        }
    }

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
        DeployBootMode BootMode,
        string? DriveRoot);
}
