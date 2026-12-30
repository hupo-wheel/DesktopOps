using System.Text;
using DesktopOps.Cli.Commands;

namespace DesktopOps.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
        }
        catch (PlatformNotSupportedException)
        {
        }

        return await RunAsync(args).ConfigureAwait(false);
    }

    /// <summary>执行命令分发与异常到退出码映射（测试直接调用，不修改控制台编码）。</summary>
    /// <param name="args">命令行参数。</param>
    /// <returns>退出码。</returns>
    internal static async Task<int> RunAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length == 0)
        {
            PrintUsage();
            return 2;
        }

        try
        {
            return args[0].ToLowerInvariant() switch
            {
                "remote" => await RemoteCommands.RunAsync(args[1..]).ConfigureAwait(false),
                "image" => await ImageCommands.RunAsync(args[1..]).ConfigureAwait(false),
                "deploy" => await DeployCommands.RunAsync(args[1..]).ConfigureAwait(false),
                "pe" => await PeCommands.RunAsync(args[1..]).ConfigureAwait(false),
                "pe-guided" => await PeGuidedCommands.RunAsync(args[1..]).ConfigureAwait(false),
                "optimize" => await OptimizeCommands.RunAsync(args[1..]).ConfigureAwait(false),
                "cleanup" => await CleanupCommands.RunAsync(args[1..]).ConfigureAwait(false),
                "tools" => await ToolsCommands.RunAsync(args[1..]).ConfigureAwait(false),
                "drivers" => await DriversCommands.RunAsync(args[1..]).ConfigureAwait(false),
                "help" or "--help" or "-h" => PrintUsage(),
                _ => UnknownCommand(args[0])
            };
        }
        catch (UsageException ex)
        {
            Console.Error.WriteLine("参数错误：" + ex.Message);
            PrintUsage();
            return 2;
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine("执行失败：" + ex.Message);
            return 1;
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine("参数错误：" + ex.Message);
            return 2;
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine("I/O 失败：" + ex.Message);
            return 1;
        }
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine("未知命令：" + command);
        PrintUsage();
        return 2;
    }

    private static int PrintUsage()
    {
        Console.WriteLine("DesktopOps.Cli 0.1.0");
        Console.WriteLine();
        Console.WriteLine("命令：");
        Console.WriteLine("  remote ping      --target <host> [--port 5985] [--credential vm]");
        Console.WriteLine("  remote collect   --target <host> [--port] [--credential]");
        Console.WriteLine("  remote snapshot  --target <host> --out <file> [--port] [--credential]");
        Console.WriteLine("  remote run-plan  --target <host> --plan <file> [--journal <file>] [--dry-run] [--port] [--credential]");
        Console.WriteLine("  remote cleanup   --target <host> --run-id <id> [--port] [--credential]");
        Console.WriteLine("  remote configure --target <host> --dry-run | --allow-mutations [--profile baseline|full]");
        Console.WriteLine("                   [--approve <id>]* [--only <ids>] [--skip <ids>] [--evidence <dir>] [--force]");
        Console.WriteLine("  remote rollback  --target <host> --dry-run | --allow-mutations [--approve <id>]*");
        Console.WriteLine("  image inspect    --iso <file>");
        Console.WriteLine("  image cache list [--cache-root <dir>]");
        Console.WriteLine("  image cache clean --iso-sha256 <64hex> | --all --yes");
        Console.WriteLine("  deploy --plan    --target <host> --iso <file> [--esp <disk>:<part>] [--index <n>] [--mode R]");
        Console.WriteLine("  deploy bcd-authorize --plan <deploy-plan.json> [--out <envelope.txt>]（CNG 签发 BCDSIG-v1 一次性 BCD 授权信封）");
        Console.WriteLine("  pe build         --source <PE.iso> --output <dir> [--payload <dir>] [--manifest-root <dir>] [--allow-mutations]");
        Console.WriteLine("  pe boot register --wim <WIM> [--sdi <BOOT.SDI>] [--staging <dir>] [--description <text>] [--allow-mutations] [--force]");
        Console.WriteLine("  pe boot status");
        Console.WriteLine("  pe boot unregister [--allow-mutations]");
        Console.WriteLine("  pe-guided [--plan <file>] [--staging <dir>] [--auto] [--force]（PE 内向导；钩子入口）");
        Console.WriteLine("  pe-guided prepare --staging <dir> --disk <n> --windows-partition <n> [--esp-partition <n>]");
        Console.WriteLine("                   --capacity-gb <n> --index <n> [--mode manual|auto|probe] ...（主机端写计划）");
        Console.WriteLine("  optimize import-dismpp --data <Data.xml> --out <dismpp-catalog.yaml>");
        Console.WriteLine("  optimize check   --catalog <dismpp-catalog.yaml>");
        Console.WriteLine("  optimize audit   [--root <manifests/optimize>]");
        Console.WriteLine("  cleanup scan     [--catalog <dir>]");
        Console.WriteLine("  cleanup run      --categories <id,id> [--apply --confirm <id,id>] [--catalog <dir>]");
        Console.WriteLine("  tools list       [--catalog <dir>]");
        Console.WriteLine("  tools run        --tool <id> [--apply --confirm] [--catalog <dir>]");
        Console.WriteLine("  drivers probe    [--manifest-root <dir>] [--out <file>]");
        Console.WriteLine("  drivers backup   --out <dir> [--dry-run | --allow-mutations] [--manifest-root <dir>]");
        Console.WriteLine("  drivers prepare  --backup-dir <dir> [--dry-run | --allow-mutations] [--no-windows-update]");
        Console.WriteLine("                   [--out <file>] [--manifest-root <dir>]");
        Console.WriteLine("  drivers wu-search [--manifest-root <dir>]");
        Console.WriteLine("  drivers check-update --backup-dir <dir> [--offline]");
        Console.WriteLine("  drivers fetch --backup-dir <dir> [--allow-vendor-download] [--allow-mutations]");
        Console.WriteLine();
        Console.WriteLine("目标解析顺序：--target 参数，其次环境变量 DESKTOPOPS_VM_HOST；不会使用任何默认目标。");
        Console.WriteLine("凭据：DPAPI 加密文件，先用 scripts\\vm-credential.ps1 -Name <name> 登记。");
        return 0;
    }
}
