using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DesktopOps.Core.Deployment;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Unattend;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Security;

namespace DesktopOps.Infrastructure.Pe.Guided;

/// <summary>PE 内 pe-guided 向导：计划加载 → 环境守门 → 确认串 → 复用 P4 部署链 → 结果回写 → 重启询问。</summary>
public sealed class PeGuidedOrchestrator
{
    /// <summary>部署链委托（单测注入伪实现；缺省构造 DeployStageExecutor）。</summary>
    /// <param name="request">阶段请求。</param>
    /// <param name="options">模式。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>阶段报告。</returns>
    public delegate Task<StageReport> StageDeployRunner(
        DeployStageRequest request,
        StageExecutionOptions options,
        CancellationToken cancellationToken);

    private const long BytesPerGb = 1024L * 1024 * 1024;
    private const string RamLogDirectory = @"X:\DesktopOps";
    private const string UnattendFileName = "unattend.xml";

    /// <summary>暂存目录内外置首登脚本的子目录名。</summary>
    public const string FirstLogonScriptsDirectoryName = "firstlogon";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly Encoding Utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    private readonly IProcessRunner _runner;
    private readonly IEnvironmentProbe _probe;
    private readonly IStructuredLogger? _logger;
    private readonly StageDeployRunner _runDeploy;
    private readonly IPeGuidedProgress? _progress;
    private readonly IBcdTrustAnchorStager _trustAnchorStager;
    private readonly Func<IReadOnlyList<string>> _stagingRoots;

    /// <summary>创建编排器。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="probe">环境探针。</param>
    /// <param name="runDeploy">部署链委托（测试注入；缺省 DeployStageExecutor）。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    /// <param name="progress">控制台进度呈现器（可选；仅真实执行启用）。</param>
    /// <param name="trustAnchorStager">BCD 授权信任锚暂存器（可选；缺省使用本机 CNG 服务）。</param>
    /// <param name="stagingRoots">暂存根枚举委托（测试注入；缺省按本机实际盘符 + 兜底根）。</param>
    public PeGuidedOrchestrator(
        IProcessRunner runner,
        IEnvironmentProbe probe,
        StageDeployRunner? runDeploy = null,
        IStructuredLogger? logger = null,
        IPeGuidedProgress? progress = null,
        IBcdTrustAnchorStager? trustAnchorStager = null,
        Func<IReadOnlyList<string>>? stagingRoots = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _runDeploy = runDeploy
            ?? ((request, options, cancellationToken) =>
                new DeployStageExecutor(_runner, _probe).RunAsync(request, options, cancellationToken));
        _logger = logger;
        _progress = progress;
        _trustAnchorStager = trustAnchorStager
            ?? new CngBcdApprovalService(_runner, DesktopOpsPaths.CreateDefault());
        _stagingRoots = stagingRoots ?? (() => PeGuidedPlanStore.EnumerateLiveStagingRoots());
    }

    /// <summary>主机端 prepare：校验计划、复制 diskpart 模板、写入 deploy-plan.json。</summary>
    /// <param name="request">请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>prepare 结果。</returns>
    public async Task<PeGuidedPrepareOutcome> PrepareAsync(
        PeGuidedPrepareRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = PeGuidedPlanValidator.Validate(request.Plan).ToList();
        if (!Directory.Exists(request.TemplatesRoot))
        {
            errors.Add("diskpart 模板目录不存在：" + request.TemplatesRoot);
        }

        if (errors.Count > 0)
        {
            return new PeGuidedPrepareOutcome(false, string.Empty, string.Empty, 0, errors);
        }

        var staging = Path.GetFullPath(request.StagingDirectory);
        Directory.CreateDirectory(staging);
        var (copied, templatesDirectory) = CopyTemplates(request.TemplatesRoot, staging);
        if (copied == 0)
        {
            return new PeGuidedPrepareOutcome(false, string.Empty, templatesDirectory, 0,
                ["模板目录下没有 *.tpl 文件：" + request.TemplatesRoot]);
        }

        if (!string.IsNullOrWhiteSpace(request.Plan.BcdToken))
        {
            var trustError = await EnsureTrustAnchorStagedAsync(staging, cancellationToken)
                .ConfigureAwait(false);
            if (trustError is not null)
            {
                return new PeGuidedPrepareOutcome(false, string.Empty, templatesDirectory, 0, [trustError]);
            }
        }

        var planFile = PeGuidedPlanStore.Save(request.Plan, staging);
        await LogAsync("pe-guided.prepare", planFile, request.Plan.Mode.ToString()).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return new PeGuidedPrepareOutcome(true, planFile, templatesDirectory, copied, []);
    }

