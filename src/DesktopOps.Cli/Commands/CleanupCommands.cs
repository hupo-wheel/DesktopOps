using System.Globalization;
using DesktopOps.Core.Cleanup;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Cleanup;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Tools;

namespace DesktopOps.Cli.Commands;

/// <summary>cleanup 命令：只读扫描与先确认后执行的垃圾清理（默认 dry-run）。</summary>
internal static class CleanupCommands
{
    /// <summary>执行 cleanup 子命令。</summary>
    /// <param name="args">参数。</param>
    /// <returns>退出码。</returns>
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

        var command = args[0].ToLowerInvariant();
        var options = CommandOptions.Parse(args[1..]);
        return command switch
        {
            "scan" => await ScanAsync(options).ConfigureAwait(false),
            "run" => await ExecuteAsync(options).ConfigureAwait(false),
            _ => UnknownCommand(command)
        };
    }

    private static async Task<int> ScanAsync(CommandOptions options)
    {
        using var sink = CliRuntime.CreateLogger(out var logger);
        var service = CreateService(options, logger);
        var result = await service.ScanAsync().ConfigureAwait(false);
        Console.WriteLine(result.Message);
        if (!result.Available)
        {
            return 1;
        }

        foreach (var item in result.Items)
        {
            Console.WriteLine(string.Create(
                CultureInfo.CurrentCulture,
                $"  {item.Id,-24} {RiskText(item.RiskLevel),-4} {FormatBytes(item.EstimatedBytes),10}  默认={(item.DefaultSelected ? "是" : "否")}  需确认={(item.RequiresConfirmation ? "是" : "否")}  {item.GroupName} / {item.Name}"));
        }

        return 0;
    }

    private static async Task<int> ExecuteAsync(CommandOptions options)
    {
        using var sink = CliRuntime.CreateLogger(out var logger);
        var service = CreateService(options, logger);
        var scan = await service.ScanAsync().ConfigureAwait(false);
        if (!scan.Available)
        {
            Console.WriteLine(scan.Message);
            return 1;
        }

        var ids = SplitList(options.Get("categories"));
        if (ids.Count == 0)
        {
            Console.WriteLine("必须用 --categories 显式指定清理项 id（逗号分隔）；可先执行 cleanup scan 查看清单。");
            return 2;
        }

        var confirmed = SplitList(options.Get("confirm"));
        var dryRun = !options.Has("apply");
        var result = await service.ExecuteAsync(new CleanupRequest(ids, dryRun, confirmed)).ConfigureAwait(false);
        Console.WriteLine(result.Message);
        foreach (var item in result.Items)
        {
            Console.WriteLine(string.Create(
                CultureInfo.CurrentCulture,
                $"  [{(item.Succeeded ? "成功" : "失败")}] {item.CategoryId} 释放 {FormatBytes(item.FreedBytes)}：{item.Message}"));
        }

        return result.Succeeded ? 0 : 1;
    }

    private static SystemCleanupService CreateService(CommandOptions options, IStructuredLogger logger)
    {
        var catalogDirectory = Optional(options, "catalog")
            ?? CliRuntime.FindRepositoryDirectory(Path.Combine("manifests", "cleanup"));
        var processRunner = new ProcessRunner(logger);
        var paths = DesktopOpsPaths.CreateDefault();
        var python = new BundledPythonRuntime(
            new PythonRuntimeOptions(
                ResolvePythonArchive(),
                Path.Combine(paths.RootDirectory, "python", "3.15.3")),
            processRunner,
            logger);
        return SystemCleanupService.LoadFromDirectory(
            catalogDirectory,
            processRunner,
            logger,
            python: python,
            cleanupScriptsDirectory: Path.Combine(catalogDirectory, "scripts"));
    }

    private static string ResolvePythonArchive()
    {
        const string fileName = "python_embed_3153.zip";
        var baseCandidate = Path.Combine(AppContext.BaseDirectory, "assets", "python", fileName);
        if (File.Exists(baseCandidate))
        {
            return baseCandidate;
        }

        var repoAssets = CliRuntime.TryFindRepositoryDirectory(Path.Combine("assets", "python"));
        if (repoAssets is not null)
        {
            var candidate = Path.Combine(repoAssets, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return baseCandidate;
    }

    private static List<string> SplitList(string? value)
        => string.IsNullOrWhiteSpace(value) || value == "true"
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static string RiskText(CleanupRiskLevel level) => level switch
    {
        CleanupRiskLevel.Low => "低",
        CleanupRiskLevel.Medium => "中",
        _ => "高"
    };

    private static string FormatBytes(long bytes)
    {
        const double Gib = 1024d * 1024d * 1024d;
        const double Mib = 1024d * 1024d;
        const double Kib = 1024d;
        return bytes >= Gib
            ? string.Create(CultureInfo.CurrentCulture, $"{bytes / Gib:F2} GB")
            : bytes >= Mib
                ? string.Create(CultureInfo.CurrentCulture, $"{bytes / Mib:F1} MB")
                : bytes >= Kib
                    ? string.Create(CultureInfo.CurrentCulture, $"{bytes / Kib:F0} KB")
                    : string.Create(CultureInfo.CurrentCulture, $"{bytes} B");
    }

    private static string? Optional(CommandOptions options, string key)
    {
        var value = options.Get(key);
        return string.IsNullOrWhiteSpace(value) || value == "true" ? null : value;
    }

    private static bool IsHelp(string argument) => argument is "help" or "--help" or "-h";

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine("未知 cleanup 子命令：" + command);
        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("用法：");
        Console.WriteLine("  cleanup scan [--catalog <dir>]");
        Console.WriteLine("    只读扫描可清理项与预计空间（默认清单目录 manifests/cleanup）。");
        Console.WriteLine("  cleanup run --categories <id,id> [--apply --confirm <id,id>] [--catalog <dir>]");
        Console.WriteLine("    默认 dry-run 只报告预计释放量；--apply 才真实执行，需二次确认的项必须同时列入 --confirm。");
    }
}
