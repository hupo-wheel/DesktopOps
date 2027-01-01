using System.Globalization;
using System.Text;
using DesktopOps.Core.Deployment;
using DesktopOps.Core.Drivers;
using DesktopOps.Core.Unattend;
using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Security;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>客户机段（WinRE）请求。</summary>
public sealed record DeployStageRequest
{
    /// <summary>安装介质根（如 D:）；留空则自动探测 sources\install.wim|esd。</summary>
    public string MediaRoot { get; init; } = string.Empty;

    /// <summary>共享 UNC。</summary>
    public string ShareUnc { get; init; } = @"\\172.16.20.1\VM_Share";

    /// <summary>共享挂载盘符。</summary>
    public string ShareLetter { get; init; } = "Z:";

    /// <summary>目标磁盘序号。</summary>
    public int DiskNumber { get; init; }

    /// <summary>目标 Windows 分区号。</summary>
    public int WindowsPartitionNumber { get; init; }

    /// <summary>ESP 分区号（UEFI 必需；Legacy/MBR 忽略）。</summary>
    public int EspPartitionNumber { get; init; }

    /// <summary>引导固件模式（默认 Auto：PE 内按 PEFirmwareType 探测；Legacy 使用 MBR + 活动分区）。</summary>
    public DeployBootMode BootMode { get; init; } = DeployBootMode.Auto;

    /// <summary>目标 Windows 分区容量（GB，用于四要素确认串）。</summary>
    public int WindowsCapacityGb { get; init; }

    /// <summary>确认串判别字段（卷标或 SN 后 4 位；卷标不可用时 WINDOWS）。</summary>
    public string Discriminator { get; init; } = "WINDOWS";

    /// <summary>install 索引。</summary>
    public int InstallIndex { get; init; }

    /// <summary>Windows 盘符。</summary>
    public string WindowsLetter { get; init; } = "W:";

    /// <summary>ESP 盘符。</summary>
    public string EspLetter { get; init; } = "S:";

    /// <summary>格式化卷标。</summary>
    public string WindowsLabel { get; init; } = "WINDOWS";

    /// <summary>用户提供的四要素主确认串。</summary>
    public string? ConfirmToken { get; init; }

    /// <summary>BCD 覆盖签名授权信封（BCDSIG-v1）。</summary>
    public string? BcdToken { get; init; }

    /// <summary>BCD 授权绑定上下文（planSha256/jobId/目标四要素，由计划重新计算）。</summary>
    public BcdApprovalContext? BcdApprovalContext { get; init; }

    /// <summary>BCD 授权信任公钥路径（暂存目录 security\bcd-trust-v1.pub；PE 内从固定路径读取）。</summary>
    public string? BcdTrustPublicKeyPath { get; init; }

    /// <summary>BCD 授权消费账本路径覆盖（测试用；缺省按固件写入 ESP 或目标系统卷固定路径）。</summary>
    public string? BcdConsumptionLedgerPathOverride { get; init; }

    /// <summary>diskpart 模板根目录（templates\diskpart）。</summary>
    public required string TemplatesRoot { get; init; }

    /// <summary>unattend 写入路径覆盖（测试用；缺省 W:\Windows\Panther\unattend.xml）。</summary>
    public string? UnattendPathOverride { get; init; }

    /// <summary>unattend 源文件路径（PE 内可见；提供则复制其内容到 Panther，缺省用内置默认 XML）。</summary>
    public string? UnattendSourcePath { get; init; }

    /// <summary>unattend 源内容（优先于 UnattendSourcePath；部署前预读，避免格式化目标分区后源文件丢失）。</summary>
    public string? UnattendContent { get; init; }

    /// <summary>外置首登脚本（由 D12 写入目标系统 Windows\Setup\Scripts\DesktopOps，供 unattend 短命令引用）。</summary>
    public IReadOnlyList<FirstLogonScriptFile> FirstLogonScripts { get; init; } = [];

    /// <summary>是否在 unattend 中写入首次登录证据标记（specialize 注册 SYSTEM onlogon 任务回传“已到桌面”）。</summary>
    public bool EmitFirstBootEvidence { get; init; }

    /// <summary>首登证据共享 UNC（可选；空则仅写新系统本地证据文件）。</summary>
    public string? FirstBootEvidenceShareUnc { get; init; }

    /// <summary>首登自清理动作清单（可选；v2 计划 Cleanup 节点）。</summary>
    public DeploymentCleanup? FirstLogonCleanup { get; init; }

    /// <summary>首登延后驱动与显卡保护节点（可选；v2 计划 DriverFirstLogon 节点）。</summary>
    public DeploymentDriverFirstLogon? FirstLogonDrivers { get; init; }

    /// <summary>作业标识（可选；写入首登清理报告用于关联作业存储）。</summary>
    public string? JobId { get; init; }

    /// <summary>离线驱动目录（DISM /Add-Driver /Recurse；Win7 新平台教程式支持；为空跳过）。</summary>
    public IReadOnlyList<string> DriverDirs { get; init; } = [];

    /// <summary>离线补丁包（.msu/.cab，如 KB2990941/KB3087873；为空跳过）。</summary>
    public IReadOnlyList<string> DriverPackages { get; init; } = [];
}

/// <summary>客户机段执行器：环境/提权/确认串守门 → 盘符 → 布局复测 → 格式化 → 应用 → 引导 → feature → unattend。</summary>
public sealed class DeployStageExecutor
{
    private readonly IProcessRunner _runner;
    private readonly IEnvironmentProbe _probe;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<string, bool> _rootExists;

    /// <summary>创建执行器。</summary>
    /// <param name="runner">进程执行器（diskpart/dism/bcdboot/net/wpeinit 全部经此）。</param>
    /// <param name="probe">环境探针（reg query / whoami）。</param>
    /// <param name="clock">时钟（测试注入）。</param>
    /// <param name="rootExists">盘符根存在性探测（测试注入；缺省 Directory.Exists）。</param>
    public DeployStageExecutor(
        IProcessRunner runner,
        IEnvironmentProbe probe,
        Func<DateTimeOffset>? clock = null,
        Func<string, bool>? rootExists = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _clock = clock ?? (() => DateTimeOffset.Now);
        _rootExists = rootExists ?? Directory.Exists;
    }

