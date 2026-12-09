using System.Globalization;
using System.Text;
using System.Text.Json;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Remote;
using DesktopOps.Infrastructure.Debloat;
using DesktopOps.Infrastructure.Logging;
using DesktopOps.Infrastructure.Manifests.Debloat;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Remote;
using DesktopOps.Infrastructure.Security;

namespace DesktopOps.Cli.Commands;

/// <summary>Debloat 命令：remote debloat（AppX 清理 / 系统优化 / Defender 停用）。</summary>
internal static class DebloatCommands
{
    private static readonly JsonSerializerOptions PrintOptions = new() { WriteIndented = true };
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>执行 remote debloat。</summary>
    /// <param name="args">参数。</param>
    /// <returns>退出码。</returns>
    public static async Task<int> RunAsync(string[] args)
    {
        var options = ParseOptions(args);
        if (options.ContainsKey("help"))
        {
            PrintUsage();
            return 0;
        }

        var dryRun = options.ContainsKey("dry-run");
        var allowMutations = options.ContainsKey("allow-mutations");
        if (dryRun && allowMutations)
        {
            throw new UsageException("--dry-run 与 --allow-mutations 互斥，只能二选一。");
        }

        if (!dryRun && !allowMutations)
        {
            throw new UsageException("三重闸门：必须显式指定 --dry-run 或 --allow-mutations。");
        }

        var host = options.GetValueOrDefault("target")
            ?? Environment.GetEnvironmentVariable("DESKTOPOPS_VM_HOST");
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new UsageException("必须显式指定 --target <host>（或设置 DESKTOPOPS_VM_HOST）；禁止默认目标。");
        }

