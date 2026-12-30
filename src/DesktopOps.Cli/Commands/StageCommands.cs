using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Manifests.P4C;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Cli.Commands;

/// <summary>闸门 3 两段式执行链：--stage host|deploy；默认 dry-run，真实执行必须 --allow-mutations。</summary>
internal static class StageCommands
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>执行指定阶段。</summary>
    /// <param name="stage">host 或 deploy。</param>
    /// <param name="options">已解析选项。</param>
    /// <returns>退出码：0 通过；1 执行失败；2 守门阻断；3 非 PE；4 环境错误。</returns>
    public static async Task<int> RunAsync(string stage, CommandOptions options)
    {
        if (options.Has("dry-run") && options.Has("allow-mutations"))
        {
            throw new UsageException("--dry-run 与 --allow-mutations 互斥，只能二选一。");
        }

        var execution = new StageExecutionOptions
        {
            DryRun = !options.Has("allow-mutations"),
            AllowMutatingOperations = options.Has("allow-mutations")
        };

        using var sink = CliRuntime.CreateLogger(out var logger);
        var runner = new ProcessRunner(logger);
        var paths = DesktopOpsPaths.CreateDefault();

        StageReport report;
        try
        {
            if (stage == "host")
            {
                var executor = new HostStageExecutor(runner);
                report = await executor.RunAsync(
                    new HostStageRequest(
                        options.Require("vmx"),
                        options.Require("iso"),
                        Optional(options, "snapshot-name"))
                    {
                        VmrunPath = Optional(options, "vmrun") ?? HostStageRequest.DefaultVmrunPath
                    },
                    execution).ConfigureAwait(false);
            }
            else if (stage == "deploy")
            {
                report = await RunDeployStageAsync(options, runner, execution).ConfigureAwait(false);
            }
            else
            {
                throw new UsageException("--stage 必须为 host 或 deploy。");
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            Console.Error.WriteLine("执行链环境错误：" + exception.Message);
            return 4;
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            Console.Error.WriteLine("执行链环境错误：无法启动工具进程（" + exception.Message + "）。");
            return 4;
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine("执行链 I/O 错误：" + exception.Message);
            return 4;
        }

        var outputPath = ResolveOutputPath(options, paths, report.PlanId);
        var outputDirectory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(report, JsonOptions), Utf8NoBom)
            .ConfigureAwait(false);
        PrintReport(report, outputPath);
        return report.ExitCode;
    }

    private static async Task<StageReport> RunDeployStageAsync(
        CommandOptions options,
        IProcessRunner runner,
        StageExecutionOptions execution)
    {
        var templatesRoot = Optional(options, "templates-root");
        templatesRoot = templatesRoot is null
            ? CliRuntime.FindRepositoryDirectory(Path.Combine("templates", "diskpart"))
            : Path.GetFullPath(templatesRoot);

        // 缺省参数优先取 manifests/p4c/deploy.yaml 的 stage 段（闸门 3 实跑固化）；
        // 单文件发布到 WinPE 时清单不可用，此时必须显式传参。
        var stage = LoadStageManifest(options);
        var diskNumber = ResolveInt(options, "disk", stage?.Target?.Disk);
        var windowsPartition = ResolveInt(options, "windows-partition", stage?.Target?.WindowsPartition);
        var espPartition = ResolveIntOptional(options, "esp-partition", stage?.Target?.EspPartition) ?? 0;
        var bootMode = ParseBootMode(Optional(options, "boot-mode"));
        var request = new DeployStageRequest
        {
            MediaRoot = Optional(options, "media-root") ?? string.Empty,
            ShareUnc = Optional(options, "share-unc") ?? stage?.ShareUnc
                ?? throw new UsageException("必须提供 --share-unc，或在 manifests/p4c/deploy.yaml 的 stage.shareUnc 固化共享 UNC。"),
            ShareLetter = Optional(options, "share-letter") ?? stage?.ShareLetter
                ?? throw new UsageException("必须提供 --share-letter，或在 manifests/p4c/deploy.yaml 的 stage.shareLetter 固化盘符。"),
            DiskNumber = diskNumber,
            WindowsPartitionNumber = windowsPartition,
            EspPartitionNumber = espPartition,
            BootMode = bootMode,
            WindowsCapacityGb = ResolveInt(options, "windows-size-gb", stage?.Target?.WindowsSizeGb),
            Discriminator = Optional(options, "discriminator") ?? stage?.Discriminator
                ?? throw new UsageException("必须提供 --discriminator，或在 manifests/p4c/deploy.yaml 的 stage.discriminator 固化判别串。"),
            InstallIndex = ResolveInt(options, "index", stage?.Index),
            WindowsLetter = Optional(options, "windows-letter") ?? stage?.WindowsLetter
                ?? throw new UsageException("必须提供 --windows-letter，或在 manifests/p4c/deploy.yaml 的 stage.windowsLetter 固化盘符。"),
            EspLetter = Optional(options, "esp-letter") ?? stage?.EspLetter
                ?? throw new UsageException("必须提供 --esp-letter，或在 manifests/p4c/deploy.yaml 的 stage.espLetter 固化盘符。"),
            WindowsLabel = Optional(options, "windows-label") ?? stage?.WindowsLabel
                ?? throw new UsageException("必须提供 --windows-label，或在 manifests/p4c/deploy.yaml 的 stage.windowsLabel 固化卷标。"),
            ConfirmToken = Optional(options, "confirm-token"),
            BcdToken = Optional(options, "bcd-token"),
            BcdApprovalContext = BuildBcdApprovalContext(
                options, diskNumber, windowsPartition, espPartition, bootMode),
            BcdTrustPublicKeyPath = Optional(options, "bcd-public-key"),
            DriverDirs = SplitList(Optional(options, "driver-dirs")),
            DriverPackages = SplitList(Optional(options, "driver-packages")),
            TemplatesRoot = templatesRoot,
            EmitFirstBootEvidence = options.Has("first-boot-evidence"),
            FirstBootEvidenceShareUnc = Optional(options, "first-boot-evidence-share"),
            FirstLogonCleanup = DeploymentCleanupDefaults.CreateDefault()
        };
        var executor = new DeployStageExecutor(runner, new ProcessEnvironmentProbe(runner));
        return await executor.RunAsync(request, execution).ConfigureAwait(false);
    }

    private static BcdApprovalContext? BuildBcdApprovalContext(
        CommandOptions options,
        int diskNumber,
        int windowsPartition,
        int espPartition,
        DeployBootMode bootMode)
    {
        var planSha256 = Optional(options, "bcd-plan-sha256");
        var jobId = Optional(options, "bcd-job-id");
        if (string.IsNullOrWhiteSpace(planSha256) && string.IsNullOrWhiteSpace(jobId))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(planSha256) || string.IsNullOrWhiteSpace(jobId))
        {
            throw new UsageException("--bcd-plan-sha256 与 --bcd-job-id 必须成对提供（用于校验 BCDSIG-v1 信封绑定）。");
        }

        var esp = bootMode == DeployBootMode.Legacy || espPartition <= 0 ? (int?)null : espPartition;
        var approvalBootMode = bootMode switch
        {
            DeployBootMode.Auto => BcdBootMode.Auto,
            DeployBootMode.Uefi => BcdBootMode.Uefi,
            DeployBootMode.Legacy => BcdBootMode.Legacy,
            _ => throw new UsageException("--boot-mode 非法。")
        };
        return new BcdApprovalContext(planSha256, jobId, diskNumber, windowsPartition, esp, approvalBootMode);
    }

    private static P4CStageManifest? LoadStageManifest(CommandOptions options)
    {
        var manifestRoot = Optional(options, "manifest-root");
        var root = manifestRoot is null
            ? CliRuntime.TryFindRepositoryDirectory(Path.Combine("manifests", "p4c"))
            : Path.GetFullPath(manifestRoot);
        return root is null ? null : P4CManifestLoader.Load(root).Deploy.Stage;
    }

    private static string ResolveOutputPath(CommandOptions options, DesktopOpsPaths paths, string planId)
    {
        var outputPath = Optional(options, "out");
        return outputPath is null
            ? Path.Combine(paths.RootDirectory, "artifacts", planId + ".json")
            : Path.GetFullPath(outputPath);
    }

    private static string? Optional(CommandOptions options, string key)
    {
        var value = options.Get(key);
        return string.IsNullOrWhiteSpace(value) || value == "true" ? null : value;
    }

    private static string[] SplitList(string? text)
        => string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static int ResolveInt(CommandOptions options, string key, int? fallback)
    {
        var text = Optional(options, key);
        if (text is null)
        {
            return fallback
                ?? throw new UsageException(
                    "必须提供 --" + key + "，或在 manifests/p4c/deploy.yaml 的 stage 段固化对应参数。");
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new UsageException("--" + key + " 必须是整数。");
    }

    private static int? ResolveIntOptional(CommandOptions options, string key, int? fallback)
    {
        var text = Optional(options, key);
        if (text is null)
        {
            return fallback;
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new UsageException("--" + key + " 必须是整数。");
    }

    private static DeployBootMode ParseBootMode(string? text)
        => text?.ToLowerInvariant() switch
        {
            null => DeployBootMode.Auto,
            "auto" => DeployBootMode.Auto,
            "uefi" => DeployBootMode.Uefi,
            "legacy" or "bios" or "mbr" => DeployBootMode.Legacy,
            _ => throw new UsageException("--boot-mode 必须为 auto、uefi 或 legacy（legacy 别名 bios/mbr）。")
        };

    private static void PrintReport(StageReport report, string outputPath)
    {
        Console.WriteLine("阶段： " + report.Stage + "｜" + (report.DryRun ? "dry-run（零变更）" : "真实执行"));
        Console.WriteLine("报告： " + report.PlanId);
        Console.WriteLine();
        foreach (var step in report.Steps)
        {
            Console.WriteLine("[" + step.Outcome + "] " + step.StepId + " " + step.Title);
            Console.WriteLine("    命令/动作：" + step.CommandLine);
            if (step.ProcessExitCode is { } exitCode)
            {
                Console.WriteLine("    退出码：" + exitCode.ToString(CultureInfo.InvariantCulture));
            }

            if (!string.IsNullOrWhiteSpace(step.Message))
            {
                Console.WriteLine("    说明：" + step.Message);
            }

            if (!string.IsNullOrWhiteSpace(step.Detail))
            {
                Console.WriteLine("    ---- 审阅文本 ----");
                foreach (var line in step.Detail.Split('\n'))
                {
                    Console.WriteLine("    " + line.TrimEnd('\r'));
                }
            }
        }

        Console.WriteLine();
        Console.WriteLine("阻断：" + (report.Blocked ? "是（" + string.Join("；", report.BlockedReasons) + "）" : "否"));
        Console.WriteLine("退出码：" + report.ExitCode.ToString(CultureInfo.InvariantCulture));
        Console.WriteLine("证据：" + outputPath);
        if (report.Blocked)
        {
            Console.WriteLine("结论：守门链存在阻断，禁止继续；真实执行必须修复后重跑。");
        }
        else if (report.DryRun)
        {
            Console.WriteLine("结论：dry-run 渲染完成（零变更）；核对无误后由用户批准 --allow-mutations 才能真实执行。");
        }
        else
        {
            Console.WriteLine("结论：阶段执行完成；未自动回滚，回滚决策（revertToSnapshot）保留人工。");
        }
    }
}
