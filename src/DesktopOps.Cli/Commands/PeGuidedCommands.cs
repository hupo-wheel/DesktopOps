using System.Globalization;
using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Pe.Guided;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Cli.Commands;

/// <summary>pe-guided 命令：PE 内向导（钩子入口）+ 主机端 prepare（写入计划与模板到暂存目录）。</summary>
internal static class PeGuidedCommands
{
    /// <summary>执行 pe-guided。</summary>
    /// <param name="args">参数。</param>
    /// <returns>退出码：0 成功；1 执行失败；2 校验/守门阻断；3 非 PE；4 环境错误。</returns>
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length > 0 && IsHelp(args[0]))
        {
            PrintUsage();
            return 0;
        }

        if (args.Length > 0 && string.Equals(args[0], "prepare", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length > 1 && IsHelp(args[1]))
            {
                PrintPrepareUsage();
                return 0;
            }

            return await RunPrepareAsync(CommandOptions.Parse(args[1..])).ConfigureAwait(false);
        }

        return await RunGuidedAsync(CommandOptions.Parse(args)).ConfigureAwait(false);
    }

    private static async Task<int> RunGuidedAsync(CommandOptions options)
    {
        using var sink = CliRuntime.CreateLogger(out var logger);
        var runner = new ProcessRunner(logger);
        var interactive = !Console.IsOutputRedirected;
        var vtEnabled = interactive && TerminalCapabilities.TryEnableVirtualTerminal();
        var colorSupport = TerminalCapabilities.DetectColorSupport(interactive, vtEnabled);
        IPeGuidedProgress? progress = interactive
            ? new PeGuidedProgressPresenter(
                Console.Out.Write,
                () => Console.WindowWidth,
                interactive: true,
                colorSupport: colorSupport)
            : null;
        var orchestrator = new PeGuidedOrchestrator(runner, new ProcessEnvironmentProbe(runner), null, logger, progress);
        var styler = new TerminalStyler(colorSupport);
        var interaction = new PeGuidedInteraction(
            Console.ReadLine,
            line => Console.Out.WriteLine(styler.Highlight(line)));

        var request = new PeGuidedRunRequest
        {
            PlanPath = options.Get("plan"),
            StagingDirectory = options.Get("staging"),
            TemplatesRoot = options.Get("templates-root"),
            MediaRootOverride = options.Get("media-root"),
            AutoFlag = options.Has("auto"),
            Force = options.Has("force"),
            EmitFirstBootEvidence = options.Has("first-boot-evidence"),
            FirstBootEvidenceShareUnc = options.Get("first-boot-evidence-share")
        };

        var outcome = await orchestrator.RunAsync(request, interaction)
            .ConfigureAwait(false);
        PrintOutcome(outcome);
        return outcome.ExitCode;
    }

    private static async Task<int> RunPrepareAsync(CommandOptions options)
    {
        var staging = options.Require("staging");
        var templatesRoot = options.Get("templates-root")
            ?? CliRuntime.TryFindRepositoryDirectory(Path.Combine("templates", "diskpart"));
        if (templatesRoot is null)
        {
            Console.Error.WriteLine("缺少参数 --templates-root，且当前目录树中未找到 templates/diskpart。");
            return 2;
        }

        var mode = ParseMode(options.Get("mode"));
        var input = new PeGuidedPlanInput
        {
            Mode = mode,
            Description = options.Get("description"),
            DiskNumber = options.GetInt("disk", -1),
            WindowsPartitionNumber = options.GetInt("windows-partition", 0),
            EspPartitionNumber = options.Has("esp-partition") ? options.GetInt("esp-partition", 0) : null,
            WindowsPartitionSizeBytes = (long)options.GetInt("capacity-gb", 0) * PeGuidedPlanFactory.BytesPerGb,
            WindowsVolumeLabel = options.Get("discriminator"),
            InstallIndex = options.GetInt("index", 0),
            BootMode = ParseBootMode(options.Get("boot-mode")),
            MediaRoot = options.Get("media-root") ?? string.Empty,
            ShareUnc = options.Get("share-unc") ?? string.Empty,
            ShareLetter = options.Get("share-letter") ?? string.Empty,
            WindowsLetter = options.Get("windows-letter") ?? "W:",
            EspLetter = options.Get("esp-letter") ?? "S:",
            WindowsLabel = options.Get("windows-label") ?? "WINDOWS",
            DriverDirs = SplitList(options.Get("driver-dirs")),
            DriverPackages = SplitList(options.Get("driver-packages")),
            ConfirmToken = mode == PeGuidedMode.Auto ? options.Get("confirm-token") : null,
            BcdToken = mode == PeGuidedMode.Auto ? options.Get("bcd-token") : null,
            RebootOnSuccess = mode == PeGuidedMode.Auto && options.Has("reboot-on-success")
        };

        if (mode != PeGuidedMode.Auto && (options.Has("confirm-token") || options.Has("bcd-token") || options.Has("reboot-on-success")))
        {
            Console.Error.WriteLine("参数错误：--confirm-token/--bcd-token/--reboot-on-success 仅允许与 --mode auto 一起使用。");
            return 2;
        }

        using var sink = CliRuntime.CreateLogger(out var logger);
        var runner = new ProcessRunner(logger);
        var orchestrator = new PeGuidedOrchestrator(runner, new ProcessEnvironmentProbe(runner), null, logger);
        var templatesFull = Path.GetFullPath(templatesRoot);

        if (options.Has("v2"))
        {
            return await RunPrepareV2Async(
                orchestrator,
                staging,
                templatesFull,
                input,
                mode,
                cleanupFailDrill: options.Has("cleanup-fail-drill")).ConfigureAwait(false);
        }

        var plan = PeGuidedPlanFactory.Build(input);
        var outcome = await orchestrator.PrepareAsync(new PeGuidedPrepareRequest
        {
            StagingDirectory = staging,
            TemplatesRoot = templatesFull,
            Plan = plan
        }).ConfigureAwait(false);

        if (!outcome.Succeeded)
        {
            Console.Error.WriteLine("prepare 未完成：");
            foreach (var error in outcome.Errors)
            {
                Console.Error.WriteLine("  - " + error);
            }

            return 2;
        }

        Console.WriteLine("pe-guided prepare 完成：");
        Console.WriteLine("  模式：" + mode);
        Console.WriteLine("  计划文件：" + outcome.PlanFile);
        Console.WriteLine("  模板目录：" + outcome.TemplatesDirectory + "（" + outcome.CopiedTemplates.ToString(CultureInfo.InvariantCulture) + " 个模板）");
        Console.WriteLine(mode == PeGuidedMode.Auto
            ? "注意：auto 模式已在计划中固化确认串，PE 侧仍需钩子传参 --auto 才会执行。"
            : "PE 内启动 pe-guided 后将展示计划并等待手动键入确认串。");
        return 0;
    }

    private static async Task<int> RunPrepareV2Async(
        PeGuidedOrchestrator orchestrator,
        string staging,
        string templatesRoot,
        PeGuidedPlanInput input,
        PeGuidedMode mode,
        bool cleanupFailDrill = false)
    {
        var jobId = "deploy-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var stagingFull = Path.GetFullPath(staging);
        var expectedFiles = new List<DeploymentExpectedFile>
        {
            new(DeploymentPlanStore.PlanFileName, null, 0)
        };
        foreach (var file in Directory.EnumerateFiles(templatesRoot, "*.tpl")
                     .OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
        {
            expectedFiles.Add(new DeploymentExpectedFile(
                "templates\\diskpart\\" + Path.GetFileName(file),
                null,
                new FileInfo(file).Length));
        }

        var cleanup = DeploymentCleanupDefaults.CreateDefault();
        if (cleanupFailDrill)
        {
            // 测试钩子：注入一个必然失败的清理动作（SYSTEM 活动注册表 hive，删除必被拒绝），
            // 用于演练“清理失败不阻断主流程、报告如实记录 failed”。
            var actions = cleanup.FirstLogon.ToList();
            actions.Add(new DeploymentCleanupAction(
                "drill-fail",
                DeploymentCleanupActionKind.DeleteDir,
                @"C:\Windows\System32\config",
                IgnoreErrors: true));
            cleanup = new DeploymentCleanup(actions, cleanup.ReportRelativePath);
        }

        var v2Plan = DeploymentPlanFactory.Build(new DeploymentPlanInput
        {
            Base = input,
            JobId = jobId,
            Staging = new DeploymentStaging(stagingFull, expectedFiles),
            Boot = new DeploymentBoot(
                string.IsNullOrWhiteSpace(input.Description) ? "DesktopOps PE 部署" : input.Description!.Trim(),
                OneShot: true,
                ClearEspBootSequenceOnSuccess: true),
            Cleanup = cleanup
        });
        if (mode == PeGuidedMode.Auto)
        {
            // 命令行显式给出 auto 确认串 = 准备端人工审批：写入一次性授权并绑定计划内容哈希。
            v2Plan = DeploymentPlanHasher.Authorize(v2Plan, AuthorizationSource.ExpertFinal, DateTimeOffset.UtcNow);
        }

        var outcome = await orchestrator.PrepareDeploymentPlanAsync(new DeploymentPlanPrepareRequest
        {
            StagingDirectory = staging,
            TemplatesRoot = templatesRoot,
            Plan = v2Plan
        }).ConfigureAwait(false);

        if (!outcome.Succeeded)
        {
            Console.Error.WriteLine("prepare-v2 未完成：");
            foreach (var error in outcome.Errors)
            {
                Console.Error.WriteLine("  - " + error);
            }

            return 2;
        }

        Console.WriteLine("pe-guided prepare-v2 完成：");
        Console.WriteLine("  作业：" + jobId);
        Console.WriteLine("  模式：" + mode);
        Console.WriteLine("  计划哈希：" + (v2Plan.PlanSha256 ?? "（无）"));
        Console.WriteLine("  授权：" + (v2Plan.Authorization is null
            ? "未写入（仅 auto 模式需要）"
            : v2Plan.Authorization.Source + " @ " + v2Plan.Authorization.ConfirmedAtUtc.ToString("o", CultureInfo.InvariantCulture)));
        Console.WriteLine("  计划文件：" + outcome.PlanFile);
        Console.WriteLine("  模板目录：" + outcome.TemplatesDirectory + "（" + outcome.CopiedTemplates.ToString(CultureInfo.InvariantCulture) + " 个模板）");
        Console.WriteLine(mode == PeGuidedMode.Auto
            ? "注意：auto 模式已在计划中固化确认串，PE 侧仍需钩子传参 --auto 才会执行。"
            : "PE 内启动 pe-guided 后将展示计划并等待手动键入确认串。");
        return 0;
    }

    private static void PrintOutcome(PeGuidedOutcome outcome)
    {
        Console.WriteLine();
        if (outcome.Report is { } report)
        {
            Console.WriteLine("阶段：" + report.Stage + "｜" + (report.DryRun ? "dry-run（零变更）" : "真实执行"));
            Console.WriteLine("报告：" + report.PlanId);
            foreach (var step in report.Steps)
            {
                Console.WriteLine("[" + step.Outcome + "] " + step.StepId + " " + step.Title);
                if (!string.IsNullOrWhiteSpace(step.Message))
                {
                    Console.WriteLine("    说明：" + step.Message);
                }
            }

            Console.WriteLine();
        }

        Console.WriteLine("结论：" + outcome.Summary);
        if (outcome.ResultFiles.Count > 0)
        {
            Console.WriteLine("结果工件：");
            foreach (var file in outcome.ResultFiles)
            {
                Console.WriteLine("  - " + file);
            }
        }

        if (outcome.RebootIssued)
        {
            Console.WriteLine("已发起重启（10 秒）。");
        }
    }

    private static PeGuidedMode ParseMode(string? text)
        => text?.ToLowerInvariant() switch
        {
            null or "manual" => PeGuidedMode.Manual,
            "auto" => PeGuidedMode.Auto,
            "probe" => PeGuidedMode.Probe,
            _ => throw new UsageException("--mode 必须为 manual、auto 或 probe。")
        };

    private static DeployBootMode ParseBootMode(string? text)
        => text?.ToLowerInvariant() switch
        {
            null or "auto" => DeployBootMode.Auto,
            "uefi" => DeployBootMode.Uefi,
            "legacy" or "bios" or "mbr" => DeployBootMode.Legacy,
            _ => throw new UsageException("--boot-mode 必须为 auto、uefi 或 legacy（别名 bios/mbr）。")
        };

    private static string[] SplitList(string? text)
        => string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool IsHelp(string argument)
        => string.Equals(argument, "help", StringComparison.OrdinalIgnoreCase)
            || string.Equals(argument, "--help", StringComparison.OrdinalIgnoreCase)
            || string.Equals(argument, "-h", StringComparison.OrdinalIgnoreCase);

    private static void PrintUsage()
    {
        Console.WriteLine("用法：");
        Console.WriteLine("  desktopops pe-guided [--plan <file>] [--staging <dir>] [--templates-root <dir>] [--media-root <dir>] [--auto] [--force] [--first-boot-evidence] [--first-boot-evidence-share <unc>]");
        Console.WriteLine("  desktopops pe-guided prepare --staging <dir> --disk <n> --windows-partition <n> [--esp-partition <n>]");
        Console.WriteLine("            --capacity-gb <n> --index <n> [--discriminator <text>] [--mode manual|auto|probe]");
        Console.WriteLine("            [--media-root <dir>] [--share-unc <unc>] [--share-letter <x:>] [--templates-root <dir>]");
        Console.WriteLine("            [--confirm-token <DEPLOY-R-...>] [--bcd-token <BCD-OVERWRITE-OK>] [--reboot-on-success]");
        Console.WriteLine();
        Console.WriteLine("pe-guided（无子命令）：PE 内运行。定位 deploy-plan.json → 环境/提权守门 → 手动键确认串");
        Console.WriteLine("（auto 计划需命令行 --auto）→ 复用 deploy 执行链 → 结果回写 RAM 卷/暂存/目标盘/ESP → 重启询问。");
        Console.WriteLine("--first-boot-evidence：在 unattend 中注册 SYSTEM onlogon 首登任务（证据标记 + 清理报告，执行后自删）；");
        Console.WriteLine("  --first-boot-evidence-share <unc>：把证据与清理报告额外复制到共享（仅 SYSTEM 匿名可达时有效；缺省只写新系统本地）。");
        Console.WriteLine("probe 模式仅渲染 dry-run 计划，零变更、不重启。");
        Console.WriteLine("prepare（主机端）：校验计划、复制 diskpart 模板、写入暂存目录 deploy-plan.json。");
    }

    private static void PrintPrepareUsage()
    {
        Console.WriteLine("用法：desktopops pe-guided prepare --staging <dir> --disk <n> --windows-partition <n> [--esp-partition <n>] --capacity-gb <n> --index <n>");
        Console.WriteLine("            [--discriminator <text>] [--mode manual|auto|probe] [--media-root <dir>]");
        Console.WriteLine("            [--share-unc <unc> --share-letter <x:>] [--windows-letter W:] [--esp-letter S:] [--windows-label WINDOWS]");
        Console.WriteLine("            [--driver-dirs a;b] [--driver-packages a;b] [--description <text>] [--templates-root <dir>]");
        Console.WriteLine("            [--confirm-token <DEPLOY-R-...> --bcd-token BCD-OVERWRITE-OK --reboot-on-success]（仅 --mode auto）");
        Console.WriteLine("            [--v2]（生成 v2 闭环计划 desktopops.deployment-plan：自动计算 planSha256、写入 Staging 期望文件清单；");
        Console.WriteLine("                     --mode auto 时额外写入一次性授权 Authorization(ExpertFinal) 并绑定计划哈希，PE 侧缺授权即拒绝）");
    }
}