        var port = 5985;
        if (options.TryGetValue("port", out var portText)
            && !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port))
        {
            throw new UsageException("--port 必须是整数。");
        }

        var credential = options.GetValueOrDefault("credential")
            ?? Environment.GetEnvironmentVariable("DESKTOPOPS_VM_CREDENTIAL")
            ?? "vm";
        var manifestRoot = options.GetValueOrDefault("manifest-root") ?? FindManifestRoot();
        var set = DebloatManifestLoader.Load(manifestRoot);

        var only = (options.GetValueOrDefault("only") ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var phases = DebloatScriptBuilder.BuildPhases(set, dryRun).ToList();
        if (only.Length > 0)
        {
            phases = phases.Where(phase => MatchesAny(phase.StepId, only)).ToList();
        }

        if (phases.Count == 0)
        {
            throw new UsageException("过滤后没有可执行阶段（--only 取值 appx|optimize|defender）。");
        }

        var paths = DesktopOpsPaths.CreateDefault();
        var evidenceDirectory = options.GetValueOrDefault("out")
            ?? Path.Combine(
                paths.RootDirectory,
                "artifacts",
                "debloat-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        evidenceDirectory = Path.GetFullPath(evidenceDirectory);
        Directory.CreateDirectory(evidenceDirectory);

        var logFile = Path.Combine(
            paths.LogDirectory,
            "cli-" + DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".jsonl");
        using var sink = new JsonLineFileLogSink(logFile);
        var logger = new StructuredLogger([sink]);
        var credentialStore = new DpapiFileCredentialStore(Path.Combine(paths.RootDirectory, "credentials"));
        var executor = new WinRmRemoteExecutor(
            new ProcessRunner(logger),
            new RemoteTarget(host.Trim(), port),
            credentialStore,
            credential.Trim(),
            logger);

        await File.WriteAllTextAsync(
            Path.Combine(evidenceDirectory, "env.json"),
            JsonSerializer.Serialize(
                new
                {
                    command = "remote debloat",
                    dryRun,
                    target = new { host = host.Trim(), port },
                    manifestRoot,
                    phases = phases.Select(static phase => phase.StepId).ToArray(),
                    machine = Environment.MachineName,
                    user = Environment.UserName,
                    os = Environment.OSVersion.ToString(),
                    capturedAt = DateTimeOffset.UtcNow
                },
                PrintOptions),
            Utf8NoBom).ConfigureAwait(false);

        var results = new List<object>();
        string? failedStepId = null;
        foreach (var phase in phases)
        {
            var result = await executor.RunAsync(
                new RemoteRequest(phase.StepId, phase.Script, TimeoutFor(phase.StepId))).ConfigureAwait(false);
            var verified = TryReadVerified(result.Json);
            var phaseSucceeded = result.Succeeded && verified != false;
            var evidencePath = Path.Combine(evidenceDirectory, phase.StepId + ".json");
            await File.WriteAllTextAsync(
                evidencePath,
                result.Succeeded
                    ? PrettyJson(result.Json)
                    : JsonSerializer.Serialize(
                        new
                        {
                            succeeded = false,
                            exitCode = result.ExitCode,
                            attempts = result.Attempts,
                            message = result.Message,
                            stdout = result.StandardOutput,
                            stderr = result.StandardError
                        },
                        PrintOptions),
                Utf8NoBom).ConfigureAwait(false);

            results.Add(new
            {
                stepId = phase.StepId,
                succeeded = result.Succeeded,
                verified,
                exitCode = result.ExitCode,
                attempts = result.Attempts,
                durationSeconds = Math.Round(result.Duration.TotalSeconds, 1),
                evidence = evidencePath
            });

            if (!phaseSucceeded)
            {
                failedStepId = phase.StepId;
                Console.Error.WriteLine(
                    $"阶段失败 [{phase.StepId}]：{result.Message ?? (result.Succeeded ? "读回验证未通过" : "远程执行失败")}");
                break;
            }

            Console.WriteLine(
                $"阶段完成 [{phase.StepId}]：{(result.Succeeded ? "已返回结果" : "失败")}，"
                + $"{result.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} 秒；证据 {evidencePath}");
        }

        var summary = new
        {
            command = "remote debloat",
            dryRun,
            target = host.Trim(),
            evidence = evidenceDirectory,
            phases = results,
            succeeded = failedStepId is null,
            failedStepId
        };
        Console.WriteLine(JsonSerializer.Serialize(summary, PrintOptions));
        if (failedStepId is not null)
        {
            Console.Error.WriteLine("守门链已停止：修复后重跑（已完成阶段可单独用 --only 重验）。");
        }

        return failedStepId is null ? 0 : 1;
    }

    private static TimeSpan TimeoutFor(string stepId)
    {
        if (stepId.StartsWith("debloat-appx-", StringComparison.Ordinal))
        {
            return TimeSpan.FromMinutes(10);
        }

        return stepId == "debloat-optimize" ? TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(6);
    }

    private static bool? TryReadVerified(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "null")
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("verified", out var verified)
                && verified.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return verified.GetBoolean();
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool MatchesAny(string stepId, IReadOnlyList<string> filters)
    {
        foreach (var filter in filters)
        {
            var normalized = filter.StartsWith("debloat-", StringComparison.OrdinalIgnoreCase)
                ? filter
                : "debloat-" + filter;
            if (stepId.Equals(normalized, StringComparison.OrdinalIgnoreCase)
                || stepId.StartsWith(normalized + "-", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string FindManifestRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, "manifests", "debloat");
                if (File.Exists(Path.Combine(candidate, "appx-selection.yaml")))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        throw new UsageException("未找到 manifests/debloat；请用 --manifest-root 指定清单目录。");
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

    /// <summary>打印用法。</summary>
    public static void PrintUsage()
    {
        Console.WriteLine("用法：DesktopOps.Cli remote debloat [选项]");
        Console.WriteLine();
        Console.WriteLine("  --target <host>       目标主机（必填；或用 DESKTOPOPS_VM_HOST）");
        Console.WriteLine("  --port <n>            WinRM 端口（默认 5985）");
        Console.WriteLine("  --credential <name>   DPAPI 凭据名（默认 vm）");
        Console.WriteLine("  --manifest-root <dir> 清单目录（默认向上查找 manifests/debloat）");
        Console.WriteLine("  --dry-run             演练：只读清点与变更预览，不写入目标机");
        Console.WriteLine("  --allow-mutations     真实执行（与 --dry-run 二选一，必需其一）");
        Console.WriteLine("  --only <list>         按逗号过滤阶段：appx|optimize|defender（支持前缀）");
        Console.WriteLine("  --out <dir>           证据目录（默认 artifacts/debloat-<时间>）");
        Console.WriteLine();
        Console.WriteLine("阶段：debloat-appx-NN（AppX 卸载）→ debloat-optimize（注册表/任务）→ debloat-defender（策略/服务）。");
        Console.WriteLine("真实执行会关闭 Microsoft Defender（策略写死停用，不删文件）；重启后生效。");
    }
}
