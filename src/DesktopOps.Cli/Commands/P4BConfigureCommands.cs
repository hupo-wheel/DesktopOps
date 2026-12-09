using System.Globalization;
using System.Text;
using System.Text.Json;
using DesktopOps.Core.Execution;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Remote;
using DesktopOps.Infrastructure.Configuration.P4B;
using DesktopOps.Infrastructure.Execution;
using DesktopOps.Infrastructure.Logging;
using DesktopOps.Infrastructure.Manifests.P4B;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Remote;
using DesktopOps.Infrastructure.Security;

namespace DesktopOps.Cli.Commands;

/// <summary>P4-B 命令：remote configure（应用配置）与 remote rollback（回滚）。</summary>
internal static class P4BConfigureCommands
{
    private static readonly JsonSerializerOptions PrintOptions = new() { WriteIndented = true };
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static readonly string[] MultiKeys = ["approve", "only", "skip"];

    /// <summary>执行 remote configure。</summary>
    /// <param name="args">参数。</param>
    /// <returns>退出码。</returns>
    public static Task<int> RunConfigureAsync(string[] args) => RunAsync(args, rollback: false);

    /// <summary>执行 remote rollback。</summary>
    /// <param name="args">参数。</param>
    /// <returns>退出码。</returns>
    public static Task<int> RunRollbackAsync(string[] args) => RunAsync(args, rollback: true);

    private static async Task<int> RunAsync(string[] args, bool rollback)
    {
        var options = ParseOptions(args);
        if (options.Flags.Contains("help"))
        {
            PrintUsage();
            return 0;
        }

        var dryRun = options.Flags.Contains("dry-run");
        var allowMutations = options.Flags.Contains("allow-mutations");
        if (dryRun && allowMutations)
        {
            throw new UsageException("--dry-run 与 --allow-mutations 互斥，只能二选一。");
        }

        if (!dryRun && !allowMutations)
        {
            throw new UsageException("三重闸门：必须显式指定 --dry-run 或 --allow-mutations。");
        }

        var host = options.Single("target")
            ?? Environment.GetEnvironmentVariable("DESKTOPOPS_VM_HOST");
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new UsageException("必须显式指定 --target <host>（或设置环境变量 DESKTOPOPS_VM_HOST）；禁止默认目标。");
        }

