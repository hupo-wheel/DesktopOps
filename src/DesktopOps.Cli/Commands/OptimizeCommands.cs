using System.Globalization;
using System.Text;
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
    }
}