    /// <summary>主机端 prepare（v2 闭环计划）：校验计划、写真实 unattend、复制模板、写 deploy-plan.json。</summary>
    /// <param name="request">请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>prepare 结果。</returns>
    public async Task<DeploymentPlanPrepareOutcome> PrepareDeploymentPlanAsync(
        DeploymentPlanPrepareRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Prepare 阶段允许 auto 计划尚未 CNG 签名（App 在最终确认/注册引导时签发）；带 bcdApproval 的计划仍做结构+绑定校验。
        var errors = DeploymentPlanValidator.Validate(request.Plan, DeploymentPlanValidationMode.Prepare).ToList();
        if (!Directory.Exists(request.TemplatesRoot))
        {
            errors.Add("diskpart 模板目录不存在：" + request.TemplatesRoot);
        }

        if (errors.Count > 0)
        {
            return new DeploymentPlanPrepareOutcome(false, string.Empty, string.Empty, 0, errors);
        }

        var staging = Path.GetFullPath(request.StagingDirectory);
        Directory.CreateDirectory(staging);

        if (!string.IsNullOrWhiteSpace(request.UnattendContent))
        {
            File.WriteAllText(Path.Combine(staging, UnattendFileName), request.UnattendContent, Utf8NoBom);
        }

        var scriptsDirectory = Path.Combine(staging, FirstLogonScriptsDirectoryName);
        if (Directory.Exists(scriptsDirectory))
        {
            Directory.Delete(scriptsDirectory, recursive: true);
        }

        if (request.FirstLogonScripts.Count > 0)
        {
            foreach (var script in request.FirstLogonScripts)
            {
                if (string.IsNullOrWhiteSpace(script.FileName)
                    || !string.Equals(Path.GetFileName(script.FileName), script.FileName, StringComparison.Ordinal))
                {
                    return new DeploymentPlanPrepareOutcome(
                        false, string.Empty, string.Empty, 0, ["首登脚本文件名非法：" + script.FileName]);
                }
            }

            Directory.CreateDirectory(scriptsDirectory);
            foreach (var script in request.FirstLogonScripts)
            {
                File.WriteAllText(Path.Combine(scriptsDirectory, script.FileName), script.Content, Utf8Bom);
            }
        }

        var (copied, templatesDirectory) = CopyTemplates(request.TemplatesRoot, staging);
        if (copied == 0)
        {
            return new DeploymentPlanPrepareOutcome(false, string.Empty, templatesDirectory, 0,
                ["模板目录下没有 *.tpl 文件：" + request.TemplatesRoot]);
        }

        if (request.Plan.BcdApproval is not null)
        {
            var trustError = await EnsureTrustAnchorStagedAsync(staging, cancellationToken)
                .ConfigureAwait(false);
            if (trustError is not null)
            {
                return new DeploymentPlanPrepareOutcome(false, string.Empty, templatesDirectory, 0, [trustError]);
            }
        }

        var planFile = DeploymentPlanStore.Save(request.Plan, staging);
        await LogAsync("pe-guided.prepare-v2", planFile, request.Plan.Mode.ToString()).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return new DeploymentPlanPrepareOutcome(true, planFile, templatesDirectory, copied, []);
    }

    private static (int Copied, string TemplatesDirectory) CopyTemplates(string templatesRoot, string staging)
    {
        var templatesDirectory = Path.Combine(staging, "templates", "diskpart");
        Directory.CreateDirectory(templatesDirectory);
        var copied = 0;
        foreach (var file in Directory.EnumerateFiles(templatesRoot, "*.tpl"))
        {
            File.Copy(file, Path.Combine(templatesDirectory, Path.GetFileName(file)), overwrite: true);
            copied++;
        }

        return (copied, templatesDirectory);
    }

    private async Task<string?> EnsureTrustAnchorStagedAsync(
        string staging,
        CancellationToken cancellationToken)
    {
        try
        {
            await _trustAnchorStager.StageTrustAnchorAsync(staging, cancellationToken)
                .ConfigureAwait(false);
            return null;
        }
        catch (BcdApprovalException exception)
        {
            return exception.Message;
        }
        catch (FilePermissionLockException exception)
        {
            return "收紧 BCD 授权信任锚 ACL 失败（fail-closed）：" + exception.Message;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "准备 BCD 授权信任锚失败：" + exception.Message;
        }
    }

    /// <summary>PE 内运行向导。</summary>
    /// <param name="runRequest">运行请求。</param>
    /// <param name="interaction">交互抽象。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行结果。</returns>
    public async Task<PeGuidedOutcome> RunAsync(
        PeGuidedRunRequest runRequest,
        PeGuidedInteraction interaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runRequest);
        ArgumentNullException.ThrowIfNull(interaction);
        var write = interaction.WriteLine;

        write("DesktopOps PE 向导（pe-guided）");
        write("  环境自检：WinPE 与提权 ...");
        if (!await _probe.IsWinPeAsync(cancellationToken).ConfigureAwait(false))
        {
            return Fail(StageExitCodes.NotPe, "非 WinPE 环境：pe-guided 只能在 PE 内运行；本机重装请在 Windows 内使用 deploy 执行链。", null, null, []);
        }

        if (!await _probe.IsElevatedAsync(cancellationToken).ConfigureAwait(false))
        {
            return Fail(StageExitCodes.Guard, "非提权环境：pe-guided 需要管理员权限（PE 内应为 SYSTEM），硬阻断。", null, null, []);
        }

        // 计划定位与加载（v1/v2 兼容：v2 降维为 v1 并携带 unattend 源路径与自清理清单）
        // PE 内盘符漂移/磁盘离线兜底：先按实际盘符枚举；仍找不到时联机磁盘并补盘符后重试。
        var stagingRoots = _stagingRoots();
        var planFile = PeGuidedPlanStore.FindPlanFile(runRequest.PlanPath, runRequest.StagingDirectory, stagingRoots);
        if (planFile is null
            && string.IsNullOrWhiteSpace(runRequest.PlanPath)
            && string.IsNullOrWhiteSpace(runRequest.StagingDirectory))
        {
            write("  未命中计划：尝试联机磁盘并为无盘符卷分配盘符（BIOS 存储模式变更或 SAN 离线时磁盘无盘符）…");
            var assignment = await new PeVolumeLetterAssigner(_runner)
                .EnsureAsync(cancellationToken).ConfigureAwait(false);
            foreach (var note in assignment.Notes)
            {
                write("  · " + note);
            }

            stagingRoots = _stagingRoots();
            planFile = PeGuidedPlanStore.FindPlanFile(null, null, stagingRoots);
        }

        PeGuidedPlan plan;
        string? unattendSourcePath = null;
        DeploymentCleanup? cleanup = null;
        string? jobId = null;
        DeploymentPlan? v2Plan = null;
        if (planFile is null)
        {
            write("未找到 deploy-plan.json（--plan/--staging/实际盘符与挂载点枚举/联机补盘符后仍未命中）：进入手动选择。");
            var adHoc = await ReadAdHocPlanAsync(interaction, cancellationToken).ConfigureAwait(false);
            if (adHoc is null)
            {
                return Fail(StageExitCodes.Guard, "手动选择被取消（输入结束）：不执行任何变更。", null, null, []);
            }

            plan = adHoc;
        }
        else
        {
            write("  计划文件：" + planFile);
            if (!TryLoadPlan(planFile, out plan, out unattendSourcePath, out cleanup, out jobId, out v2Plan, out var loadErrors))
            {
                return Fail(StageExitCodes.Guard, "计划校验失败：" + string.Join("；", loadErrors), null, planFile, loadErrors.ToArray());
            }
        }