        var port = 5985;
        if (options.Single("port") is { } portText
            && !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port))
        {
            throw new UsageException("--port 必须是整数。");
        }

        var credential = options.Single("credential")
            ?? Environment.GetEnvironmentVariable("DESKTOPOPS_VM_CREDENTIAL")
            ?? "vm";

        var manifestRoot = options.Single("manifest-root") ?? FindManifestRoot();
        var set = P4BManifestLoader.Load(manifestRoot);
        var profileId = rollback
            ? "rollback"
            : options.Single("profile") ?? "baseline";
        var approvedItems = options.Multi("approve");
        IReadOnlyCollection<string> approvals = approvedItems.Count > 0
            ? approvedItems
            : Array.Empty<string>();

        var paths = DesktopOpsPaths.CreateDefault();
        var evidenceDirectory = options.Single("evidence")
            ?? Path.Combine(
                paths.RootDirectory,
                "artifacts",
                "p4b-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        evidenceDirectory = Path.GetFullPath(evidenceDirectory);
        Directory.CreateDirectory(evidenceDirectory);

        var planId = BuildPlanId(profileId, host);
        if (dryRun)
        {
            planId = planId.Length <= 57 ? planId + "-dryrun" : planId[..57] + "-dryrun";
        }
        var journalFile = planId + ".json";
        var journalDirectory = options.Single("journal-dir")
            ?? Path.Combine(paths.RootDirectory, "state");
        var store = new JsonStepJournalStore(journalDirectory, journalFile);
        if (options.Flags.Contains("force"))
        {
            await store.ClearAsync(planId).ConfigureAwait(false);
        }

        var logFile = Path.Combine(
            paths.LogDirectory,
            "cli-" + DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".jsonl");
        using var sink = new JsonLineFileLogSink(logFile);
        var logger = new StructuredLogger([sink]);
        var credentialStore = new DpapiFileCredentialStore(Path.Combine(paths.RootDirectory, "credentials"));
        var inner = new WinRmRemoteExecutor(
            new ProcessRunner(logger),
            new RemoteTarget(host.Trim(), port),
            credentialStore,
            credential.Trim(),
            logger);
        var executor = new EvidenceRemoteExecutor(inner, evidenceDirectory);

        var steps = P4BPlanFactory.Create(set, profileId, executor, store, planId, approvals);
        var only = options.Multi("only");
        var skip = options.Multi("skip");
        if (only.Count > 0)
        {
            steps = steps.Where(step => MatchesAny(step.Id, only)).ToArray();
        }

        if (skip.Count > 0)
        {
            steps = steps.Where(step => !MatchesAny(step.Id, skip)).ToArray();
        }

        if (steps.Count == 0)
        {
            throw new UsageException("过滤后没有可执行步骤（检查 --only/--skip）。");
        }

        var runName = (rollback ? "p4b-rollback-" : "p4b-") + profileId;
        var context = new StepContext(
            Guid.NewGuid(),
            runName,
            dryRun,
            logger,
            new Dictionary<string, object?>
            {
                ["evidenceDir"] = evidenceDirectory,
                ["journalPath"] = store.GetJournalPath(planId),
                ["profileId"] = profileId,
                ["target"] = host.Trim(),
                ["templateDir"] = Path.Combine(paths.RootDirectory, "templates")
            });

        await File.WriteAllTextAsync(
            Path.Combine(evidenceDirectory, "env.json"),
            JsonSerializer.Serialize(
                new
                {
                    command = rollback ? "remote rollback" : "remote configure",
                    profile = profileId,
                    dryRun,
                    target = new { host = host.Trim(), port },
                    manifestRoot,
                    approvals,
                    machine = Environment.MachineName,
                    user = Environment.UserName,
                    os = Environment.OSVersion.ToString(),
                    capturedAt = DateTimeOffset.UtcNow
                },
                PrintOptions),
            Utf8NoBom).ConfigureAwait(false);

        var runner = new JournaledExecutionRunner(store, logger);
        var result = await runner.RunAsync(planId, steps, context).ConfigureAwait(false);

        var reportJson = Path.Combine(evidenceDirectory, "report.json");
        var summary = new
        {
            planId,
            profile = profileId,
            dryRun,
            target = host.Trim(),
            evidence = evidenceDirectory,
            journal = store.GetJournalPath(planId),
            report = File.Exists(reportJson) ? reportJson : null,
            approvals,
            succeeded = result.Succeeded,
            executedSteps = result.Executed.Count,
            skippedByJournal = result.SkippedStepIds,
            failedStepId = result.FailedStepId
        };
        Console.WriteLine(JsonSerializer.Serialize(summary, PrintOptions));

        if (!result.Succeeded)
        {
            foreach (var step in result.Executed.Where(static item => !item.IsSuccess))
            {
                Console.Error.WriteLine($"步骤失败 [{step.StepId}]：{step.Message}");
            }

            if (!dryRun)
            {
                Console.Error.WriteLine("提示：断点信息已写入 journal；修复后可直接重跑（已完成步骤自动跳过），或用 --force 重来。");
            }
        }

        return result.Succeeded ? 0 : 1;
    }

    private static bool MatchesAny(string stepId, IReadOnlyList<string> filters)
    {
        foreach (var filter in filters)
        {
            if (stepId.Equals(filter, StringComparison.OrdinalIgnoreCase)
                || stepId.StartsWith(filter + "-", StringComparison.OrdinalIgnoreCase)
                || (filter.EndsWith('-') && stepId.StartsWith(filter, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private static string BuildPlanId(string profileId, string host)
    {
        var hostPart = new string(host.Trim()
            .Select(static ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '-')
            .ToArray());
        var planId = "p4b-" + profileId + "-" + hostPart;
        return planId.Length <= 64 ? planId : planId[..64];
    }

    private static string FindManifestRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, "manifests", "p4b");
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        throw new UsageException("未找到 manifests/p4b；请用 --manifest-root 指定清单目录。");
    }

    private sealed class Options
    {
        public Dictionary<string, string> Singles { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, List<string>> Multis { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> Flags { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? Single(string key) => Singles.GetValueOrDefault(key);

        public List<string> Multi(string key)
            => Multis.TryGetValue(key, out var values) ? values : [];

        public bool Has(string key) => Singles.ContainsKey(key) || Flags.Contains(key);
    }

    private static Options ParseOptions(string[] args)
    {
        var options = new Options();
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (!argument.StartsWith("--", StringComparison.Ordinal) || argument.Length <= 2)
            {
                throw new UsageException("未知参数：" + argument);
            }

            var key = argument[2..];
            var isMulti = MultiKeys.Contains(key, StringComparer.OrdinalIgnoreCase);
            if (index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                var value = args[++index];
                if (isMulti)
                {
                    if (!options.Multis.TryGetValue(key, out var list))
                    {
                        list = [];
                        options.Multis[key] = list;
                    }

                    foreach (var item in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        list.Add(item);
                    }
                }
                else
                {
                    options.Singles[key] = value;
                }
            }
            else
            {
                options.Flags.Add(key);
            }
        }

        return options;
    }

    /// <summary>打印用法。</summary>
    public static void PrintUsage()
    {
        Console.WriteLine("用法：DesktopOps.Cli remote configure [选项]");
        Console.WriteLine("      DesktopOps.Cli remote rollback  [选项]");
        Console.WriteLine();
        Console.WriteLine("  --target <host>            目标主机（必填；或用 DESKTOPOPS_VM_HOST）");
        Console.WriteLine("  --port <n>                 WinRM 端口（默认 5985）");
        Console.WriteLine("  --credential <name>        DPAPI 凭据名（默认 vm）");
        Console.WriteLine("  --profile <baseline|full>  配置（默认 baseline；rollback 固定 rollback）");
        Console.WriteLine("  --manifest-root <dir>      清单目录（默认向上查找 manifests/p4b）");
        Console.WriteLine("  --dry-run                  演练：只输出计划，不写入目标机");
        Console.WriteLine("  --allow-mutations          真实执行（与 --dry-run 二选一，必需其一）");
        Console.WriteLine("  --approve <id>             批准红线步骤，可多次（支持前缀，如 B11 或 B80）");
        Console.WriteLine("  --only <ids> / --skip <ids> 按逗号过滤步骤（支持前缀）");
        Console.WriteLine("  --evidence <dir>           证据目录（默认 state 同级 artifacts/p4b-<时间>）");
        Console.WriteLine("  --journal-dir <dir>        步骤日志目录（默认 state）");
        Console.WriteLine("  --force                    清除该计划日志（放弃断点续跑）");
        Console.WriteLine();
        Console.WriteLine("断点续跑：默认复用 journal，同 profile+target 已成功步骤自动跳过。");
        Console.WriteLine("红线步骤（B11/B71/B72/B80/B85/B86/B89）真实执行需 --approve 且清单 approved。");
    }
}
