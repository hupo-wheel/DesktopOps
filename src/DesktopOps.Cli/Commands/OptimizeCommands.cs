using System.Globalization;
using System.Text;
using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Optimization;

namespace DesktopOps.Cli.Commands;

/// <summary>optimize 命令：import-dismpp（Dism++ 数据转换）与 check（清单校验）。</summary>
internal static class OptimizeCommands
{
    /// <summary>执行 optimize 子命令。</summary>
    /// <param name="args">参数。</param>
    /// <returns>退出码。</returns>
    public static Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return Task.FromResult(2);
        }

        if (IsHelp(args[0]))
        {
            PrintUsage();
            return Task.FromResult(0);
        }

        var command = args[0].ToLowerInvariant();
        var options = CommandOptions.Parse(args[1..]);
        return Task.FromResult(command switch
        {
            "import-dismpp" => ImportDismpp(options),
            "check" => Check(options),
            "audit" => Audit(options),
            _ => UnknownCommand(command)
        });
    }

    private static int ImportDismpp(CommandOptions options)
    {
        var dataPath = Path.GetFullPath(options.Require("data"));
        var outPath = Path.GetFullPath(options.Require("out"));
        if (!File.Exists(dataPath))
        {
            throw new InvalidOperationException("Dism++ Data.xml 不存在：" + dataPath);
        }

        var result = DismppCatalogImporter.ImportFile(dataPath);
        var yaml = OptimizeCatalogYamlWriter.Write(result.Catalog);
        var directory = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // 先落盘再回读校验：校验失败时保留现场，便于按行号查看。
        File.WriteAllText(outPath, yaml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        var verified = OptimizeCatalogLoader.Parse(yaml, Path.GetFileName(outPath));
        var items = verified.AllItems().ToList();
        var optionsCount = items.Sum(item => item.Options.Count);
        var operations = items.Sum(item => item.Operations.Count)
            + items.Sum(item => item.Options.Sum(option => option.Operations.Count));
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"已生成 {outPath}：{verified.Groups.Count} 个分组、{items.Count} 个条目（组合框 {items.Count(i => i.Kind == "combo")} 个、选项 {optionsCount} 个）、{operations} 条操作。"));
        if (result.SkippedOperations.Count > 0)
        {
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"跳过 {result.SkippedOperations.Count} 个不支持的操作："));
            foreach (var skipped in result.SkippedOperations)
            {
                Console.WriteLine("  - " + skipped);
            }
        }

        return 0;
    }

    private static int Check(CommandOptions options)
    {
        var path = Path.GetFullPath(options.Require("catalog"));
        var catalog = OptimizeCatalogLoader.Load(path);
        var items = catalog.AllItems().ToList();
        var operations = items.Sum(item => item.Operations.Count)
            + items.Sum(item => item.Options.Sum(option => option.Operations.Count));
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"清单有效：{catalog.Groups.Count} 个分组、{items.Count} 个条目、{operations} 条操作。"));
        foreach (var group in catalog.Groups)
        {
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  {group.Id} {group.Name}（{group.Items.Count} 项）"));
        }

        return 0;
    }

    private static int Audit(CommandOptions options)
    {
        var manifestRoot = Optional(options, "root")
            ?? CliRuntime.FindRepositoryDirectory(Path.Combine("manifests", "optimize"));
        var catalogs = OptimizeCatalogLoader.LoadDirectory(manifestRoot);
        var overrideRoot = Path.Combine(manifestRoot, "overrides");
        var mergeMap = OptimizeMergeMap.Load(Path.Combine(overrideRoot, "merges.yaml"));
        var defaults = OptimizeDefaultsMap.Load(Path.Combine(overrideRoot, "defaults.yaml"));
        var applicability = OptimizeApplicabilityMap.Load(Path.Combine(overrideRoot, "applicability.yaml"));
        var conflicts = OptimizeConflictMap.Load(Path.Combine(overrideRoot, "conflicts.yaml"));
        mergeMap.ValidateAgainst(catalogs);
        defaults.ValidateAgainst(catalogs);
        applicability.ValidateAgainst(catalogs);
        conflicts.ValidateAgainst(catalogs);

        var systems = new[]
        {
            new ImageOsInfo(6, 1, 7601),
            new ImageOsInfo(6, 2, 9200),
            new ImageOsInfo(6, 3, 9600),
            new ImageOsInfo(10, 0, 19045),
            new ImageOsInfo(10, 0, 22621),
            new ImageOsInfo(10, 0, 26100)
        };
        var failed = false;
        foreach (var os in systems)
        {
            var visible = OptimizeConsistencyAudit.VisibleItems(catalogs, mergeMap, applicability, os);
            var duplicates = OptimizeConsistencyAudit.FindNameDuplicates(catalogs, mergeMap, applicability, os);
            var overlaps = OptimizeConsistencyAudit.FindTargetOverlaps(catalogs, mergeMap, applicability, os)
                .Where(pair => !conflicts.Contains(pair.Left, pair.Right))
                .ToList();
            Console.WriteLine(
                $"{os.FriendlyName} {os.VersionText}：可见 {visible.Count} 项；重名重复 {duplicates.Count}；未登记目标重叠 {overlaps.Count}");
            foreach (var duplicate in duplicates)
            {
                failed = true;
                Console.Error.WriteLine("  重名重复：" + duplicate);
            }

            foreach (var (left, right, target) in overlaps)
            {
                failed = true;
                Console.Error.WriteLine($"  未登记目标重叠：{left} <-> {right} ({target})");
            }
        }

        return failed ? 1 : 0;
    }

    private static string? Optional(CommandOptions options, string key)
    {
        var value = options.Get(key);
        return string.IsNullOrWhiteSpace(value) || value == "true" ? null : value;
    }

    private static bool IsHelp(string argument)
        => argument is "help" or "--help" or "-h";

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine("未知 optimize 子命令：" + command);
        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("用法：");
        Console.WriteLine("  optimize import-dismpp --data <Data.xml> --out <dismpp-catalog.yaml>");
        Console.WriteLine("  optimize check --catalog <清单.yaml>");
        Console.WriteLine("    示例：--catalog manifests/optimize/dismpp-catalog.yaml");
        Console.WriteLine("          --catalog manifests/optimize/xiaoyuer-catalog.yaml");
        Console.WriteLine("  optimize audit [--root <manifests/optimize>]");
        Console.WriteLine("    按 Win7/8/8.1/10/Win11 版本审计可见项重名与未登记目标冲突。");
    }
}
