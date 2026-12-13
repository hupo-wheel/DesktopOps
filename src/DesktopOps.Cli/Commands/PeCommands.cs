using DesktopOps.Infrastructure.Dism;
using DesktopOps.Infrastructure.Imaging;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Pe;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Cli.Commands;

/// <summary>pe 命令组：PE 定制 WIM 构建（FirPE 基座，注入 DesktopOps 钩子与载荷）。</summary>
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

        if (!string.Equals(args[0], "build", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("未知子命令：" + args[0]);
            PrintUsage();
            return 2;
        }

        return await RunBuildAsync(CommandOptions.Parse(args[1..])).ConfigureAwait(false);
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
        Console.WriteLine();
        Console.WriteLine("默认 dry-run：仅生成构建计划（%ProgramData%\\DesktopOps\\pe-builds）。");
        Console.WriteLine("追加 --allow-mutations 才会提取 WIM 副本并注入钩子/载荷（源 ISO 只读，不被修改）。");
        Console.WriteLine("--payload 指向 DesktopOps.Cli 自包含发布目录；缺省时仅注入钩子（探针模式）。");
    }
}