        // BCD 授权绑定上下文必须在任何 MediaRoot 覆盖之前按原始计划计算（信封签名绑定的是已落盘计划）。
        var approvalContext = v2Plan is not null
            ? BcdApprovalPlanBinding.CreateV2Context(v2Plan)
            : BcdApprovalPlanBinding.CreateV1Context(plan);

        var errors = PeGuidedPlanValidator.Validate(plan, validateBcdApproval: v2Plan is null);
        if (errors.Count > 0)
        {
            return Fail(StageExitCodes.Guard, "计划校验失败：" + string.Join("；", errors), plan, planFile, errors.ToArray());
        }

        if (plan.Mode == PeGuidedMode.Auto && !runRequest.AutoFlag)
        {
            return Fail(StageExitCodes.Guard,
                "计划为 auto 模式但命令行缺少 --auto：拒绝执行（双重确认缺失）。", plan, planFile, []);
        }

        var planDirectory = planFile is null ? null : Path.GetDirectoryName(planFile);
        var templatesRoot = ResolveTemplatesRoot(runRequest, planDirectory);
        if (templatesRoot is null)
        {
            return Fail(StageExitCodes.Environment,
                "未找到 diskpart 模板目录（templates\\diskpart）：请用 --templates-root 指定或先运行 pe-guided prepare。",
                plan, planFile, []);
        }

        if (!string.IsNullOrWhiteSpace(runRequest.MediaRootOverride))
        {
            plan = plan with { MediaRoot = runRequest.MediaRootOverride! };
        }

        var dryRun = plan.Mode == PeGuidedMode.Probe;
        if (!dryRun && v2Plan?.Staging is { } staging)
        {
            var stagingErrors = VerifyStagingFiles(staging, planDirectory, stagingRoots);
            if (stagingErrors.Count > 0)
            {
                return Fail(StageExitCodes.Guard,
                    "暂存目录自检失败：" + string.Join("；", stagingErrors), plan, planFile, stagingErrors.ToArray());
            }
        }

        if (!dryRun && !runRequest.Force)
        {
            var existingMarker = await TryFindExistingResultAsync(planDirectory, cancellationToken).ConfigureAwait(false);
            if (existingMarker is not null)
            {
                return Fail(StageExitCodes.Guard,
                    "目标分区已存在部署结果标记（" + existingMarker + "）；如确认重新部署请追加 --force。", plan, planFile, []);
            }
        }

        var trustPublicKeyPath = dryRun
            ? null
            : ResolveTrustPublicKeyPath(
                planDirectory,
                runRequest.StagingDirectory,
                plan.Mode == PeGuidedMode.Auto);
        BcdTrustAnchorData? trustAnchor = null;
        if (!dryRun)
        {
            if (trustPublicKeyPath is null)
            {
                return Fail(StageExitCodes.Guard,
                    "未找到 BCD 授权信任公钥（暂存目录 security\\" + (plan.Mode == PeGuidedMode.Auto ? BcdTrustAnchorStore.AutoTrustFileName : BcdTrustAnchorStore.TrustFileName) + "）：请重新 prepare 后再执行。",
                    plan, planFile, []);
            }

            trustAnchor = BcdTrustAnchorStore.Load(trustPublicKeyPath, out var trustError);
            if (trustAnchor is null)
            {
                return Fail(StageExitCodes.Guard,
                    "BCD 授权信任公钥无效（" + (trustError ?? "未知错误") + "）：拒绝执行。",
                    plan, planFile, [trustError ?? "信任公钥无效"]);
            }
        }

        // 确认串采集与 BCD 签名授权信封校验（在建任何盘符/阶段前完成）
        string? confirmToken;
        string? bcdToken;
        if (plan.Mode == PeGuidedMode.Auto)
        {
            confirmToken = plan.ConfirmToken;
            bcdToken = plan.BcdToken;
            if (trustAnchor is null || string.IsNullOrWhiteSpace(bcdToken))
            {
                return Fail(StageExitCodes.Guard,
                    "auto 模式缺少 BCD 签名授权信封：拒绝执行（请在准备端经 CNG 签名或 deploy bcd-authorize 签发）。",
                    plan, planFile, []);
            }

            var verification = trustAnchor.Verify(bcdToken, approvalContext, DateTimeOffset.UtcNow);
            if (!verification.Valid)
            {
                var verifyErrors = verification.Errors.Count > 0 ? verification.Errors.ToArray() : ["BCD 授权信封无效"];
                return Fail(StageExitCodes.Guard,
                    "auto 模式 BCD 签名授权信封校验失败：" + string.Join("；", verifyErrors),
                    plan, planFile, verifyErrors);
            }

            write("  auto 模式：主确认串由计划固化，BCD 签名授权信封验签通过（keyId="
                + verification.Payload!.KeyId + "）。");
        }
        else if (plan.Mode == PeGuidedMode.Manual)
        {
            var expected = PeGuidedPlanValidator.TryBuildExpectedToken(plan)!;
            var tokens = PromptTokens(interaction, plan, expected, trustAnchor!, approvalContext, cancellationToken);
            if (tokens is null)
            {
                return Fail(StageExitCodes.Guard, "确认串校验失败（含 BCD 签名授权信封；3 次不通过或输入结束）：不执行任何变更。", plan, planFile, []);
            }

            (confirmToken, bcdToken) = tokens.Value;
        }
        else
        {
            confirmToken = null;
            bcdToken = null;
            write("  probe 模式：仅渲染 dry-run 计划，零变更、不重启。");
        }