    /// <summary>执行客户机段（dry-run 只渲染命令与脚本，不写盘不启动进程）。</summary>
    /// <param name="request">请求。</param>
    /// <param name="options">模式。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>阶段报告。</returns>
    public async Task<StageReport> RunAsync(
        DeployStageRequest request,
        StageExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        options.EnsureConsistent();
        ValidateRequest(request);

        var now = _clock();
        var planId = "p4c-stage-deploy-"
            + now.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
            + (options.DryRun ? "-dryrun" : "-exec");

        var steps = new List<StageStepResult>();
        var reasons = new List<string>();
        var exitCode = StageExitCodes.Ok;

        StageReport Finish()
            => new("deploy", planId, options.DryRun, now.ToUniversalTime(), steps, reasons.Count > 0, reasons, exitCode);

        void Record(StageStepResult step, int failCode)
        {
            steps.Add(step);
            if (step.IsBlocking)
            {
                reasons.Add(step.StepId + "：" + (step.Message ?? "失败"));
                if (exitCode == StageExitCodes.Ok)
                {
                    exitCode = failCode;
                }
            }

            options.StepCompleted?.Invoke(step);
        }

        void BeginStep(string stepId, string title)
        {
            if (options.StepStarted is null)
            {
                return;
            }

            try
            {
                options.StepStarted(stepId, title);
            }
            catch (Exception)
            {
                // 进度显示失败不得中断部署。
            }
        }

        void ReportDetail(string stepId, double percent)
        {
            if (options.StepProgress is null)
            {
                return;
            }

            try
            {
                options.StepProgress(new StageStepProgress(stepId, percent, "复制镜像"));
            }
            catch (Exception)
            {
                // 进度显示失败不得中断部署。
            }
        }

        var expectedToken = DeployConfirmTokens.BuildRToken(
            request.DiskNumber,
            request.WindowsPartitionNumber,
            request.Discriminator,
            request.WindowsCapacityGb * 1024L * 1024 * 1024);
        var tokenMatches = DeployConfirmTokens.MatchesRToken(request.ConfirmToken, expectedToken);
        var bcdVerification = EvaluateBcdApproval(request, now);
        var bcdMatches = bcdVerification.Valid;
        var bcdError = bcdMatches ? null : string.Join("；", bcdVerification.Errors);
        var tokensOk = tokenMatches && bcdMatches;

        var mediaResolved = ResolveMedia(request, out var mediaRoot, out var mediaFormat, out var mediaNote);
        var mediaDisplay = mediaResolved ? mediaRoot : "<MEDIA_ROOT>";
        var windowsDrive = request.WindowsLetter.TrimEnd(':', '\\') + ":";
        var espDrive = request.EspLetter.TrimEnd(':', '\\') + ":";
        var applyDir = windowsDrive + "\\";

        // 真实执行：先预检环境/提权/确认串；任何一项失败即停，不启动任何进程、不写任何盘。
        if (!options.DryRun)
        {
            BeginStep("G01.preflight-pe", "环境校验（MiniNT 注册表）");
            var isPe = await _probe.IsWinPeAsync(cancellationToken).ConfigureAwait(false);
            var peStep = BuildPeStep("G01.preflight-pe", "预检：", isPe);
            Record(peStep, StageExitCodes.NotPe);
            if (peStep.IsBlocking)
            {
                return Finish();
            }

            BeginStep("G02.preflight-elevation", "提权校验（高完整性令牌）");
            var elevated = await _probe.IsElevatedAsync(cancellationToken).ConfigureAwait(false);
            var elevationStep = BuildElevationStep("G02.preflight-elevation", "预检：", elevated);
            Record(elevationStep, StageExitCodes.Guard);
            if (elevationStep.IsBlocking)
            {
                return Finish();
            }

            BeginStep("G03.preflight-tokens", "确认串校验（四要素 + BCD 签名授权）");
            var tokenStep = BuildTokenStep(
                "G03.preflight-tokens", "预检：", expectedToken, request, tokensOk, tokenMatches, bcdMatches, bcdError, bcdVerification, dryRun: false);
            Record(tokenStep, StageExitCodes.Guard);
            if (tokenStep.IsBlocking)
            {
                return Finish();
            }
        }

        // D00 引导固件探测（UEFI → GPT+ESP；Legacy → MBR+活动分区；未知固件真实执行 fail-closed）
        BeginStep("D00.firmware", "引导固件探测（PEFirmwareType）");
        var (firmwareStep, bootMode) = await ResolveFirmwareAsync(request, options, cancellationToken)
            .ConfigureAwait(false);
        Record(firmwareStep, StageExitCodes.Guard);
        if (!options.DryRun && firmwareStep.IsBlocking)
        {
            return Finish();
        }

        var legacy = bootMode == DeployBootMode.Legacy;
        var templates = LoadTemplates(request.TemplatesRoot, legacy, cancellationToken);
        var assignScript = RenderAssignLetters(templates.AssignLetters, request, legacy);
        var verifyScript = RenderVerifyLayout(templates.VerifyLayout, request, legacy);
        var formatScript = RenderFormat(templates.Format, request);

        // D01 wpeinit（幂等：真实模式先探测网络是否已初始化；已就绪不重跑，避免重置既有网络与共享映射）
        StageStepResult wpeinitStep;
        if (options.DryRun)
        {
            wpeinitStep = new StageStepResult(
                "D01.wpeinit", "初始化 WinPE（wpeinit）", "wpeinit.exe", StageStepOutcome.Planned, null,
                "真实执行先探测：ipconfig 输出已含 IPv4（网络已初始化）则跳过；否则执行 wpeinit。", null);
        }
        else
        {
            BeginStep("D01.wpeinit", "初始化 WinPE（wpeinit）");
            var ipconfig = await _runner.RunAsync(new ProcessRequest
            {
                FileName = "ipconfig.exe",
                Arguments = [],
                Timeout = TimeSpan.FromMinutes(1)
            }, cancellationToken).ConfigureAwait(false);
            wpeinitStep = ipconfig.StandardOutput.Contains("IPv4", StringComparison.OrdinalIgnoreCase)
                ? new StageStepResult(
                    "D01.wpeinit", "初始化 WinPE（wpeinit）", "ipconfig.exe（探测：网络已初始化）",
                    StageStepOutcome.Skipped, null,
                    "网络已初始化（ipconfig 检测到 IPv4）：跳过 wpeinit（幂等，不重置既有网络与共享映射）。", null)
                : await StageRunner.RunAsync(
                    _runner, options, "D01.wpeinit", "初始化 WinPE（wpeinit）", "wpeinit.exe",
                    [], TimeSpan.FromMinutes(10), null, cancellationToken).ConfigureAwait(false);
        }

        if (!options.DryRun
            && wpeinitStep.IsBlocking
            && string.IsNullOrWhiteSpace(request.ShareUnc)
            && string.IsNullOrWhiteSpace(request.ShareLetter))
        {
            // PE 缺网卡驱动时 wpeinit 网络初始化失败很常见；纯本地介质部署不需要网络，不因此中断部署链。
            wpeinitStep = wpeinitStep with
            {
                Outcome = StageStepOutcome.Skipped,
                Message = "wpeinit 网络初始化失败（本地介质部署不需要网络，已继续执行；若后续需要共享介质，请确认 PE 已含网卡驱动）。"
                    + "原始输出：" + (wpeinitStep.Message ?? "无")
                    + "；钩子日志见 X:\\DesktopOps\\hook.log"
            };
        }

        Record(wpeinitStep, StageExitCodes.Failure);
        if (!options.DryRun && wpeinitStep.IsBlocking)
        {
            return Finish();
        }

        // D02 网络共享（未配置共享：本地介质部署跳过；配置时幂等探测，已挂载到目标 UNC 跳过，被其他目标占用则阻断且不自动解除用户映射）
        StageStepResult shareStep;
        if (string.IsNullOrWhiteSpace(request.ShareUnc) || string.IsNullOrWhiteSpace(request.ShareLetter))
        {
            shareStep = new StageStepResult(
                "D02.share", "挂载共享（net use）", "（未配置共享）",
                StageStepOutcome.Skipped, null,
                "计划未配置共享（本地介质路径）：跳过 net use。", null);
        }
        else if (options.DryRun)
        {
            shareStep = new StageStepResult(
                "D02.share", "挂载共享（net use）",
                StageRunner.CommandLine("net.exe", ["use", request.ShareLetter, request.ShareUnc, "/persistent:no"]),
                StageStepOutcome.Planned, null,
                "真实执行先探测：已挂载到目标 UNC 则跳过；被其他目标占用则阻断（不自动解除用户映射）；未挂载才执行 net use。",
                null);
        }
        else
        {
            BeginStep("D02.share", "挂载共享（net use）");
            var existing = await _runner.RunAsync(new ProcessRequest
            {
                FileName = "net.exe",
                Arguments = ["use", request.ShareLetter],
                Timeout = TimeSpan.FromMinutes(1)
            }, cancellationToken).ConfigureAwait(false);
            if (existing.Succeeded && existing.StandardOutput.Contains(request.ShareUnc, StringComparison.OrdinalIgnoreCase))
            {
                shareStep = new StageStepResult(
                    "D02.share", "挂载共享（net use）",
                    StageRunner.CommandLine("net.exe", ["use", request.ShareLetter]),
                    StageStepOutcome.Skipped, existing.ExitCode,
                    "共享已挂载（" + request.ShareLetter + " → " + request.ShareUnc + "）：跳过 net use（幂等）。", null);
            }
            else if (existing.Succeeded)
            {
                shareStep = new StageStepResult(
                    "D02.share", "挂载共享（net use）",
                    StageRunner.CommandLine("net.exe", ["use", request.ShareLetter]),
                    StageStepOutcome.Blocked, existing.ExitCode,
                    request.ShareLetter + " 已被其他目标占用；程序不自动解除用户映射。输出："
                        + StageRunner.Excerpt(existing.StandardOutput)
                        + "；请手动执行 net use " + request.ShareLetter + " /delete 后重试。", null);
            }
            else
            {
                shareStep = await StageRunner.RunAsync(
                    _runner, options, "D02.share", "挂载共享（net use）", "net.exe",
                    ["use", request.ShareLetter, request.ShareUnc, "/persistent:no"],
                    TimeSpan.FromMinutes(2), null, cancellationToken).ConfigureAwait(false);
            }
        }

        Record(shareStep, shareStep.Outcome == StageStepOutcome.Blocked
            ? StageExitCodes.Guard
            : StageExitCodes.Failure);
        if (!options.DryRun && shareStep.IsBlocking)
        {
            return Finish();
        }

        // G04 介质前置守门（fail-closed）：真实执行必须在任何格式化前解析到安装介质。
        // 共享挂载（D02）后复测一次，兼容 MediaRoot 位于共享盘符（Z:\…）的场景。
        if (!options.DryRun)
        {
            if (!mediaResolved)
            {
                mediaResolved = ResolveMedia(request, out mediaRoot, out mediaFormat, out mediaNote);
                mediaDisplay = mediaResolved ? mediaRoot : "<MEDIA_ROOT>";
            }

            if (!mediaResolved)
            {
                var mediaGuard = new StageStepResult(
                    "G04.preflight-media", "预检：安装介质", "（MediaRoot/自动探测）",
                    StageStepOutcome.Blocked, null,
                    "无法定位安装介质：" + mediaNote + "；已中止，未格式化任何分区。", null);
                Record(mediaGuard, StageExitCodes.Environment);
                return Finish();
            }
        }

        // D03 盘符分配（幂等：真实模式所需盘符均已存在则跳过，不重分配）
        var assignTitle = legacy
            ? "分配盘符 " + windowsDrive + "（diskpart 模板；Legacy/MBR 无 ESP）"
            : "分配盘符 " + windowsDrive + "/" + espDrive + "（diskpart 模板）";
        var lettersReady = legacy
            ? _rootExists(applyDir)
            : _rootExists(applyDir) && _rootExists(espDrive + "\\");
        StageStepResult assignStep;
        if (!options.DryRun && lettersReady)
        {
            assignStep = new StageStepResult(
                "D03.assign-letters", assignTitle, "（跳过：盘符已存在）", StageStepOutcome.Skipped, null,
                "盘符已存在（" + windowsDrive + (legacy ? string.Empty : " / " + espDrive)
                    + "）：跳过分配（幂等）；磁盘/分区身份仍由 D07 复测把关。",
                assignScript);
        }
        else
        {
            BeginStep("D03.assign-letters", assignTitle);
            assignStep = await RunDiskpartScriptAsync(
                options, "D03.assign-letters", assignTitle, assignScript, cancellationToken).ConfigureAwait(false);
        }
        Record(assignStep, StageExitCodes.Failure);
        if (!options.DryRun && assignStep.IsBlocking)
        {
            return Finish();
        }

        // D04 环境校验（PE）
        StageStepResult envStep;
        if (!options.DryRun)
        {
            envStep = BuildPeStep("D04.env-check", string.Empty, isPe: true, cachedFrom: "G01");
        }
        else
        {
            var isPe = await _probe.IsWinPeAsync(cancellationToken).ConfigureAwait(false);
            envStep = BuildPeStep("D04.env-check", string.Empty, isPe);
        }

        Record(envStep, StageExitCodes.NotPe);

        // D05 提权校验
        StageStepResult elevationCheckStep;
        if (!options.DryRun)
        {
            elevationCheckStep = BuildElevationStep("D05.elevation-check", string.Empty, elevated: true, cachedFrom: "G02");
        }
        else
        {
            var elevated = await _probe.IsElevatedAsync(cancellationToken).ConfigureAwait(false);
            elevationCheckStep = BuildElevationStep("D05.elevation-check", string.Empty, elevated);
        }

        Record(elevationCheckStep, StageExitCodes.Guard);

        // D06 确认串
        var tokenStepInChain = options.DryRun
            ? BuildTokenStep(
                "D06.confirm-tokens", string.Empty, expectedToken, request, tokensOk, tokenMatches, bcdMatches, bcdError, bcdVerification, dryRun: true)
            : BuildTokenStep(
                "D06.confirm-tokens", string.Empty, expectedToken, request, tokensOk, tokenMatches, bcdMatches, bcdError, bcdVerification, dryRun: false, cachedFrom: "G03");
        Record(tokenStepInChain, StageExitCodes.Guard);

        // D07 布局复测（读-only）
        StageStepResult verifyStep;
        if (options.DryRun)
        {
            verifyStep = new StageStepResult(
                "D07.verify-layout", "布局复测（diskpart select/detail，只读）",
                DiskpartCommandLine("D07.verify-layout"), StageStepOutcome.Planned, null,
                "将解析磁盘/分区选择回显，失败一律 fail-closed。", verifyScript);
        }
        else
        {
            BeginStep("D07.verify-layout", "布局复测（diskpart select/detail，只读）");
            var scriptPath = WriteTempScript("D07.verify-layout", verifyScript);
            var result = await _runner.RunAsync(new ProcessRequest
            {
                FileName = "diskpart.exe",
                Arguments = ["/s", scriptPath],
                Timeout = TimeSpan.FromMinutes(5)
            }, cancellationToken).ConfigureAwait(false);
            var verified = result.Succeeded && (legacy
                ? EspLayoutVerifier.Verify(result.StandardOutput, request.DiskNumber, request.WindowsPartitionNumber)
                : EspLayoutVerifier.Verify(
                    result.StandardOutput, request.DiskNumber, request.WindowsPartitionNumber, request.EspPartitionNumber));
            verifyStep = new StageStepResult(
                "D07.verify-layout", "布局复测（diskpart select/detail，只读）",
                DiskpartCommandLine("D07.verify-layout"),
                verified ? StageStepOutcome.Executed : StageStepOutcome.Blocked,
                result.ExitCode,
                verified
                    ? legacy
                        ? "布局复测通过：磁盘 " + request.DiskNumber + "、Windows 分区 " + request.WindowsPartitionNumber
                            + "（Legacy/MBR，无 ESP）。"
                        : "布局复测通过：磁盘 " + request.DiskNumber + "、Windows 分区 " + request.WindowsPartitionNumber
                            + "、ESP 分区 " + request.EspPartitionNumber + "。"
                    : "布局复测不一致或输出无法解析（R02 fail-closed）：diskpart 输出未确认期望的磁盘/分区回显。"
                        + "若 PE 中完全看不到目标磁盘，可能是磁盘处于 Intel VMD / AMD RAID 模式而 PE 启动镜像未注入阵列驱动，"
                        + "或分区已被改动；已中止且未执行格式化。"
                        + "输出摘录：" + StageRunner.Excerpt(result.StandardOutput),
                verifyScript);
        }

        Record(verifyStep, StageExitCodes.Guard);
        if (!options.DryRun && verifyStep.IsBlocking)
        {
            return Finish();
        }

        // D08 格式化（UEFI 复用方案 R 模板；Legacy 使用 MBR 模板并标记活动分区）
        var formatTitle = legacy
            ? "格式化 Windows 分区并标记活动分区（diskpart 模板，MBR/BIOS）"
            : "格式化 Windows 分区（diskpart 模板）";
        
        // 修复：格式化前把镜像复制到非系统分区（避免格式化目标分区时删除镜像）
        if (!options.DryRun && mediaResolved)
        {
            var imagePath = ApplyImageExecutor.CombineMedia(mediaRoot, 
                mediaFormat == ImageFileFormat.Esd ? MediaLocator.EsdRelativePath : MediaLocator.WimRelativePath);
            
            // 检查镜像是否位于将被格式化的目标 Windows 分区（windowsDrive）上
            var imageRoot = Path.GetPathRoot(imagePath);
            var onTargetPartition = !string.IsNullOrEmpty(imageRoot)
                && imageRoot.TrimEnd('\\').Equals(windowsDrive.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            if (onTargetPartition)
            {
                // 查找非目标分区（D:、E:、F: 等）用于临时存储镜像
                string? tempImageDir = null;
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (!drive.IsReady || drive.DriveType != DriveType.Fixed) continue;
                    var letter = drive.Name.TrimEnd('\\');
                    if (letter.Equals(windowsDrive.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue; // 跳过将被格式化的目标盘
                    
                    // 检查空间是否足够（镜像大小 + 1GB 余量）
                    var imageSize = new FileInfo(imagePath).Length;
                    if (drive.AvailableFreeSpace > imageSize + 1024L * 1024 * 1024)
                    {
                        tempImageDir = letter + @"\DesktopOps-Temp";
                        break;
                    }
                }
                
                if (tempImageDir is null)
                {
                    var noSpaceStep = new StageStepResult(
                        "D08a.copy-image", "复制镜像到非系统分区",
                        "（无可用分区）",
                        StageStepOutcome.Blocked, null,
                        "镜像位于 C 盘（将被格式化），但无足够空间的非系统分区用于临时存储。请提供 --media-root 指向非 C 盘镜像路径。");
                    Record(noSpaceStep, StageExitCodes.Environment);
                    return Finish();
                }
                
                var tempImagePath = Path.Combine(tempImageDir, 
                    (mediaFormat == ImageFileFormat.Esd ? MediaLocator.EsdRelativePath : MediaLocator.WimRelativePath));
                var copyStep = new StageStepResult(
                    "D08a.copy-image", "复制镜像到非系统分区（避免格式化删除）",
                    "xcopy " + mediaRoot + " → " + tempImageDir,
                    StageStepOutcome.Planned, null,
                    "镜像位于 C 盘（将被格式化），先递归复制到非系统分区：" + tempImageDir);
                
                try
                {
                    BeginStep("D08a.copy-image", "复制镜像到非系统分区（避免格式化删除）");
                    await CopyDirectoryWithProgressAsync(
                        mediaRoot,
                        tempImageDir,
                        percent => ReportDetail("D08a.copy-image", percent),
                        cancellationToken).ConfigureAwait(false);
                    copyStep = copyStep with { Outcome = StageStepOutcome.Executed, Message = "介质已递归复制到非系统分区：" + tempImagePath };
                    
                    // 更新介质路径为非系统分区中的路径
                    mediaRoot = tempImageDir;
                    mediaDisplay = mediaRoot;
                }
                catch (Exception ex)
                {
                    copyStep = copyStep with 
                    { 
                        Outcome = StageStepOutcome.Failed, 
                        Message = "复制镜像到非系统分区失败：" + ex.Message 
                    };
                }
                Record(copyStep, StageExitCodes.Failure);
                if (copyStep.IsBlocking)
                {
                    return Finish();
                }
            }
        }
        
        BeginStep("D08.format", formatTitle);
        var formatStep = await RunDiskpartScriptAsync(
            options, "D08.format", formatTitle, formatScript, cancellationToken)
            .ConfigureAwait(false);
        Record(formatStep, StageExitCodes.Failure);
        if (!options.DryRun && formatStep.IsBlocking)
        {
            return Finish();
        }

        // D09 Apply-Image
        if (!mediaResolved && !options.DryRun)
        {
            var mediaBlocked = new StageStepResult(
                ApplyImageExecutor.StepId, "定位安装介质", "（自动探测）",
                StageStepOutcome.Blocked, null, "无法定位安装介质：" + mediaNote);
            Record(mediaBlocked, StageExitCodes.Environment);
            return Finish();
        }

        BeginStep(ApplyImageExecutor.StepId, "应用 install 映像（DISM /Apply-Image）");
        var applyStep = await ApplyImageExecutor.RunAsync(
            _runner,
            new ApplyImageRequest(mediaDisplay, request.InstallIndex, applyDir, mediaFormat),
            options,
            cancellationToken).ConfigureAwait(false);
        if (!mediaResolved)
        {
            applyStep = applyStep with
            {
                Message = "dry-run 未解析介质（" + mediaNote + "）；真实执行必须提供或自动探测到 sources\\install.wim|esd。"
            };
        }

        Record(applyStep, StageExitCodes.Failure);
        if (!options.DryRun && applyStep.IsBlocking)
        {
            return Finish();
        }

        // D09b/D09c 离线驱动与补丁注入（教程做法：释放后、首次启动前注入 USB 3.0 / NVMe / AHCI；未提供时跳过，不阻断）
        var win7Detected = mediaResolved && IsWin7Media(mediaRoot, mediaFormat);
        var injectionRequest = new DriverInjectionRequest(
            applyDir,
            request.DriverDirs,
            request.DriverPackages,
            win7Detected);
        BeginStep(DriverInjectionExecutor.DriversStepId, "离线注入驱动（USB 3.0 / NVMe / AHCI）");
        var driversStep = await DriverInjectionExecutor
            .RunDriversAsync(_runner, injectionRequest, options, cancellationToken)
            .ConfigureAwait(false);
        Record(driversStep, StageExitCodes.Failure);
        if (!options.DryRun && driversStep.IsBlocking)
        {
            return Finish();
        }

        BeginStep(DriverInjectionExecutor.PackagesStepId, "离线安装补丁包（NVMe：KB2990941/KB3087873）");
        var packagesStep = await DriverInjectionExecutor
            .RunPackagesAsync(_runner, injectionRequest, options, cancellationToken)
            .ConfigureAwait(false);
        Record(packagesStep, StageExitCodes.Failure);
        if (!options.DryRun && packagesStep.IsBlocking)
        {
            return Finish();
        }

        // D09d 记录 BCD 授权一次性消费（必须早于 D09e 删除旧 BCD / D10 bcdboot 改写引导；写入失败 fail-closed）。
        var ledgerPath = ResolveConsumptionLedgerPath(request, legacy, windowsDrive, espDrive);
        StageStepResult consumeStep;
        if (options.DryRun)
        {
            consumeStep = new StageStepResult(
                "D09d.bcd-approval-consume", "记录 BCD 授权一次性消费",
                ledgerPath, StageStepOutcome.Planned, null,
                "真实执行在删除旧 ESP BCD / bcdboot 改写引导前写入一次性消费账本（同一作业重试幂等，跨作业重放拒绝）。", null);
        }
        else
        {
            BeginStep("D09d.bcd-approval-consume", "记录 BCD 授权一次性消费");
            var payload = bcdVerification.Payload;
            var consume = payload is null
                ? new BcdApprovalConsumeResult(
                    false, false, ledgerPath, "缺少已验证的 BCD 授权信封负载：拒绝在未验证授权的情况下修改引导。")
                : BcdApprovalConsumptionStore.Consume(
                    ledgerPath, payload.Nonce, payload.PlanSha256, payload.JobId, now);
            consumeStep = consume.Succeeded
                ? new StageStepResult(
                    "D09d.bcd-approval-consume", "记录 BCD 授权一次性消费",
                    ledgerPath, StageStepOutcome.Executed, 0,
                    consume.AlreadyConsumedBySameJob
                        ? "同一作业重试：沿用已消费的 BCD 授权记录（幂等）。"
                        : "已写入一次性消费账本（jobId=" + payload!.JobId + "）：跨作业重放将被拒绝。", null)
                : new StageStepResult(
                    "D09d.bcd-approval-consume", "记录 BCD 授权一次性消费",
                    ledgerPath, StageStepOutcome.Blocked, null,
                    consume.Error ?? "BCD 授权消费账本写入失败（fail-closed）。", null);
        }

        Record(consumeStep, StageExitCodes.Guard);
        if (!options.DryRun && consumeStep.IsBlocking)
        {
            return Finish();
        }

        // D09e 清除 ESP 旧 BCD（UEFI）：旧 default 指向已格式化的原系统会导致 0xc000000f；
        // 删除后由 D10 bcdboot 重建仅含新系统的干净 BCD。Legacy 模式 BCD 在活动分区，由 bcdboot 覆盖，不清除。
        if (!legacy)
        {
            StageStepResult clearBcdStep;
            if (options.DryRun)
            {
                clearBcdStep = new StageStepResult(
                    "D09e.clear-esp-bcd", "清除 ESP 旧 BCD（避免 default 指向已格式化原系统）",
                    "del " + espDrive + "\\EFI\\Microsoft\\Boot\\BCD", StageStepOutcome.Planned, null,
                    "真实执行将删除 ESP 旧 BCD 及日志，交由 bcdboot 重建。", null);
            }
            else
            {
                BeginStep("D09e.clear-esp-bcd", "清除 ESP 旧 BCD（避免 default 指向已格式化原系统）");
                var bcdFile = espDrive + "\\EFI\\Microsoft\\Boot\\BCD";
                try
                {
                    if (File.Exists(bcdFile))
                    {
                        File.Delete(bcdFile);
                    }

                    foreach (var logFile in new[] { bcdFile + ".LOG", bcdFile + ".LOG1", bcdFile + ".LOG2" })
                    {
                        if (File.Exists(logFile))
                        {
                            File.Delete(logFile);
                        }
                    }

                    clearBcdStep = new StageStepResult(
                        "D09e.clear-esp-bcd", "清除 ESP 旧 BCD（避免 default 指向已格式化原系统）",
                        "del " + bcdFile, StageStepOutcome.Executed, 0,
                        "ESP 旧 BCD 已删除，将由 bcdboot 重建仅含新系统的 BCD。", null);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    clearBcdStep = new StageStepResult(
                        "D09e.clear-esp-bcd", "清除 ESP 旧 BCD（避免 default 指向已格式化原系统）",
                        "del " + bcdFile, StageStepOutcome.Failed, null,
                        "删除 ESP 旧 BCD 失败：" + exception.Message, null);
                }
            }

            Record(clearBcdStep, StageExitCodes.Failure);
            if (!options.DryRun && clearBcdStep.IsBlocking)
            {
                return Finish();
            }
        }

        // D10 bcdboot（UEFI → /s ESP /f UEFI；Legacy → /s 活动分区 /f BIOS）
        BeginStep(BcdBootExecutor.StepId, legacy
            ? "写入 BIOS/MBR 引导（bcdboot，/s 指向活动分区）"
            : "写入 UEFI 引导（bcdboot，/s 指向 ESP）");
        var bcdStep = await BcdBootExecutor.RunAsync(
            _runner,
            new BcdBootRequest(windowsDrive, espDrive, bootMode),
            options,
            cancellationToken).ConfigureAwait(false);
        Record(bcdStep, StageExitCodes.Failure);
        if (!options.DryRun && bcdStep.IsBlocking)
        {
            return Finish();
        }

        // D11 feature（NetFx3；esd/缺源/26H1+ 跳过，不阻断）
        var sxsAvailable = mediaResolved
            && Directory.Exists(ApplyImageExecutor.CombineMedia(mediaRoot, "sources\\sxs"));
        var imageBuild = mediaResolved ? TryReadMediaOsInfo(mediaRoot, mediaFormat)?.Build : null;
        BeginStep(FeatureExecutor.StepId, "离线启用 NetFx3（/LimitAccess）");
        var featureStep = await FeatureExecutor.RunAsync(
            _runner,
            new FeatureRequest("NetFx3", mediaDisplay, applyDir, mediaFormat, mediaResolved ? sxsAvailable : true, imageBuild),
            options,
            cancellationToken).ConfigureAwait(false);
        if (!mediaResolved)
        {
            featureStep = featureStep with
            {
                Message = "dry-run 未解析介质：真实执行按 sources\\sxs 存在性与目标映像版本决定；esd 记跳过（不阻断）。"
            };
        }

        Record(featureStep, StageExitCodes.Failure);

        // D12 unattend（可选注入首登系统任务：证据标记 + 自清理；介质含 DesktopOps 载荷时复制到目标盘并注册首登一次性任务）
        var unattendPath = request.UnattendPathOverride
            ?? windowsDrive + "\\Windows\\Panther\\unattend.xml";
        // 测试/自定义 unattend 路径不在真实 W: 盘时，SetupComplete.cmd 随 override 的 Windows 根目录落盘。
        var setupCompleteScriptPath = windowsDrive + "\\Windows\\Setup\\Scripts\\SetupComplete.cmd";
        if (request.UnattendPathOverride is not null)
        {
            var overrideWindowsRoot = Path.GetDirectoryName(Path.GetDirectoryName(unattendPath)!);
            if (!string.IsNullOrEmpty(overrideWindowsRoot))
            {
                setupCompleteScriptPath = Path.Combine(overrideWindowsRoot, "Setup", "Scripts", "SetupComplete.cmd");
            }
        }

        var firstLogonScriptPath = windowsDrive + "\\Windows\\Temp\\" + FirstLogonScriptBuilder.ScriptFileName;
        string BuildUnattendCommandLine()
        {
            var line = request.UnattendContent is not null
                ? "写入 " + unattendPath + "（使用预读的 unattend 内容）"
                : request.UnattendSourcePath is null ? "写入 " + unattendPath : "复制 " + request.UnattendSourcePath + " → " + unattendPath;
            return line;
        }

        BeginStep(UnattendGenerator.StepId, "写入 unattend.xml");
        var postDeployInstall = PostDeployPayloadInstaller.TryInstall(
            mediaResolved ? mediaRoot : string.Empty,
            windowsDrive,
            options.DryRun);
        if (postDeployInstall.Enabled && !postDeployInstall.Succeeded)
        {
            var installFailedStep = new StageStepResult(
                UnattendGenerator.StepId,
                "写入 unattend.xml",
                BuildUnattendCommandLine() + "；复制部署后载荷到 Program Files\\DesktopOps 并注册首登交互任务",
                StageStepOutcome.Failed,
                null,
                postDeployInstall.Message);
            Record(installFailedStep, StageExitCodes.Failure);
            return Finish();
        }

        var unattendStep = await UnattendGenerator.RunAsync(
                new UnattendWriteRequest
                {
                    TargetPath = unattendPath,
                    SourcePath = request.UnattendSourcePath,
                    SourceContent = request.UnattendContent,
                    FirstLogonScripts = request.FirstLogonScripts,
                    ScriptsDirectory = windowsDrive + "\\Windows\\" + UnattendBuilder.ScriptDirectoryRelativeToWindows,
                    EmitFirstBootEvidence = request.EmitFirstBootEvidence,
                    EvidenceShareUnc = request.FirstBootEvidenceShareUnc,
                    Cleanup = request.FirstLogonCleanup,
                    FirstLogonDrivers = request.FirstLogonDrivers,
                    FirstLogonScriptPath = firstLogonScriptPath,
                    JobId = request.JobId,
                    SetupCompleteScriptPath = setupCompleteScriptPath,
                    PostDeployEnabled = postDeployInstall.Enabled,
                    PostDeployTaskXmlPath = postDeployInstall.Enabled
                        ? Path.Combine(
                            windowsDrive,
                            "Windows",
                            "Setup",
                            "Scripts",
                            "DesktopOps",
                            PostDeployConstants.LaunchTaskXmlFileName)
                        : null
                },
                options,
                cancellationToken)
            .ConfigureAwait(false);
        if (postDeployInstall.Enabled)
        {
            unattendStep = unattendStep with
            {
                Message = string.IsNullOrEmpty(unattendStep.Message)
                    ? postDeployInstall.Message
                    : unattendStep.Message + "；" + postDeployInstall.Message
            };
        }

        Record(unattendStep, StageExitCodes.Failure);

        // D13 部署缓存清理（仅整体成功且非 dry-run）：删除介质卷上的落位介质、计划容灾副本与临时镜像目录。
        // 仅删除本工具创建且路径精确匹配的目录；失败只记录，不阻断（此时部署已完成）。
        var cleanupStep = BuildMediaCacheCleanupStep(options, mediaResolved ? mediaRoot : string.Empty, cancellationToken);
        Record(cleanupStep, StageExitCodes.Failure);

        return Finish();
    }

    /// <summary>
    /// 构造部署缓存清理步骤：介质根（&lt;卷&gt;\DesktopOpsMedia）、同卷计划容灾副本（&lt;卷&gt;\DesktopOpsPE）
    /// 与格式化前的临时镜像目录（&lt;卷&gt;\DesktopOps-Temp）。
    /// </summary>
    private static StageStepResult BuildMediaCacheCleanupStep(
        StageExecutionOptions options,
        string mediaRoot,
        CancellationToken cancellationToken)
    {
        const string StepId = "D13.cache-cleanup";
        const string Title = "清理部署缓存目录";
        if (options.DryRun || string.IsNullOrWhiteSpace(mediaRoot))
        {
            return new StageStepResult(
                StepId, Title, "（dry-run 或未解析介质）",
                StageStepOutcome.Skipped, null,
                "dry-run 或介质未解析：不删除任何目录。", null);
        }

        var targets = new List<string>();
        var mediaDirectory = mediaRoot.TrimEnd('\\');
        var volumeRoot = Path.GetDirectoryName(mediaDirectory);
        if (!string.IsNullOrEmpty(volumeRoot)
            && string.Equals(Path.GetFileName(mediaDirectory), MediaLocator.MediaDirectoryName, StringComparison.OrdinalIgnoreCase))
        {
            targets.Add(mediaDirectory);
            targets.Add(Path.Combine(volumeRoot, "DesktopOpsPE"));
            targets.Add(Path.Combine(volumeRoot, "DesktopOps-Temp"));
        }

        if (targets.Count == 0)
        {
            return new StageStepResult(
                StepId, Title, "（介质根不是 DesktopOpsMedia 布局）",
                StageStepOutcome.Skipped, null,
                "介质根不是本工具创建的 DesktopOpsMedia 目录：不删除任何目录。", null);
        }

        var removed = new List<string>();
        var failed = new List<string>();
        foreach (var target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (Directory.Exists(target))
                {
                    Directory.Delete(target, recursive: true);
                    removed.Add(Path.GetFileName(target));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failed.Add(Path.GetFileName(target) + "（" + exception.Message + "）");
            }
        }

        var message = removed.Count > 0
            ? "已清理：" + string.Join("、", removed) + (failed.Count > 0 ? "；未能清理：" + string.Join("、", failed) : "。")
            : failed.Count > 0
                ? "未能清理：" + string.Join("、", failed) + "（不影响已完成的部署，可稍后手动删除）。"
                : "无本工具创建的缓存目录需要清理。";
        return new StageStepResult(
            StepId, Title, "删除 " + string.Join("、", targets),
            StageStepOutcome.Executed, null, message, null);
    }

    private static bool IsWin7Media(string mediaRoot, ImageFileFormat format)
        => TryReadMediaOsInfo(mediaRoot, format) is { IsWin7: true };

    private static ImageOsInfo? TryReadMediaOsInfo(string mediaRoot, ImageFileFormat format)
    {
        var relative = format == ImageFileFormat.Esd
            ? MediaLocator.EsdRelativePath
            : MediaLocator.WimRelativePath;
        return WimOsVersionReader.TryRead(ApplyImageExecutor.CombineMedia(mediaRoot, relative));
    }

    private static async Task CopyDirectoryWithProgressAsync(
        string source,
        string destination,
        Action<double>? reportPercent,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .Select(path => (Path: path, Size: new FileInfo(path).Length))
            .ToList();
        var totalBytes = files.Sum(item => item.Size);
        long copiedBytes = 0;
        var lastPercent = -1;

        foreach (var (path, _) in files)
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, path));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            await using var output = new FileStream(
                target, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            var buffer = new byte[81920];
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                copiedBytes += read;
                var percent = totalBytes <= 0 ? 100 : copiedBytes * 100.0 / totalBytes;
                if (reportPercent is not null && (percent >= lastPercent + 1 || copiedBytes == totalBytes))
                {
                    lastPercent = (int)percent;
                    reportPercent(Math.Min(100, percent));
                }
            }
        }

