using System.Globalization;
using System.Text;
using System.Text.Json;
using DesktopOps.Core.Execution;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Remote;
using DesktopOps.Infrastructure.Execution;
using DesktopOps.Infrastructure.Logging;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Remote;
using DesktopOps.Infrastructure.Security;

namespace DesktopOps.Cli.Commands;

/// <summary>命令行参数错误。</summary>
internal sealed class UsageException : Exception
{
    public UsageException(string message)
        : base(message)
    {
    }
}

/// <summary>远程验证命令：ping / collect / snapshot / run-plan / cleanup。</summary>
internal static class RemoteCommands
{
    private static readonly JsonSerializerOptions PrintOptions = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions PlanOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>执行 remote 子命令。</summary>
    /// <param name="args">子命令与参数。</param>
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
        var options = ParseOptions(args[1..]);
        return command switch
        {
            "ping" => await ExecuteJsonAsync(options, "preflight", RemoteProbeScripts.Preflight)
                .ConfigureAwait(false),
            "collect" => await ExecuteJsonAsync(options, "fingerprint", RemoteProbeScripts.Fingerprint)
                .ConfigureAwait(false),
            "snapshot" => await SnapshotAsync(options).ConfigureAwait(false),
            "appx" => await AppxInventoryAsync(options).ConfigureAwait(false),
            "run-plan" => await RunPlanAsync(options).ConfigureAwait(false),
            "cleanup" => await CleanupAsync(options).ConfigureAwait(false),
            "debloat" => await DebloatCommands.RunAsync(args[1..]).ConfigureAwait(false),
            "configure" => await P4BConfigureCommands.RunConfigureAsync(args[1..]).ConfigureAwait(false),
            "rollback" => await P4BConfigureCommands.RunRollbackAsync(args[1..]).ConfigureAwait(false),
            _ => UnknownCommand(command)
        };
    }

    private static async Task<int> ExecuteJsonAsync(
        Dictionary<string, string> options,
        string scriptName,
        string script)
    {
        var (executor, sink) = CreateExecutor(options, out _);
        using (sink)
        {
            var result = await executor.RunAsync(new RemoteRequest(scriptName, script))
                .ConfigureAwait(false);
            PrintResult(result);
            return result.Succeeded ? 0 : 1;
        }
    }

    private static async Task<int> SnapshotAsync(Dictionary<string, string> options)
    {
        var outputPath = RequireOption(options, "out");
        var (executor, sink) = CreateExecutor(options, out _);
        using (sink)
        {
            var result = await executor.RunAsync(new RemoteRequest("snapshot", RemoteProbeScripts.Snapshot))
                .ConfigureAwait(false);
            if (!result.Succeeded)
            {
                PrintResult(result);
                return 1;
            }

            var fullPath = Path.GetFullPath(outputPath);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(fullPath, PrettyJson(result.Json), Utf8NoBom)
                .ConfigureAwait(false);
            Console.WriteLine("快照已保存：" + fullPath);
            return 0;
        }
    }

    private static async Task<int> AppxInventoryAsync(Dictionary<string, string> options)
    {
        var outputPath = RequireOption(options, "out");
        var (executor, sink) = CreateExecutor(options, out _);
        using (sink)
        {
            var result = await executor.RunAsync(
                new RemoteRequest("appx-inventory", RemoteProbeScripts.AppxInventory)).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                PrintResult(result);
                return 1;
            }

            var fullPath = Path.GetFullPath(outputPath);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(fullPath, PrettyJson(result.Json), Utf8NoBom)
                .ConfigureAwait(false);
            Console.WriteLine("AppX 清点已保存（只读采集）：" + fullPath);
            return 0;
        }
    }

    private static async Task<int> RunPlanAsync(Dictionary<string, string> options)
    {
        var planPath = RequireOption(options, "plan");
        if (!File.Exists(planPath))
        {
            throw new UsageException("计划文件不存在：" + planPath);
        }

        RemotePlan plan;
        try
        {
            var json = await File.ReadAllTextAsync(planPath).ConfigureAwait(false);
            plan = JsonSerializer.Deserialize<RemotePlan>(json, PlanOptions)
                ?? throw new UsageException("计划文件为空。");
        }
        catch (JsonException ex)
        {
            throw new UsageException("计划 JSON 解析失败：" + ex.Message);
        }

        RemotePlanSteps.Validate(plan);

        if (options.ContainsKey("dry-run"))
        {
            var summary = new
            {
                planId = plan.PlanId,
                dryRun = true,
                steps = plan.Steps
                    .Select(static step => new { step.Id, step.Kind, step.Text, step.Seconds })
                    .ToArray()
            };
            Console.WriteLine(JsonSerializer.Serialize(summary, PrintOptions));
            return 0;
        }

        var settings = ResolveSettings(options);
        var journalPath = options.GetValueOrDefault("journal");
        if (string.IsNullOrWhiteSpace(journalPath))
        {
            journalPath = Path.Combine(
                DesktopOpsPaths.CreateDefault().RootDirectory,
                "state",
                plan.PlanId + ".json");
        }

        var journalFullPath = Path.GetFullPath(journalPath);
        var journalDirectory = Path.GetDirectoryName(journalFullPath)
            ?? throw new UsageException("无法解析 journal 路径目录。");
        var store = new JsonStepJournalStore(journalDirectory, Path.GetFileName(journalFullPath));

        var (executor, sink) = CreateExecutor(options, out var logger);
        using (sink)
        {
            var steps = RemotePlanSteps.CreateSteps(plan, executor);
            var runner = new JournaledExecutionRunner(store, logger);
            var context = new StepContext(Guid.NewGuid(), plan.PlanId, dryRun: false, logger);
            var result = await runner.RunAsync(plan.PlanId, steps, context).ConfigureAwait(false);

            var summary = new
            {
                planId = plan.PlanId,
                succeeded = result.Succeeded,
                skippedSteps = result.SkippedStepIds,
                executedSteps = result.Executed.Count,
                failedStepId = result.FailedStepId,
                journal = journalFullPath,
                target = settings.Host
            };
            Console.WriteLine(JsonSerializer.Serialize(summary, PrintOptions));
            if (!result.Succeeded)
            {
                foreach (var step in result.Executed.Where(static item => !item.IsSuccess))
                {
                    Console.Error.WriteLine($"步骤失败 [{step.StepId}]：{step.Message}");
                }
            }

            return result.Succeeded ? 0 : 1;
        }
    }

    private static async Task<int> CleanupAsync(Dictionary<string, string> options)
    {
        var runId = RequireOption(options, "run-id");
        var script = RemoteProbeScripts.BuildCleanup(runId);
        return await ExecuteJsonAsync(options, "cleanup:" + runId, script).ConfigureAwait(false);
    }

    private static (WinRmRemoteExecutor Executor, IDisposable Sink) CreateExecutor(
        Dictionary<string, string> options,
        out IStructuredLogger logger)
    {
        var settings = ResolveSettings(options);
        var paths = DesktopOpsPaths.CreateDefault();
        var logFile = Path.Combine(
            paths.LogDirectory,
            "cli-" + DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".jsonl");
        var sink = new JsonLineFileLogSink(logFile);
        logger = new StructuredLogger([sink]);
        var store = new DpapiFileCredentialStore(Path.Combine(paths.RootDirectory, "credentials"));
        var executor = new WinRmRemoteExecutor(
            new ProcessRunner(logger),
            new RemoteTarget(settings.Host, settings.Port),
            store,
            settings.CredentialName,
            logger);
        return (executor, sink);
    }

    private static RemoteTargetSettings ResolveSettings(Dictionary<string, string> options)
    {
        var host = options.GetValueOrDefault("target")
            ?? Environment.GetEnvironmentVariable("DESKTOPOPS_VM_HOST");
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new UsageException("必须显式指定 --target <host>（或设置环境变量 DESKTOPOPS_VM_HOST）。");
        }

        var port = 5985;
        if (options.TryGetValue("port", out var portText))
        {
            if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port))
            {
                throw new UsageException("--port 必须是 1-65535 的整数。");
            }
        }

        var credential = options.GetValueOrDefault("credential")
            ?? Environment.GetEnvironmentVariable("DESKTOPOPS_VM_CREDENTIAL")
            ?? "vm";
        return new RemoteTargetSettings(host.Trim(), port, credential.Trim());
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (!argument.StartsWith("--", StringComparison.Ordinal) || argument.Length <= 2)
            {
                throw new UsageException("未知参数：" + argument);
            }

            var key = argument[2..];
            if (index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                map[key] = args[++index];
            }
            else
            {
                map[key] = "true";
            }
        }

        return map;
    }

    private static string RequireOption(Dictionary<string, string> options, string key)
        => options.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) && value != "true"
            ? value
            : throw new UsageException("缺少必填参数 --" + key + "。");

    private static void PrintResult(RemoteResult result)
    {
        if (result.Succeeded)
        {
            Console.WriteLine(PrettyJson(result.Json));
            return;
        }

        Console.Error.WriteLine(
            $"远程执行失败（退出码 {result.ExitCode.ToString(CultureInfo.InvariantCulture)}，尝试 {result.Attempts.ToString(CultureInfo.InvariantCulture)} 次）：");
        Console.Error.WriteLine(result.Message ?? result.StandardError);
        if (!string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            Console.Error.WriteLine("--- stdout ---");
            Console.Error.WriteLine(result.StandardOutput);
        }
    }

    private static string PrettyJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "null")
        {
            return "null";
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(document.RootElement, PrintOptions);
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine("未知子命令：" + command);
        PrintUsage();
        return 2;
    }

    private static bool IsHelp(string value)
        => value is "help" or "--help" or "-h";

    private static void PrintUsage()
    {
        Console.WriteLine("用法：DesktopOps.Cli remote <ping|collect|snapshot|appx|run-plan|cleanup|debloat|configure|rollback> [选项]");
        Console.WriteLine();
        Console.WriteLine("  ping      --target <host> [--port 5985] [--credential vm]");
        Console.WriteLine("  collect   --target <host> [--port] [--credential]");
        Console.WriteLine("  snapshot  --target <host> --out <file> [--port] [--credential]");
        Console.WriteLine("  appx      --target <host> --out <file> [--port] [--credential]   只读清点已安装与预置 AppX");
        Console.WriteLine("  run-plan  --target <host> --plan <file> [--journal <file>] [--dry-run] [--port] [--credential]");
        Console.WriteLine("  cleanup   --target <host> --run-id <id> [--port] [--credential]");
        Console.WriteLine("  debloat   --target <host> --dry-run | --allow-mutations [--only appx|optimize|defender] [--out <dir>]");
        Console.WriteLine("  configure --target <host> --dry-run | --allow-mutations [--profile baseline|full] [--approve <id>]*");
        Console.WriteLine("  rollback  --target <host> --dry-run | --allow-mutations");
        Console.WriteLine();
        Console.WriteLine("目标解析顺序：--target 参数，其次环境变量 DESKTOPOPS_VM_HOST；不存在任何默认目标。");
        Console.WriteLine("凭据：DPAPI 加密文件；先运行 scripts\\vm-credential.ps1 -Name <name> 完成登记。");
    }

    private sealed record RemoteTargetSettings(string Host, int Port, string CredentialName);
}