        // 进度心跳与可见控制台输出（仅真实执行：写 <暂存目录>\progress.json 与 X:\DesktopOps\progress.json）。
        var progressDirectories = new List<string>();
        if (!dryRun)
        {
            if (!string.IsNullOrWhiteSpace(planDirectory))
            {
                progressDirectories.Add(planDirectory);
            }

            progressDirectories.Add(RamLogDirectory);
        }

        var presenter = dryRun ? null : _progress;
        Action<StageStepResult>? stepProgress = progressDirectories.Count == 0 && presenter is null
            ? null
            : step => ReportStepProgress(step, progressDirectories, jobId, write, presenter);
        var execution = new StageExecutionOptions
        {
            DryRun = dryRun,
            AllowMutatingOperations = !dryRun,
            StepStarted = presenter is null ? null : presenter.StepStarted,
            StepProgress = presenter is null ? null : presenter.StepDetail,
            StepCompleted = stepProgress
        };

        // 共享前置挂载（链内 D02 幂等探测到已挂载会跳过；介质解析发生在链首，必须先挂）
        if (!dryRun && !string.IsNullOrWhiteSpace(plan.ShareUnc))
        {
            var mountError = await EnsureShareMountedAsync(plan, cancellationToken).ConfigureAwait(false);
            if (mountError is not null)
            {
                return Fail(StageExitCodes.Guard, mountError, plan, planFile, []);
            }
        }

        var emitFirstBootEvidence = runRequest.EmitFirstBootEvidence || plan.EmitFirstBootEvidence;
        var evidenceShareUnc = string.IsNullOrWhiteSpace(runRequest.FirstBootEvidenceShareUnc)
            ? null
            : runRequest.FirstBootEvidenceShareUnc!.Trim();

