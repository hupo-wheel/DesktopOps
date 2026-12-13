using DesktopOps.Infrastructure.Dism;
using DesktopOps.Infrastructure.Imaging;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Pe;
using DesktopOps.Infrastructure.Pe.Bcd;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Cli.Commands;

/// <summary>pe 命令组：PE 定制 WIM 构建与一次性 PE 引导注册/查询/卸载。</summary>
internal static class PeCommands
{
    /// <summary>执行 pe。</summary>
    /// <param name="args">参数。</param>
    /// <returns>退出码：0 成功；2 校验/用法错误；1 执行失败。</returns>
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 2;
        }

        if (IsHelp(args[0]))
        {
            PrintUsage();
            return 0;
        }

        if (string.Equals(args[0], "build", StringComparison.OrdinalIgnoreCase))
        {
            return await RunBuildAsync(CommandOptions.Parse(args[1..])).ConfigureAwait(false);
        }

        if (string.Equals(args[0], "boot", StringComparison.OrdinalIgnoreCase))
        {
            return await RunBootAsync(args[1..]).ConfigureAwait(false);
        }

        Console.Error.WriteLine("未知子命令：" + args[0]);
        PrintUsage();
        return 2;
    }

    private static async Task<int> RunBootAsync(string[] args)
    {
        if (args.Length == 0)
        {
            PrintBootUsage();
            return 2;
        }

        if (IsHelp(args[0]))
        {
            PrintBootUsage();
            return 0;
        }

        var options = CommandOptions.Parse(args[1..]);
        return args[0].ToLowerInvariant() switch
        {
            "register" => await RunBootRegisterAsync(options).ConfigureAwait(false),
            "status" => await RunBootStatusAsync().ConfigureAwait(false),
            "unregister" => await RunBootUnregisterAsync(options).ConfigureAwait(false),
            _ => BootUnknown(args[0])
        };
    }

    private static async Task<int> RunBootRegisterAsync(CommandOptions options)
    {
        var wim = Path.GetFullPath(options.Require("wim"));
        var staging = Path.GetFullPath(
            options.Get("staging") ?? PeBootOrchestrator.DefaultStagingDirectory);
        var description = options.Get("description");
        var apply = options.Has("allow-mutations");
        var force = options.Has("force");

        using var sink = CliRuntime.CreateLogger(out var logger);
        var paths = DesktopOpsPaths.CreateDefault();
        var processRunner = new ProcessRunner(logger);
        var orchestrator = new PeBootOrchestrator(new BcdService(processRunner, logger), logger);

        Console.WriteLine(apply
            ? "PE 引导注册（真实执行）：将写入 BCD 并设置一次性 bootsequence。"
            : "PE 引导注册（dry-run）：仅生成计划与校验，不写入 BCD。");
        var request = new PeBootRegisterRequest(
            wim,
            options.Get("sdi"),
            staging,
            paths.PeBootDirectory,
            description,
            apply,
            force);

        PeBootOutcome outcome;
        try
        {
            outcome = await orchestrator.RegisterAsync(request).ConfigureAwait(false);
        }
        catch (BcdException exception)
        {
            Console.Error.WriteLine("BCD 操作失败：" + exception.Message);
            return 1;
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine("I/O 失败：" + exception.Message);
            return 1;
        }

        if (outcome.Plan is not null)
        {
            Console.WriteLine();
            Console.WriteLine((apply ? "注册计划：" : "注册计划（dry-run）："));
            Console.WriteLine("  描述：" + outcome.Plan.Description);
            Console.WriteLine("  暂存目录：" + outcome.Plan.StagingDirectory);
            Console.WriteLine("  固件加载器：" + outcome.Plan.LoaderPath);
            Console.WriteLine("  ramdisk 设备：" + outcome.Plan.RamdiskDeviceValue);
            Console.WriteLine("  动作：");
            foreach (var action in outcome.Plan.Actions)
            {
                Console.WriteLine("    - [" + action.Kind + "] " + action.Target + "（" + action.Detail + "）");
            }

            Console.WriteLine("计划工件：" + outcome.PlanFile);
        }

        if (!outcome.Succeeded)
        {
            Console.Error.WriteLine("注册未完成：");
            foreach (var error in outcome.Errors)
            {
                Console.Error.WriteLine("  - " + error);
            }

            return outcome.Plan is null ? 2 : 1;
        }

        if (outcome.Report is not null)
        {
            Console.WriteLine();
            Console.WriteLine(outcome.Report.Summary);
            Console.WriteLine("  加载器 GUID：" + outcome.Report.LoaderGuid);
            Console.WriteLine("  报告工件：" + outcome.ReportFile);
            Console.WriteLine("下一步：优雅关机（vmrun stop soft / shutdown /s /t 0），不要硬重置；再次启动将进入 PE。");
        }

        return 0;
    }

    private static async Task<int> RunBootStatusAsync()
    {
        using var sink = CliRuntime.CreateLogger(out var logger);
        var paths = DesktopOpsPaths.CreateDefault();
        var processRunner = new ProcessRunner(logger);
        var orchestrator = new PeBootOrchestrator(new BcdService(processRunner, logger), logger);

        PeBootStatus status;
        try
        {
            status = await orchestrator.GetStatusAsync(paths.PeBootDirectory).ConfigureAwait(false);
        }
        catch (BcdException exception)
        {
            Console.Error.WriteLine("BCD 操作失败：" + exception.Message);
            return 1;
        }

        Console.WriteLine("PE 引导状态：");
        Console.WriteLine("  暂存目录：" + status.StagingDirectory + (status.StagingExists ? "" : "（不存在）"));
        if (status.StagedFiles.Count > 0)
        {
            Console.WriteLine("  暂存文件：");
            foreach (var file in status.StagedFiles)
            {
                Console.WriteLine("    - " + file.Name + "（" + file.Bytes + " 字节）");
            }
        }

        Console.WriteLine("  加载器条目：" + (status.LoaderEntryExists ? status.LoaderGuid : "无"));
        Console.WriteLine("  待执行 bootsequence：" + (status.PendingBootSequence ?? "无"));
        Console.WriteLine("  {ramdiskoptions}：" + (status.RamdiskOptionsExists ? "存在" : "无"));
        Console.WriteLine("  钩子结果：" + (status.HookResult ?? "（暂无）"));
        return 0;
    }

    private static async Task<int> RunBootUnregisterAsync(CommandOptions options)
    {
        var apply = options.Has("allow-mutations");
        using var sink = CliRuntime.CreateLogger(out var logger);
        var paths = DesktopOpsPaths.CreateDefault();
        var processRunner = new ProcessRunner(logger);
        var orchestrator = new PeBootOrchestrator(new BcdService(processRunner, logger), logger);

        Console.WriteLine(apply
            ? "PE 引导卸载（真实执行）：将清理本工具注册的资产。"
            : "PE 引导卸载（dry-run）：仅生成计划。");
        PeBootOutcome outcome;
        try
        {
            outcome = await orchestrator.UnregisterAsync(
                new PeBootUnregisterRequest(paths.PeBootDirectory, apply)).ConfigureAwait(false);
        }
        catch (BcdException exception)
        {
            Console.Error.WriteLine("BCD 操作失败：" + exception.Message);
            return 1;
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine("I/O 失败：" + exception.Message);
            return 1;
        }

        if (outcome.Plan is not null)
        {
            Console.WriteLine();
            Console.WriteLine("卸载动作：");
            if (outcome.Plan.Actions.Count == 0)
            {
                Console.WriteLine("  （无可清理资产）");
            }

            foreach (var action in outcome.Plan.Actions)
            {
                Console.WriteLine("    - [" + action.Kind + "] " + action.Target + "（" + action.Detail + "）");
            }

            Console.WriteLine("计划工件：" + outcome.PlanFile);
        }

        if (!outcome.Succeeded)
        {
            Console.Error.WriteLine("卸载未完成：");
            foreach (var error in outcome.Errors)
            {
                Console.Error.WriteLine("  - " + error);
            }

            return 1;
        }

        if (outcome.Report is not null)
        {
            Console.WriteLine();
            Console.WriteLine(outcome.Report.Summary);
            Console.WriteLine("  报告工件：" + outcome.ReportFile);
        }

        return 0;
    }

    private static int BootUnknown(string command)
    {
        Console.Error.WriteLine("未知 boot 子命令：" + command);
        PrintBootUsage();
        return 2;
    }

    private static async Task<int> RunBuildAsync(CommandOptions options)
    {
        var source = Path.GetFullPath(options.Require("source"));
        var output = Path.GetFullPath(options.Require("output"));
        var manifestRoot = options.Get("manifest-root")
            ?? CliRuntime.FindRepositoryDirectory(Path.Combine("manifests", "pe"));
        var payload = options.Get("payload");
        var dryRun = !options.Has("allow-mutations");

        using var sink = CliRuntime.CreateLogger(out var logger);
        var paths = DesktopOpsPaths.CreateDefault();
        var processRunner = new ProcessRunner(logger);
        var orchestrator = new PeBuildOrchestrator(
            new PowerShellIsoMounter(processRunner),
            new FirPeSourceProvider(),
            new PeWimBuilder(new DismService(processRunner, new DismOptions(), logger), logger),
            logger);

        Console.WriteLine(dryRun
            ? "PE 构建（dry-run）：仅生成计划，不写入目标文件。"
            : "PE 构建（真实执行）：将提取 WIM 副本并注入钩子与载荷。");
        var request = new PeBuildRequest(source, output, paths.PeBuildsDirectory, manifestRoot, payload, dryRun);

        PeBuildOutcome outcome;
        try
        {
            outcome = await orchestrator.RunAsync(request).ConfigureAwait(false);
        }
        catch (PeManifestException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 2;
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine("I/O 失败：" + exception.Message);
            return 1;
        }
        catch (DismException exception)
        {
            Console.Error.WriteLine("DISM 失败：" + exception.Message);
            return 1;
        }

        if (outcome.Plan is not null)
        {
            PrintPlan(outcome.Plan);
            Console.WriteLine("计划工件：" + outcome.PlanFile);
        }

        if (!outcome.Succeeded)
        {
            Console.Error.WriteLine("构建阻断：");
            foreach (var error in outcome.Errors)
            {
                Console.Error.WriteLine("  - " + error);
            }

            return 2;
        }

        if (outcome.Report is not null)
        {
            Console.WriteLine();
            Console.WriteLine("构建完成：");
            Console.WriteLine("  输出 WIM：" + outcome.Report.OutputWimPath);
            Console.WriteLine("  WIM SHA256：" + outcome.Report.OutputWimSha256);
            Console.WriteLine("  报告工件：" + outcome.ReportFile);
        }

        return 0;
    }

    private static void PrintPlan(PeBuildPlan plan)
    {
        Console.WriteLine();
        Console.WriteLine("构建计划：");
        Console.WriteLine("  Provider：" + plan.ProviderId);
        Console.WriteLine("  源 ISO：" + plan.SourceIsoPath);
        Console.WriteLine("  源卷标：" + plan.SourceVolumeLabel);
        Console.WriteLine("  镜像索引：" + plan.WimIndex);
        Console.WriteLine("  源 WIM：" + plan.SourceWimBytes + " 字节");
        Console.WriteLine("  输出目录：" + plan.OutputDirectory);
        Console.WriteLine("  提取项：");
        foreach (var item in plan.Extractions)
        {
            Console.WriteLine("    - " + item.SourceRelativePath + " → " + item.FileName + "（" + item.SizeBytes + " 字节）");
        }

        Console.WriteLine("  注入项：");
        foreach (var item in plan.Injections)
        {
            Console.WriteLine("    - [" + item.Kind + "] " + item.SourcePath + " → " + item.TargetPath);
        }
    }

    private static bool IsHelp(string argument)
        => string.Equals(argument, "help", StringComparison.OrdinalIgnoreCase)
            || string.Equals(argument, "--help", StringComparison.OrdinalIgnoreCase)
            || string.Equals(argument, "-h", StringComparison.OrdinalIgnoreCase);

    private static void PrintUsage()
    {
        Console.WriteLine("用法：");
        Console.WriteLine("  desktopops pe build --source <PE.iso> --output <dir> [--payload <dir>] [--manifest-root <dir>] [--allow-mutations]");
        Console.WriteLine("  desktopops pe boot register --wim <WIM> [--sdi <BOOT.SDI>] [--staging <dir>] [--description <text>] [--allow-mutations] [--force]");
        Console.WriteLine("  desktopops pe boot status");
        Console.WriteLine("  desktopops pe boot unregister [--allow-mutations]");
        Console.WriteLine();
        Console.WriteLine("build 默认 dry-run：仅生成构建计划（%ProgramData%\\DesktopOps\\pe-builds）。");
        Console.WriteLine("追加 --allow-mutations 才会提取 WIM 副本并注入钩子/载荷（源 ISO 只读，不被修改）。");
        Console.WriteLine("boot 默认 dry-run：register 计划落盘但不写 BCD；--allow-mutations 才真实写入。");
        Console.WriteLine("boot register 暂存目录必须在系统盘（默认 C:\\DesktopOpsPE），全部写入后逐项 verify。");
        Console.WriteLine("注册后请优雅关机再启动（勿硬重置，避免丢失 BCD 事务日志）；本工具不会自动重启。");
    }

    private static void PrintBootUsage()
    {
        Console.WriteLine("用法：");
        Console.WriteLine("  desktopops pe boot register --wim <WIM> [--sdi <BOOT.SDI>] [--staging <dir>] [--description <text>] [--allow-mutations] [--force]");
        Console.WriteLine("  desktopops pe boot status");
        Console.WriteLine("  desktopops pe boot unregister [--allow-mutations]");
        Console.WriteLine();
        Console.WriteLine("register 默认 dry-run；--allow-mutations 才写入 BCD 并设置一次性 bootsequence。");
        Console.WriteLine("--sdi 缺省取 WIM 同目录 BOOT.SDI；--staging 缺省 C:\\DesktopOpsPE（必须在系统盘）。");
        Console.WriteLine("--force 覆盖冲突（已有待执行 bootsequence / 暂存内容不同 / ramdiskoptions 指向他处）。");
        Console.WriteLine("注册后请优雅关机再启动（勿硬重置）；本工具不会自动重启。");
    }
}
