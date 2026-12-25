using DesktopOps.Core.Logging;
using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Software;
using DesktopOps.Infrastructure.Tools;
using DesktopOps.Infrastructure.Tools.FontChanger;
using DesktopOps.Infrastructure.Tools.ProfileRelocation;

namespace DesktopOps.Cli.Commands;

/// <summary>tools 命令：列出/预演重装后小工具（当前仅预留接口与处理器扩展点，默认 dry-run）。</summary>
internal static class ToolsCommands
{
    /// <summary>执行 tools 子命令。</summary>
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
            "list" => await ListAsync(options).ConfigureAwait(false),
            "run" => await ExecuteAsync(options).ConfigureAwait(false),
            _ => UnknownCommand(command)
        };
    }

    private static async Task<int> ListAsync(CommandOptions options)
    {
        using var sink = CliRuntime.CreateLogger(out var logger);
        var service = CreateService(options, logger);
        var result = await service.ListAsync().ConfigureAwait(false);
        Console.WriteLine(result.Message);
        if (!result.Available)
        {
            return 1;
        }

        foreach (var item in result.Items)
        {
            Console.WriteLine(
                $"  {item.Id,-24} {RiskText(item.RiskLevel),-4} kind={item.Kind,-16} 需确认={(item.RequiresConfirmation ? "是" : "否")}  {item.Name}");
        }

        return 0;
    }

    private static async Task<int> ExecuteAsync(CommandOptions options)
    {
        using var sink = CliRuntime.CreateLogger(out var logger);
        var service = CreateService(options, logger);
        var toolId = options.Require("tool");
        var dryRun = !options.Has("apply");
        var confirmed = options.Has("confirm") && !string.Equals(options.Get("confirm"), "false", StringComparison.OrdinalIgnoreCase);
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in options.Snapshot())
        {
            if (pair.Key is "tool" or "apply" or "confirm" or "catalog")
            {
                continue;
            }

            parameters[pair.Key] = pair.Value;
        }

        var result = await service.ExecuteAsync(
            new ToolExecutionRequest(toolId, dryRun, confirmed)
            {
                Parameters = parameters.Count == 0 ? null : parameters
            }).ConfigureAwait(false);
        Console.WriteLine(result.Message);
        return result.Succeeded ? 0 : 1;
    }

    private static ToolService CreateService(CommandOptions options, IStructuredLogger logger)
    {
        var catalogDirectory = Optional(options, "catalog")
            ?? CliRuntime.FindRepositoryDirectory(Path.Combine("manifests", "tools"));
        var paths = DesktopOpsPaths.CreateDefault();
        var processRunner = new ProcessRunner(logger);
        var httpClient = new HttpClient { Timeout = TimeSpan.FromHours(2) };
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("DesktopOps/0.2");
        var python = new BundledPythonRuntime(
            new PythonRuntimeOptions(
                ResolvePythonArchive(),
                Path.Combine(paths.RootDirectory, "python", "3.15.3")),
            processRunner,
            logger);
        var routes = new DownloadRouteSelector(new HttpDownloadRouteProbe(httpClient, logger), logger);
        var probe = new WindowsToolSystemProbe();
        var launcher = new ShellUrlLauncher(logger);
        var handlers = new IToolHandler[]
        {
            new PythonToolHandler(python, Path.Combine(catalogDirectory, "scripts")),
            new LinkToolHandler(launcher, probe),
            new DownloadInstallToolHandler(
                new ToolArtifactDownloader(httpClient, routes, paths.SoftwareCacheDirectory, logger),
                processRunner,
                probe),
            new FontChangerToolHandler(
                new FontChangerService(new SystemFontApi(), Path.Combine(paths.RootDirectory, "tools", "font-changer-backup.json")),
                probe),
            new ProfileRelocationToolHandler(new ProfileRelocationService(
                processRunner,
                new WindowsProfileRegistry(processRunner),
                new PhysicalProfileFileSystem(),
                Path.Combine(paths.RootDirectory, "tools", "profile-relocation")))
        };
        return ToolService.LoadFromDirectory(catalogDirectory, handlers, logger);
    }

    private static string ResolvePythonArchive()
    {
        var fileName = "python_embed_3153.zip";
        var baseCandidate = Path.Combine(AppContext.BaseDirectory, "assets", "python", fileName);
        if (File.Exists(baseCandidate))
        {
            return baseCandidate;
        }

        var repoAssets = CliRuntime.TryFindRepositoryDirectory(Path.Combine("assets", "python"));
        if (repoAssets is not null)
        {
            var repoCandidate = Path.Combine(repoAssets, fileName);
            if (File.Exists(repoCandidate))
            {
                return repoCandidate;
            }
        }

        return baseCandidate;
    }

    private static string RiskText(ToolRiskLevel level) => level switch
    {
        ToolRiskLevel.Low => "低",
        ToolRiskLevel.Medium => "中",
        _ => "高"
    };

    private static string? Optional(CommandOptions options, string key)
    {
        var value = options.Get(key);
        return string.IsNullOrWhiteSpace(value) || value == "true" ? null : value;
    }

    private static bool IsHelp(string argument) => argument is "help" or "--help" or "-h";

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine("未知 tools 子命令：" + command);
        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("用法：");
        Console.WriteLine("  tools list [--catalog <dir>]");
        Console.WriteLine("    列出 manifests/tools 声明的小工具（当前为接口预留，默认无具体工具）。");
        Console.WriteLine("  tools run --tool <id> [--apply --confirm] [--catalog <dir>] [--face <字体> --size <磅> --bold true|false | --action restore]");
        Console.WriteLine("    默认 dry-run；--apply 才真实执行，需二次确认的工具必须同时加 --confirm；其余 --key value 作为处理器参数（如字体修改的 face/size/bold/action）。");
        Console.WriteLine("    家目录迁移：--action known-folders --target D:\\Users\\<用户名> [--removeSource true]（在线迁移常用文件夹）；");
        Console.WriteLine("               --action full-profile --sid <SID> --target D:\\Users\\<用户名>（离线完整迁移，非当前账户）；--action restore（恢复上次迁移注册表）。");
    }
}