        // unattend 源通常位于目标系统分区的暂存目录，会在 D08 格式化时被清除；
        // 真实执行前先读入内存并随请求传入，同时在任何磁盘变更前校验存在性。
        string? unattendContent = null;
        if (!dryRun && !string.IsNullOrWhiteSpace(unattendSourcePath))
        {
            if (!File.Exists(unattendSourcePath))
            {
                var missingUnattend = "unattend 源文件不存在：" + unattendSourcePath + "（已在任何磁盘变更前阻断）。";
                return Fail(
                    StageExitCodes.Guard,
                    missingUnattend,
                    plan,
                    planFile,
                    [missingUnattend]);
            }

            try
            {
                unattendContent = await File.ReadAllTextAsync(unattendSourcePath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                var readError = "读取 unattend 源文件失败：" + unattendSourcePath + "：" + exception.Message;
                return Fail(
                    StageExitCodes.Environment,
                    readError,
                    plan,
                    planFile,
                    [readError]);
            }
        }

        // 外置首登脚本同样位于暂存目录（可能位于将被格式化的目标分区），在磁盘变更前读入内存。
        IReadOnlyList<FirstLogonScriptFile> firstLogonScripts = [];
        if (!dryRun && unattendContent is not null && !string.IsNullOrWhiteSpace(planDirectory))
        {
            var scriptsDirectory = Path.Combine(planDirectory, FirstLogonScriptsDirectoryName);
            if (Directory.Exists(scriptsDirectory))
            {
                try
                {
                    var loaded = new List<FirstLogonScriptFile>();
                    foreach (var file in Directory.EnumerateFiles(scriptsDirectory, "*.ps1")
                                 .OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
                    {
                        loaded.Add(new FirstLogonScriptFile(
                            Path.GetFileName(file),
                            await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false)));
                    }

                    firstLogonScripts = loaded;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    var readError = "读取外置首登脚本失败：" + scriptsDirectory + "：" + exception.Message;
                    return Fail(StageExitCodes.Environment, readError, plan, planFile, [readError]);
                }
            }
        }

        var stageRequest = BuildStageRequest(
            plan, templatesRoot, confirmToken, bcdToken, approvalContext, trustPublicKeyPath,
            unattendSourcePath, unattendContent, emitFirstBootEvidence, evidenceShareUnc,
            cleanup, jobId, firstLogonScripts, v2Plan?.DriverFirstLogon);
        write(string.Create(CultureInfo.InvariantCulture,
            $"执行部署链（{(dryRun ? "dry-run" : "真实执行")}）：磁盘 {plan.DiskNumber}、Windows 分区 {plan.WindowsPartitionNumber}、ESP {(plan.EspPartitionNumber?.ToString(CultureInfo.InvariantCulture) ?? "无")}、索引 {plan.InstallIndex}。"));
        await LogAsync("pe-guided.run", planFile ?? "<ad-hoc>", plan.Mode.ToString()).ConfigureAwait(false);

        if (!dryRun && progressDirectories.Count > 0)
        {
            WriteHeartbeat(progressDirectories, jobId, "preflight", "开始执行部署链", "running");
        }

        StageReport? report;
        try
        {
            report = await _runDeploy(stageRequest, execution, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            AbortProgress(presenter);
            throw;
        }
        catch (Exception exception) when (exception is IOException
            or System.ComponentModel.Win32Exception
            or InvalidOperationException
            or ArgumentException)
        {
            AbortProgress(presenter);
            return Fail(StageExitCodes.Environment, "部署链执行异常：" + exception.Message, plan, planFile, [exception.Message]);
        }

        var succeeded = !report.Blocked && report.ExitCode == StageExitCodes.Ok;
        if (presenter is not null)
        {
            try
            {
                presenter.Finish(succeeded, report.Blocked);
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException)
            {
            }
        }

        var summary = report.Blocked
            ? "部署链存在阻断：" + string.Join("；", report.BlockedReasons)
            : succeeded
                ? (dryRun ? "dry-run 计划渲染完成（零变更）。" : "部署链执行完成。")
                : "部署链执行失败（退出码 " + report.ExitCode.ToString(CultureInfo.InvariantCulture) + "）。";

        if (!dryRun && progressDirectories.Count > 0)
        {
            WriteHeartbeat(
                progressDirectories,
                jobId,
                "done",
                succeeded ? "部署链完成" : "部署链结束",
                succeeded ? "succeeded" : "failed");
        }

        var outcome = new PeGuidedOutcome(
            succeeded,
            report.Blocked,
            report.ExitCode,
            summary,
            report,
            plan,
            planFile,
            [],
            false,
            []);

        // 结果回写（RAM 卷 + 原暂存目录 +（真实执行后）目标盘与 ESP，逐目录 best-effort）
        var resultFiles = new List<string>();
        var artifact = PeGuidedResultArtifact.From(outcome);
        var directories = new List<string> { RamLogDirectory };
        if (!string.IsNullOrWhiteSpace(planDirectory))
        {
            directories.Add(planDirectory);
        }

        if (report is not null && !dryRun)
        {
            directories.Add(plan.WindowsLetter.TrimEnd(':', '\\') + @":\DesktopOps");
            if (plan.BootMode != DeployBootMode.Legacy)
            {
                directories.Add(plan.EspLetter.TrimEnd(':', '\\') + @":\DesktopOps");
            }
        }

        foreach (var directory in directories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var written = PeGuidedPlanStore.TryWriteResult(directory, artifact);
            if (written is not null)
            {
                resultFiles.Add(written);
            }

            AppendHookLog(directory, string.Create(CultureInfo.InvariantCulture,
                $"guided mode={plan.Mode} planId={report?.PlanId ?? "n/a"} blocked={report?.Blocked} exit={outcome.ExitCode} result={(succeeded ? "ok" : "fail")}"));
        }

        // 重启：auto 需计划显式固化；manual 由用户按键；probe 永不重启
        var rebootIssued = false;
        if (!dryRun && succeeded)
        {
            if (plan.Mode == PeGuidedMode.Auto && plan.RebootOnSuccess)
            {
                await ClearEspBootSequenceAsync(plan, cancellationToken).ConfigureAwait(false);
                rebootIssued = await RebootAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (plan.Mode == PeGuidedMode.Manual)
            {
                write("部署完成。输入 R 立即重启进入新系统；其他输入返回 PE 命令行。");
                var input = interaction.ReadLine();
                if (string.Equals(input?.Trim(), "R", StringComparison.OrdinalIgnoreCase))
                {
                    await ClearEspBootSequenceAsync(plan, cancellationToken).ConfigureAwait(false);
                    rebootIssued = await RebootAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }

        return outcome with { ResultFiles = resultFiles, RebootIssued = rebootIssued };
    }

    private static DeployStageRequest BuildStageRequest(
        PeGuidedPlan plan,
        string templatesRoot,
        string? confirmToken,
        string? bcdToken,
        BcdApprovalContext approvalContext,
        string? trustPublicKeyPath,
        string? unattendSourcePath,
        string? unattendContent,
        bool emitFirstBootEvidence,
        string? evidenceShareUnc,
        DeploymentCleanup? cleanup,
        string? jobId,
        IReadOnlyList<FirstLogonScriptFile> firstLogonScripts,
        DesktopOps.Core.Drivers.DeploymentDriverFirstLogon? driverFirstLogon = null)
        => new()
        {
            MediaRoot = plan.MediaRoot,
            ShareUnc = plan.ShareUnc,
            ShareLetter = plan.ShareLetter,
            DiskNumber = plan.DiskNumber,
            WindowsPartitionNumber = plan.WindowsPartitionNumber,
            EspPartitionNumber = plan.EspPartitionNumber ?? 0,
            BootMode = plan.BootMode,
            WindowsCapacityGb = plan.WindowsCapacityGb,
            Discriminator = plan.Discriminator,
            InstallIndex = plan.InstallIndex,
            WindowsLetter = plan.WindowsLetter,
            EspLetter = plan.EspLetter,
            WindowsLabel = plan.WindowsLabel,
            ConfirmToken = confirmToken,
            BcdToken = bcdToken,
            BcdApprovalContext = approvalContext,
            BcdTrustPublicKeyPath = trustPublicKeyPath,
            TemplatesRoot = templatesRoot,
            UnattendSourcePath = unattendSourcePath,
            UnattendContent = unattendContent,
            FirstLogonScripts = firstLogonScripts,
            EmitFirstBootEvidence = emitFirstBootEvidence,
            FirstBootEvidenceShareUnc = evidenceShareUnc,
            FirstLogonCleanup = cleanup,
            FirstLogonDrivers = driverFirstLogon,
            JobId = jobId,
            DriverDirs = plan.DriverDirs,
            DriverPackages = plan.DriverPackages
        };

    private string? ResolveTemplatesRoot(PeGuidedRunRequest runRequest, string? planDirectory)
    {
        if (!string.IsNullOrWhiteSpace(runRequest.TemplatesRoot))
        {
            var explicitRoot = Path.GetFullPath(runRequest.TemplatesRoot);
            return Directory.Exists(explicitRoot) ? explicitRoot : null;
        }

        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(planDirectory))
        {
            candidates.Add(Path.Combine(planDirectory, "templates", "diskpart"));
        }

        if (!string.IsNullOrWhiteSpace(runRequest.StagingDirectory))
        {
            candidates.Add(Path.Combine(Path.GetFullPath(runRequest.StagingDirectory), "templates", "diskpart"));
        }

        foreach (var root in _stagingRoots())
        {
            candidates.Add(Path.Combine(root, "templates", "diskpart"));
        }

        return candidates.FirstOrDefault(Directory.Exists);
    }

    private string? ResolveTrustPublicKeyPath(string? planDirectory, string? explicitStaging, bool unattended)
    {
        if (!string.IsNullOrWhiteSpace(planDirectory))
        {
            return BcdTrustAnchorStore.GetStagedTrustPath(planDirectory, unattended);
        }

        if (!string.IsNullOrWhiteSpace(explicitStaging))
        {
            return BcdTrustAnchorStore.GetStagedTrustPath(explicitStaging, unattended);
        }

        foreach (var root in _stagingRoots())
        {
            var candidate = BcdTrustAnchorStore.GetStagedTrustPath(root, unattended);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>加载计划：v2 降维为 v1 并提取 unattend 源路径；v1 原样返回。</summary>
    private static bool TryLoadPlan(
        string planFile,
        out PeGuidedPlan plan,
        out string? unattendSourcePath,
        out DeploymentCleanup? cleanup,
        out string? jobId,
        out DeploymentPlan? v2Plan,
        out IReadOnlyList<string> errors)
    {
        plan = null!;
        unattendSourcePath = null;
        cleanup = null;
        jobId = null;
        v2Plan = null;
        errors = [];

        var schemaVersion = PeekSchemaVersion(planFile);

        if (schemaVersion >= DeploymentPlan.CurrentSchemaVersion)
        {
            var v2 = DeploymentPlanStore.TryLoad(planFile, out var v2Error);
            if (v2 is null)
            {
                errors = [v2Error ?? "v2 计划读取失败"];
                return false;
            }

            // 结构校验 + 计划内容哈希与授权绑定校验（DeploymentPlanHasher.Verify）。
            var v2Errors = DeploymentPlanValidator.Validate(v2);
            if (v2Errors.Count > 0)
            {
                errors = v2Errors;
                return false;
            }

            // auto 闭环必须有与计划哈希一致的人工授权记录（fail-closed）。
            if (v2.Mode == DeploymentPlanMode.Auto && v2.Authorization is null)
            {
                errors = ["auto 模式计划缺少人工授权记录（authorization）：拒绝执行。"];
                return false;
            }

            plan = v2.ToPeGuidedPlan();
            cleanup = v2.Cleanup;
            jobId = string.IsNullOrWhiteSpace(v2.JobId) ? null : v2.JobId;
            v2Plan = v2;
            if (v2.Unattend is not null)
            {
                var directory = Path.GetDirectoryName(planFile);
                unattendSourcePath = directory is null
                    ? v2.Unattend.RelativePath
                    : Path.Combine(directory, v2.Unattend.RelativePath);
            }

            return true;
        }

        var v1 = PeGuidedPlanStore.TryLoad(planFile, out var v1Error);
        if (v1 is null)
        {
            errors = [v1Error ?? "计划文件读取失败"];
            return false;
        }

        plan = v1;
        return true;
    }

    private static List<string> VerifyStagingFiles(
        DeploymentStaging staging,
        string? planDirectory,
        IReadOnlyList<string>? stagingRoots = null,
        Func<string, bool>? directoryExists = null)
    {
        var errors = new List<string>();
        var exists = directoryExists ?? Directory.Exists;
        var root = ResolveStagingRoot(planDirectory, staging.Directory, stagingRoots, exists);
        if (root is null)
        {
            return ["暂存目录不存在：" + staging.Directory + "（已尝试计划目录与全部卷的 DesktopOpsPE）"];
        }

        var rootFull = Path.GetFullPath(root);
        var prefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;
        foreach (var file in staging.ExpectedFiles)
        {
            var relative = file.RelativePath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            string full;
            try
            {
                full = Path.GetFullPath(Path.Combine(rootFull, relative));
            }
            catch (ArgumentException)
            {
                errors.Add("暂存文件路径非法：" + file.RelativePath);
                continue;
            }

            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("暂存文件路径越界：" + file.RelativePath);
                continue;
            }

            var info = new FileInfo(full);
            if (!info.Exists)
            {
                errors.Add("缺少暂存文件：" + file.RelativePath);
                continue;
            }

            if (file.SizeBytes > 0 && info.Length != file.SizeBytes)
            {
                errors.Add("暂存文件大小不一致：" + file.RelativePath
                    + "（期望 " + file.SizeBytes.ToString(CultureInfo.InvariantCulture)
                    + "，实际 " + info.Length.ToString(CultureInfo.InvariantCulture) + "）");
                continue;
            }

            if (!string.IsNullOrWhiteSpace(file.Sha256) && !string.Equals(ComputeFileSha256(full), file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("暂存文件哈希不一致：" + file.RelativePath);
            }
        }

        return errors;
    }

    /// <summary>
    /// 解析暂存根目录：计划所在目录优先（与计划同卷，最可靠），其次计划记录的主机端路径（PE 内盘符可能漂移），
    /// 最后逐候选卷根下的 DesktopOpsPE 目录。
    /// </summary>
    internal static string? ResolveStagingRoot(
        string? planDirectory,
        string? recordedDirectory,
        IReadOnlyList<string>? stagingRoots,
        Func<string, bool>? directoryExists = null)
    {
        var exists = directoryExists ?? Directory.Exists;
        if (!string.IsNullOrWhiteSpace(planDirectory) && exists(planDirectory))
        {
            return planDirectory;
        }

        if (!string.IsNullOrWhiteSpace(recordedDirectory) && exists(recordedDirectory))
        {
            return recordedDirectory;
        }

        foreach (var root in stagingRoots ?? PeGuidedPlanStore.DefaultStagingRoots)
        {
            if (exists(root))
            {
                return root;
            }
        }

        return null;
    }

    private static string ComputeFileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static int PeekSchemaVersion(string planFile)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(planFile));
            if (document.RootElement.TryGetProperty("schemaVersion", out var element)
                && element.TryGetInt32(out var version))
            {
                return version;
            }
        }
        catch (JsonException)
        {
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return 1;
    }

    private static (string ConfirmToken, string BcdToken)? PromptTokens(
        PeGuidedInteraction interaction,
        PeGuidedPlan plan,
        string expectedToken,
        BcdTrustAnchorData trustAnchor,
        BcdApprovalContext approvalContext,
        CancellationToken cancellationToken)
    {
        var write = interaction.WriteLine;
        write(string.Empty);
        write("==== 即将执行的真实变更（不可撤销） ====");
        write(string.Create(CultureInfo.InvariantCulture, $"  目标磁盘：磁盘 {plan.DiskNumber} / Windows 分区 {plan.WindowsPartitionNumber}（{plan.WindowsCapacityGb} GB，判别串 {plan.Discriminator}）"));
        write(plan.EspPartitionNumber is { } esp
            ? "  ESP 分区：" + esp.ToString(CultureInfo.InvariantCulture)
            : "  ESP 分区：无（Legacy/MBR）");
        write("  操作：格式化目标分区 → 应用 install 索引 " + plan.InstallIndex.ToString(CultureInfo.InvariantCulture) + " → 写入引导 → unattend");
        write("  介质：" + (string.IsNullOrWhiteSpace(plan.MediaRoot) ? "（链内自动探测）" : plan.MediaRoot)
            + (string.IsNullOrWhiteSpace(plan.ShareUnc) ? string.Empty : "（共享 " + plan.ShareUnc + "）"));
        write("  主确认串：" + expectedToken);
        write("  BCD 覆盖授权：需要主机端 CNG 签发的 BCDSIG-v1 签名授权信封（绑定本计划哈希与目标，有效期不超过 10 分钟）。");
        write("=====================================");

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            write("请输入四要素主确认串（第 " + attempt.ToString(CultureInfo.InvariantCulture) + "/3 次）：");
            var confirm = interaction.ReadLine();
            if (confirm is null)
            {
                return null;
            }

            write("请粘贴 BCD 覆盖签名授权信封（BCDSIG-v1.<payload>.<signature>；例如主机端 deploy bcd-authorize 生成）：");
            var bcd = interaction.ReadLine();
            if (bcd is null)
            {
                return null;
            }

            var verification = trustAnchor.Verify(bcd, approvalContext, DateTimeOffset.UtcNow);
            if (DeployConfirmTokens.MatchesRToken(confirm, expectedToken) && verification.Valid)
            {
                return (confirm.Trim(), bcd.Trim());
            }

            var reason = verification.Valid
                ? "四要素主确认串不匹配。"
                : "BCD 签名授权信封无效：" + string.Join("；", verification.Errors);
            write("校验未通过：" + reason + " 请重试。");
        }

        return null;
    }

    private async Task<PeGuidedPlan?> ReadAdHocPlanAsync(
        PeGuidedInteraction interaction,
        CancellationToken cancellationToken)
    {
        var write = interaction.WriteLine;
        try
        {
            var snapshot = await new LocalDiskProbe(_runner).RunAsync(cancellationToken).ConfigureAwait(false);
            write("本机磁盘快照（只读）：");
            foreach (var disk in snapshot.Disks)
            {
                write(string.Create(CultureInfo.InvariantCulture,
                    $"  磁盘 {disk.Number}：{disk.FriendlyName ?? "?"}（{disk.PartitionStyle ?? "?"}，{(disk.Size ?? 0) / BytesPerGb} GB）"));
                foreach (var partition in snapshot.Partitions.Where(item => item.DiskNumber == disk.Number))
                {
                    write(string.Create(CultureInfo.InvariantCulture,
                        $"    分区 {partition.DiskNumber}:{partition.PartitionNumber}  大小 {(partition.Size ?? 0) / (1024 * 1024)} MB  类型 {partition.GptType ?? partition.Type ?? "?"}"));
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 本机快照探测为 best-effort（PE 缺少 PowerShell/Storage 模块或命令缺失）：继续手动输入。
            write("磁盘快照不可用（" + exception.Message + "）：可直接输入编号，最终以 diskpart 布局复测为准。");
        }

        int? ReadInt(string prompt)
        {
            write(prompt);
            var text = interaction.ReadLine();
            if (text is null)
            {
                return null;
            }

            return int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
        }

        string? ReadText(string prompt)
        {
            write(prompt);
            return interaction.ReadLine()?.Trim();
        }

        var diskNumber = ReadInt("目标磁盘序号：");
        var windowsPartition = ReadInt("Windows 安装分区号：");
        var espPartition = ReadInt("ESP 分区号（Legacy 留空回车）：");
        var capacityGb = ReadInt("Windows 分区容量（GB）：");
        var index = ReadInt("install 映像索引：");
        var mediaRoot = ReadText("安装介质根（如 Z:\\win10；留空自动探测）：");
        if (diskNumber is null || windowsPartition is null || capacityGb is null || index is null)
        {
            return null;
        }

        return new PeGuidedPlan
        {
            Mode = PeGuidedMode.Manual,
            Description = "PE 内手动选择（ad-hoc）",
            DiskNumber = diskNumber.Value,
            WindowsPartitionNumber = windowsPartition.Value,
            EspPartitionNumber = espPartition,
            WindowsCapacityGb = capacityGb.Value,
            InstallIndex = index.Value,
            MediaRoot = mediaRoot ?? string.Empty
        };
    }

    private async Task<string?> EnsureShareMountedAsync(PeGuidedPlan plan, CancellationToken cancellationToken)
    {
        var letter = plan.ShareLetter.TrimEnd(':', '\\') + ":";

        // 匿名挂载（null session）：PE 以 SYSTEM 运行时无需凭据参数即走匿名会话；
        // 不传 /user:guest，避免 Guest 被禁用时踩 1331/1385。
        var mount = await _runner.RunAsync(new ProcessRequest
        {
            FileName = "net.exe",
            Arguments = ["use", letter, plan.ShareUnc, "/persistent:no"],
            Timeout = TimeSpan.FromSeconds(30)
        }, cancellationToken).ConfigureAwait(false);

        if (mount.Succeeded)
        {
            return null;
        }

        // mount 非零时复查是否已挂载（device-in-use 等场景）
        var query = await _runner.RunAsync(new ProcessRequest
        {
            FileName = "net.exe",
            Arguments = ["use", letter],
            Timeout = TimeSpan.FromSeconds(10)
        }, cancellationToken).ConfigureAwait(false);

        return query.Succeeded && query.StandardOutput.Contains(plan.ShareUnc, StringComparison.OrdinalIgnoreCase)
            ? null
            : "共享挂载失败（" + letter + " → " + plan.ShareUnc + "）：" + StageRunner.FailureMessage(mount);
    }

    private static void WriteHeartbeat(
        IReadOnlyList<string> directories,
        string? jobId,
        string stageId,
        string title,
        string outcome)
    {
        var heartbeat = new DeploymentProgressHeartbeat(
            DeploymentProgressHeartbeat.HeartbeatKind,
            jobId,
            stageId,
            title,
            outcome,
            DateTimeOffset.UtcNow);
        foreach (var directory in directories)
        {
            DeploymentProgressStore.TryWrite(directory, heartbeat);
        }
    }

    private static void ReportStepProgress(
        StageStepResult step,
        IReadOnlyList<string> directories,
        string? jobId,
        Action<string> write,
        IPeGuidedProgress? progress = null)
    {
        WriteHeartbeat(directories, jobId, step.StepId, step.Title, step.Outcome.ToString());
        if (progress is not null)
        {
            try
            {
                progress.StepCompleted(step);
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException)
            {
            }

            return;
        }

        var outcomeText = step.Outcome switch
        {
            StageStepOutcome.Executed => "完成",
            StageStepOutcome.Skipped => "跳过",
            StageStepOutcome.Planned => "计划",
            StageStepOutcome.NotEvaluated => "待复核",
            StageStepOutcome.Blocked => "阻断",
            _ => "失败"
        };
        write("  [" + outcomeText + "] " + step.Title + "（" + step.StepId + "）");
    }

    private static void AbortProgress(IPeGuidedProgress? progress)
    {
        if (progress is null)
        {
            return;
        }

        try
        {
            progress.Abort();
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
        }
    }

    private async Task<string?> TryFindExistingResultAsync(string? planDirectory, CancellationToken cancellationToken)
    {
        // 快速路径：先查计划目录与 PE RAM 日志目录的结果文件（不依赖 PowerShell/Storage 模块，保证 PE 内也能防重入）。
        if (!string.IsNullOrWhiteSpace(planDirectory))
        {
            var stagedResult = Path.Combine(planDirectory, PeGuidedPlanStore.ResultFileName);
            if (File.Exists(stagedResult))
            {
                return stagedResult;
            }
        }

        var ramResult = Path.Combine(RamLogDirectory, PeGuidedPlanStore.ResultFileName);
        if (File.Exists(ramResult))
        {
            return ramResult;
        }

        try
        {
            var snapshot = await new LocalDiskProbe(_runner).RunAsync(cancellationToken).ConfigureAwait(false);
            foreach (var volume in snapshot.Volumes)
            {
                var letter = volume.DriveLetter?.TrimEnd(':');
                if (string.IsNullOrWhiteSpace(letter))
                {
                    continue;
                }

                var marker = letter + @":\DesktopOps\" + PeGuidedPlanStore.ResultFileName;
                if (File.Exists(marker))
                {
                    return marker;
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // best-effort 预检：PE 缺少 PowerShell/Storage 模块时无法探测既有标记；格式化为最终状态，继续执行。
        }

        return null;
    }

    private async Task<bool> RebootAsync(CancellationToken cancellationToken)
    {
        var result = await _runner.RunAsync(new ProcessRequest
        {
            FileName = "shutdown.exe",
            Arguments = ["/r", "/t", "10", "/c", "DesktopOps deploy complete, rebooting to new system in 10s"],
            Timeout = TimeSpan.FromMinutes(1)
        }, cancellationToken).ConfigureAwait(false);
        await LogAsync("pe-guided.reboot", "shutdown.exe", result.ExitCode.ToString(CultureInfo.InvariantCulture))
            .ConfigureAwait(false);
        return result.Succeeded;
    }

    private async Task ClearEspBootSequenceAsync(PeGuidedPlan plan, CancellationToken cancellationToken)
    {
        if (plan.BootMode == DeployBootMode.Legacy)
        {
            return;  // Legacy 无 ESP BCD。
        }

        var espLetter = plan.EspLetter.TrimEnd(':', '\\') + ":";
        var storePath = espLetter + @"\EFI\Microsoft\Boot\BCD";
        try
        {
            var result = await _runner.RunAsync(new ProcessRequest
            {
                FileName = "bcdedit.exe",
                Arguments = ["/store", storePath, "/deletevalue", "{bootmgr}", "bootsequence"],
                Timeout = TimeSpan.FromSeconds(30)
            }, cancellationToken).ConfigureAwait(false);
            await LogAsync(
                    "pe-guided.clear-esp-bootsequence", storePath,
                    result is null ? "n/a" : result.ExitCode.ToString(CultureInfo.InvariantCulture))
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException or System.ComponentModel.Win32Exception)
        {
            // best-effort：清 bootsequence 失败不阻断重启（D09e 已删 ESP BCD，此处为兜底）。
            await LogAsync("pe-guided.clear-esp-bootsequence-failed", storePath, exception.Message)
                .ConfigureAwait(false);
        }
    }

    private static void AppendHookLog(string directory, string line)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var sanitized = DesktopOps.Core.Logging.LogRedactor.RedactText(line)
                .Replace("\r", " ", StringComparison.Ordinal)
                .Replace("\n", " ", StringComparison.Ordinal);
            File.AppendAllText(
                Path.Combine(directory, "hook-result.log"),
                DateTime.Now.ToString("yyyy/MM/dd ddd HH:mm:ss.ff", CultureInfo.InvariantCulture)
                    + " " + sanitized + Environment.NewLine,
                Utf8NoBom);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static PeGuidedOutcome Fail(
        int exitCode,
        string error,
        PeGuidedPlan? plan,
        string? planFile,
        IReadOnlyList<string> errors)
        => new(false, exitCode == StageExitCodes.Guard, exitCode, error, null, plan, planFile, [], false, errors);

    private Task LogAsync(string message, string target, string? detail)
        => _logger?.LogAsync(
            LogEntry.Create(
                LogLevel.Information,
                message,
                null,
                new Dictionary<string, object?>
                {
                    ["target"] = target,
                    ["detail"] = detail
                }),
            CancellationToken.None) ?? Task.CompletedTask;
}