        if (totalBytes == 0)
        {
            reportPercent?.Invoke(100);
        }
    }

    /// <summary>解析引导固件模式：显式指定优先，否则探测 PEFirmwareType（未知固件真实执行 fail-closed）。</summary>
    private async Task<(StageStepResult Step, DeployBootMode Mode)> ResolveFirmwareAsync(
        DeployStageRequest request,
        StageExecutionOptions options,
        CancellationToken cancellationToken)
    {
        const string StepId = "D00.firmware";
        const string Title = "引导固件探测（PEFirmwareType）";
        const string CommandLine = @"reg query HKLM\SYSTEM\CurrentControlSet\Control /v PEFirmwareType";

        DeployBootMode mode;
        StageStepResult step;
        if (request.BootMode != DeployBootMode.Auto)
        {
            mode = request.BootMode;
            step = new StageStepResult(
                StepId, Title, CommandLine,
                options.DryRun ? StageStepOutcome.Planned : StageStepOutcome.Executed,
                options.DryRun ? null : 0,
                "显式指定引导模式：" + DescribeBootMode(mode) + "（不做固件探测）。");
        }
        else
        {
            var detected = await _probe.GetFirmwareBootModeAsync(cancellationToken).ConfigureAwait(false);
            if (detected is null)
            {
                // 预览按 UEFI 渲染；真实执行禁止在未知固件上做分区/格式化（fail-closed）。
                mode = DeployBootMode.Uefi;
                step = options.DryRun
                    ? new StageStepResult(
                        StepId, Title, CommandLine, StageStepOutcome.Planned, null,
                        "未能探测引导固件类型（PEFirmwareType、SecureBoot 状态键与 bcdedit 均无法判定）：预览按 UEFI 渲染；真实执行必须显式 --boot-mode uefi|legacy。")
                    : new StageStepResult(
                        StepId, Title, CommandLine, StageStepOutcome.Blocked, null,
                        "无法探测引导固件类型（PEFirmwareType、SecureBoot 状态键与 bcdedit 均无法判定）：禁止在未知固件上执行分区/格式化；请显式 --boot-mode uefi|legacy 后重试。");
            }
            else
            {
                mode = detected.Value;
                step = new StageStepResult(
                    StepId, Title, CommandLine,
                    options.DryRun ? StageStepOutcome.Planned : StageStepOutcome.Executed,
                    options.DryRun ? null : 0,
                    "探测到引导模式：" + DescribeBootMode(mode) + "。");
            }
        }

        if (mode == DeployBootMode.Uefi && request.EspPartitionNumber < 1)
        {
            step = step with
            {
                Outcome = StageStepOutcome.Blocked,
                Message = (step.Message ?? string.Empty)
                    + " UEFI 引导需要 ESP 分区：请提供 --esp-partition（磁盘:分区）。"
            };
        }

        return (step, mode);
    }

    private static string DescribeBootMode(DeployBootMode mode)
        => mode == DeployBootMode.Legacy
            ? "Legacy BIOS（MBR + 活动分区，bcdboot /f BIOS）"
            : "UEFI（GPT + ESP，bcdboot /f UEFI）";

    private static void ValidateRequest(DeployStageRequest request)
    {
        if (request.DiskNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "磁盘序号不能为负数。");
        }

        if (request.WindowsPartitionNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Windows 分区号必须大于等于 1。");
        }

        if (request.EspPartitionNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "ESP 分区号不能为负数。");
        }

        if (request.WindowsCapacityGb < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "目标分区容量不得小于 1 GB。");
        }

        if (request.InstallIndex < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "install 索引必须大于等于 1。");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.TemplatesRoot);
    }

    private static (string AssignLetters, string VerifyLayout, string Format) LoadTemplates(
        string templatesRoot,
        bool legacy,
        CancellationToken cancellationToken)
    {
        var assignFile = legacy
            ? P4CDeployPolicy.LegacyAssignLettersDiskpartTemplate
            : P4CDeployPolicy.AssignLettersDiskpartTemplate;
        var verifyFile = legacy
            ? P4CDeployPolicy.LegacyVerifyLayoutDiskpartTemplate
            : P4CDeployPolicy.VerifyLayoutDiskpartTemplate;
        var formatFile = legacy
            ? P4CDeployPolicy.LegacyDiskpartTemplate
            : P4CDeployPolicy.PlanRDiskpartTemplate;
        var assign = File.ReadAllText(Path.Combine(templatesRoot, assignFile));
        var verify = File.ReadAllText(Path.Combine(templatesRoot, verifyFile));
        var format = File.ReadAllText(Path.Combine(templatesRoot, formatFile));
        cancellationToken.ThrowIfCancellationRequested();
        return (assign, verify, format);
    }

    private static string RenderAssignLetters(string template, DeployStageRequest request, bool legacy)
    {
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DISK_NUMBER"] = request.DiskNumber.ToString(CultureInfo.InvariantCulture),
            ["WINDOWS_PARTITION_INDEX"] = request.WindowsPartitionNumber.ToString(CultureInfo.InvariantCulture),
            ["WINDOWS_LETTER"] = request.WindowsLetter.TrimEnd(':', '\\')
        };
        if (!legacy)
        {
            tokens["ESP_PARTITION_INDEX"] = request.EspPartitionNumber.ToString(CultureInfo.InvariantCulture);
            tokens["ESP_LETTER"] = request.EspLetter.TrimEnd(':', '\\');
        }

        return DiskpartTemplateRenderer.Render(template, tokens);
    }

    private static string RenderVerifyLayout(string template, DeployStageRequest request, bool legacy)
    {
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DISK_NUMBER"] = request.DiskNumber.ToString(CultureInfo.InvariantCulture),
            ["WINDOWS_PARTITION_INDEX"] = request.WindowsPartitionNumber.ToString(CultureInfo.InvariantCulture)
        };
        if (!legacy)
        {
            tokens["ESP_PARTITION_INDEX"] = request.EspPartitionNumber.ToString(CultureInfo.InvariantCulture);
        }

        return DiskpartTemplateRenderer.Render(template, tokens);
    }

    private static string RenderFormat(string template, DeployStageRequest request)
        => DiskpartTemplateRenderer.Render(template, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DISK_NUMBER"] = request.DiskNumber.ToString(CultureInfo.InvariantCulture),
            ["WINDOWS_PARTITION_INDEX"] = request.WindowsPartitionNumber.ToString(CultureInfo.InvariantCulture),
            ["WINDOWS_LABEL"] = request.WindowsLabel,
            ["WINDOWS_LETTER"] = request.WindowsLetter.TrimEnd(':', '\\')
        });

    private static string DiskpartCommandLine(string stepId)
        => StageRunner.CommandLine("diskpart.exe", ["/s", TempScriptPath(stepId)]);

    private static string TempScriptPath(string stepId)
        => Path.Combine(Path.GetTempPath(), "desktopops-" + stepId.Replace('.', '-') + ".txt");

    private static string WriteTempScript(string stepId, string script)
    {
        var path = TempScriptPath(stepId);
        File.WriteAllText(path, script, new UTF8Encoding(false));
        return path;
    }

    // 以 D08 实测日志为准：-2147212269 = 0x80042413（VDS_E_DEVICE_IN_USE，设备正在使用中）。
    private const int VdsDeviceInUseExitCode = unchecked((int)0x80042413);

    private async Task<StageStepResult> RunDiskpartScriptAsync(
        StageExecutionOptions options,
        string stepId,
        string title,
        string script,
        CancellationToken cancellationToken)
    {
        var commandLine = DiskpartCommandLine(stepId);
        if (options.DryRun)
        {
            return new StageStepResult(stepId, title, commandLine, StageStepOutcome.Planned, null, null, script);
        }

        var scriptPath = WriteTempScript(stepId, script);
        Task<ProcessResult> RunOnceAsync()
            => _runner.RunAsync(new ProcessRequest
            {
                FileName = "diskpart.exe",
                Arguments = ["/s", scriptPath],
                Timeout = TimeSpan.FromMinutes(30)
            }, cancellationToken);

        var result = await RunOnceAsync().ConfigureAwait(false);
        string? message = null;
        if (!result.Succeeded && result.ExitCode == VdsDeviceInUseExitCode)
        {
            // 卷刚就绪时的瞬时占用：等待 3 秒重试一次（其余错误码不重试）。
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
            result = await RunOnceAsync().ConfigureAwait(false);
            message = result.Succeeded
                ? "首次执行遇 VDS_E_DEVICE_IN_USE（0x80042413，设备占用），重试一次成功。"
                : "首次执行遇 VDS_E_DEVICE_IN_USE（0x80042413，设备占用），重试一次仍失败。" + StageRunner.FailureMessage(result);
        }
        else if (!result.Succeeded)
        {
            message = StageRunner.FailureMessage(result);
        }

        return new StageStepResult(
            stepId,
            title,
            commandLine,
            result.Succeeded ? StageStepOutcome.Executed : StageStepOutcome.Failed,
            result.ExitCode,
            message,
            script);
    }

    private static StageStepResult BuildPeStep(
        string stepId,
        string prefix,
        bool isPe,
        string? cachedFrom = null)
        => new(
            stepId,
            "环境校验（MiniNT 注册表）",
            "reg query HKLM\\SYSTEM\\CurrentControlSet\\Control\\MiniNT",
            isPe ? StageStepOutcome.Executed : StageStepOutcome.Blocked,
            isPe ? 0 : null,
            cachedFrom is not null
                ? prefix + "预检 " + cachedFrom + " 已确认 WinPE/WinRE 环境（MiniNT 存在）。"
                : isPe
                    ? prefix + "已确认为 WinPE/WinRE（MiniNT 存在）。"
                    : prefix + "非 PE 环境：拒绝执行部署（退出码 3）。");

    private static StageStepResult BuildElevationStep(
        string stepId,
        string prefix,
        bool elevated,
        string? cachedFrom = null)
        => new(
            stepId,
            "提权校验（高完整性令牌）",
            "whoami /groups（缺失时回退 fltmc）",
            elevated ? StageStepOutcome.Executed : StageStepOutcome.Blocked,
            elevated ? 0 : null,
            cachedFrom is not null
                ? prefix + "预检 " + cachedFrom + " 已确认提权（高完整性令牌）。"
                : elevated
                    ? prefix + "已确认提权（高完整性令牌）。"
                    : prefix + "非提权：硬阻断（退出码 2）；禁止 XML 回退冒充 DISM 主路径。");

    private static BcdApprovalVerification EvaluateBcdApproval(DeployStageRequest request, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(request.BcdToken))
        {
            return new BcdApprovalVerification(
                false, null, ["缺少 BCD 覆盖签名授权信封（BCDSIG-v1，需绑定计划哈希与目标）。"]);
        }

        if (request.BcdApprovalContext is null)
        {
            return new BcdApprovalVerification(
                false, null, ["缺少 BCD 授权绑定上下文（planSha256/jobId/目标），无法校验签名信封。"]);
        }

        if (string.IsNullOrWhiteSpace(request.BcdTrustPublicKeyPath))
        {
            return new BcdApprovalVerification(
                false, null, ["缺少 BCD 授权信任公钥路径（暂存 security\\bcd-trust-v1.pub），无法校验签名信封。"]);
        }

        var anchor = BcdTrustAnchorStore.Load(request.BcdTrustPublicKeyPath, out var trustError);
        return anchor is null
            ? new BcdApprovalVerification(false, null, [trustError ?? "BCDSIG-v1 信任公钥无效。"])
            : anchor.Verify(request.BcdToken, request.BcdApprovalContext, nowUtc);
    }

    private static string ResolveConsumptionLedgerPath(
        DeployStageRequest request,
        bool legacy,
        string windowsDrive,
        string espDrive)
    {
        if (!string.IsNullOrWhiteSpace(request.BcdConsumptionLedgerPathOverride))
        {
            return Path.GetFullPath(request.BcdConsumptionLedgerPathOverride);
        }

        return legacy
            ? windowsDrive + "\\DesktopOps\\bcd-approval-consumed.json"
            : espDrive + "\\EFI\\DesktopOps\\bcd-approval-consumed.json";
    }

    private static StageStepResult BuildTokenStep(
        string stepId,
        string prefix,
        string expectedToken,
        DeployStageRequest request,
        bool tokensOk,
        bool tokenMatches,
        bool bcdMatches,
        string? bcdError,
        BcdApprovalVerification bcdVerification,
        bool dryRun,
        string? cachedFrom = null)
    {
        const string Title = "确认串校验（四要素 + BCD 签名授权）";
        const string CommandLine = "四要素主确认串 + BCDSIG-v1 签名授权信封";
        var bcdFailure = string.IsNullOrWhiteSpace(bcdError) ? "BCD 签名授权信封缺失或无效" : bcdError;
        if (!dryRun)
        {
            string successMessage = prefix + (cachedFrom is not null ? "预检 " + cachedFrom + "：" : string.Empty)
                + "主确认串与 BCD 签名授权信封均校验通过。";
            if (bcdVerification.Payload is { } payload)
            {
                successMessage = prefix + (cachedFrom is not null ? "预检 " + cachedFrom + "：" : string.Empty)
                    + "主确认串与 BCD 签名授权信封均校验通过（keyId=" + payload.KeyId
                    + "，有效期至 " + payload.ExpiresAtUtc.ToString("o", CultureInfo.InvariantCulture) + "）。";
            }

            return new StageStepResult(
                stepId,
                Title,
                CommandLine,
                tokensOk ? StageStepOutcome.Executed : StageStepOutcome.Blocked,
                tokensOk ? 0 : null,
                tokensOk
                    ? successMessage
                    : prefix + "确认串校验失败："
                        + (tokenMatches ? string.Empty : "四要素主确认串缺失或不匹配（期望 " + expectedToken + "）；")
                        + (bcdMatches ? string.Empty : bcdFailure + "；")
                        + "不执行任何变更。");
        }

        if (request.ConfirmToken is null && request.BcdToken is null)
        {
            return new StageStepResult(
                stepId, Title, CommandLine, StageStepOutcome.NotEvaluated, null,
                "执行前必须以 " + expectedToken + " 与 BCDSIG-v1 签名授权信封（绑定计划哈希）双要素启动；dry-run 不提前承诺。");
        }

        return new StageStepResult(
            stepId,
            Title,
            CommandLine,
            tokensOk ? StageStepOutcome.Planned : StageStepOutcome.Blocked,
            tokensOk ? null : 0,
            tokensOk
                ? "dry-run 校验通过（执行时须再次提供）。"
                : "确认串/授权信封不匹配："
                    + (tokenMatches ? string.Empty : "主确认串期望 " + expectedToken + "；")
                    + (bcdMatches ? string.Empty : bcdFailure + "；"));
    }

    private static bool ResolveMedia(
        DeployStageRequest request,
        out string mediaRoot,
        out ImageFileFormat format,
        out string note)
    {
        if (!string.IsNullOrWhiteSpace(request.MediaRoot))
        {
            var root = request.MediaRoot.TrimEnd('\\');
            if (File.Exists(ApplyImageExecutor.CombineMedia(root, MediaLocator.WimRelativePath)))
            {
                mediaRoot = root;
                format = ImageFileFormat.Wim;
                note = "使用指定介质：" + root + "（wim）";
                return true;
            }

            if (File.Exists(ApplyImageExecutor.CombineMedia(root, MediaLocator.EsdRelativePath)))
            {
                mediaRoot = root;
                format = ImageFileFormat.Esd;
                note = "使用指定介质：" + root + "（esd）";
                return true;
            }

            mediaRoot = root;
            format = ImageFileFormat.Wim;
            note = "指定 --media-root 下未找到 sources\\install.wim|esd。";
            return false;
        }

        if (MediaLocator.TryLocate(out mediaRoot, out format))
        {
            note = "自动探测到介质：" + mediaRoot;
            return true;
        }

        mediaRoot = string.Empty;
        format = ImageFileFormat.Wim;
        note = "未探测到安装介质，WinRE 中由光驱盘符提供";
        return false;
    }
}
