using System.Globalization;
using System.Text;
using System.Text.Json;
using DesktopOps.Infrastructure.Dism;
using DesktopOps.Infrastructure.Imaging;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Settings;

namespace DesktopOps.Cli.Commands;

/// <summary>image 命令：inspect（ISO 探测）、cache list/clean（wimcache 管理）。</summary>
internal static class ImageCommands
{
    private static readonly JsonSerializerOptions PrintOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>执行 image 子命令。</summary>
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
            "inspect" => await InspectAsync(options).ConfigureAwait(false),
            "cache" => await CacheAsync(args[1..]).ConfigureAwait(false),
            _ => UnknownCommand(command)
        };
    }

    private static async Task<int> CacheAsync(string[] args)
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

        var sub = args[0].ToLowerInvariant();
        var options = CommandOptions.Parse(args[1..]);
        return sub switch
        {
            "list" => await ListCacheAsync(options).ConfigureAwait(false),
            "clean" => await CleanCacheAsync(options).ConfigureAwait(false),
            _ => UnknownCommand("image cache " + sub)
        };
    }

    private static async Task<int> InspectAsync(CommandOptions options)
    {
        var iso = Path.GetFullPath(options.Require("iso"));
        if (!File.Exists(iso))
        {
            throw new UsageException("ISO 文件不存在：" + iso);
        }

        using var sink = CliRuntime.CreateLogger(out var logger);
        var runner = new ProcessRunner(logger);
        var inspector = new ImageInspector(
            new DismService(runner),
            new PowerShellIsoMounter(runner),
            logger);

        Console.WriteLine("正在计算 ISO SHA256（只读）…");
        var sha256 = await ImageHasher.ComputeSha256Async(iso).ConfigureAwait(false);
        Console.WriteLine("正在只读挂载探测（完成后自动卸载）…");
        var inspection = await inspector.InspectAsync(iso).ConfigureAwait(false);

        var result = new
        {
            inspection.IsoPath,
            sha256,
            inspection.DriveLetter,
            inspection.ImageFile,
            inspection.ImageFileSizeBytes,
            format = inspection.Format.ToString(),
            inspection.HasSxs,
            inspection.InspectionSource,
            inspection.Warnings,
            indexes = inspection.Indexes.Select(item => new
            {
                item.Index,
                item.Name,
                item.Edition,
                item.Version,
                item.Architecture,
                languages = item.Languages,
                item.ExpandedSizeBytes
            }).ToArray()
        };
        Console.WriteLine(JsonSerializer.Serialize(result, PrintOptions));
        return 0;
    }

    private static async Task<int> ListCacheAsync(CommandOptions options)
    {
        var cacheRoot = ResolveCacheRoot(options, out _);
        var store = new ImageCacheStore(cacheRoot);
        var entries = new List<object>();
        if (Directory.Exists(cacheRoot))
        {
            foreach (var directory in Directory.GetDirectories(cacheRoot))
            {
                var key = Path.GetFileName(directory);
                if (!ImageCacheStore.IsValidKey(key))
                {
                    continue;
                }

                var metadata = await store.ReadMetadataAsync(key).ConfigureAwait(false);
                entries.Add(new
                {
                    key,
                    entryDirectory = directory,
                    referencedByPlans = store.GetReferences(key),
                    metadata
                });
            }
        }

        Console.WriteLine(JsonSerializer.Serialize(
            new { cacheRoot, entries },
            PrintOptions));
        return 0;
    }

    private static async Task<int> CleanCacheAsync(CommandOptions options)
    {
        var all = options.Has("all");
        var key = options.Get("iso-sha256");
        if (!all && string.IsNullOrWhiteSpace(key))
        {
            throw new UsageException("必须指定 --iso-sha256 <64位hex> 或 --all。");
        }

        if (all && !string.IsNullOrWhiteSpace(key))
        {
            throw new UsageException("--iso-sha256 与 --all 互斥。");
        }

        if (!options.Has("yes"))
        {
            throw new UsageException("清理缓存为破坏性操作，需显式追加 --yes 确认。");
        }

        var cacheRoot = ResolveCacheRoot(options, out _);
        var store = new ImageCacheStore(cacheRoot);
        var result = await store.CleanAsync(all ? null : [key!]).ConfigureAwait(false);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            cacheRoot,
            deleted = result.Deleted,
            blockedReferenced = result.BlockedReferenced,
            missing = result.Missing
        }, PrintOptions));
        return result.BlockedReferenced.Count > 0 ? 2 : 0;
    }

    /// <summary>解析缓存根目录：--cache-root 优先，其次 settings.wimCache.root，最后发布目录下 wimcache。</summary>
    /// <param name="options">命令行选项。</param>
    /// <param name="directoryName">settings 中的目录名（可选）。</param>
    /// <returns>缓存根目录绝对路径。</returns>
    internal static string ResolveCacheRoot(CommandOptions options, out string directoryName)
    {
        var explicitRoot = options.Get("cache-root");
        if (!string.IsNullOrWhiteSpace(explicitRoot) && explicitRoot != "true")
        {
            directoryName = Path.GetFileName(Path.TrimEndingDirectorySeparator(explicitRoot));
            return Path.GetFullPath(explicitRoot);
        }

        var paths = DesktopOpsPaths.CreateDefault();
        var settings = new JsonSettingsStore(paths.SettingsFilePath).Load();
        if (!string.IsNullOrWhiteSpace(settings.WimCache.Root))
        {
            directoryName = Path.GetFileName(Path.TrimEndingDirectorySeparator(settings.WimCache.Root));
            return Path.GetFullPath(settings.WimCache.Root);
        }

        directoryName = "wimcache";
        return Path.Combine(AppContext.BaseDirectory, directoryName);
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine("未知子命令：" + command);
        PrintUsage();
        return 2;
    }

    private static bool IsHelp(string value) => value is "help" or "--help" or "-h";

    private static void PrintUsage()
    {
        Console.WriteLine("用法：DesktopOps.Cli image <inspect|cache list|cache clean> [选项]");
        Console.WriteLine();
        Console.WriteLine("  inspect     --iso <file> [--cache-root <dir>]");
        Console.WriteLine("  cache list  [--cache-root <dir>]");
        Console.WriteLine("  cache clean --iso-sha256 <64hex> | --all --yes [--cache-root <dir>]");
        Console.WriteLine();
        Console.WriteLine("缓存根目录默认：settings.json 的 wimCache.root，其次发布目录下 wimcache。");
        Console.WriteLine("ISO 只读挂载，无论成功失败都在 finally 中卸载并复查无残留。");
    }
}
