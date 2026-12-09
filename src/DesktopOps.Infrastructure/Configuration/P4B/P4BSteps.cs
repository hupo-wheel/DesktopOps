using DesktopOps.Core.Execution;
using DesktopOps.Core.Remote;

namespace DesktopOps.Infrastructure.Configuration.P4B;

/// <summary>P4-B 远程步骤：脚本由工厂按上下文生成；红线步骤在未批准时跳过。</summary>
public sealed class P4BRemoteStep : IStep
{
    private readonly IRemoteExecutor _executor;
    private readonly Func<StepContext, string?> _scriptFactory;
    private readonly bool _requiresApproval;
    private readonly IReadOnlyCollection<string> _approvals;

    /// <summary>创建步骤。</summary>
    /// <param name="id">步骤标识。</param>
    /// <param name="displayName">显示名。</param>
    /// <param name="description">说明。</param>
    /// <param name="executor">远程执行器。</param>
    /// <param name="scriptFactory">脚本工厂；返回 null 表示清单未启用（跳过）。</param>
    /// <param name="requiresApproval">是否红线步骤（真实执行需显式批准）。</param>
    /// <param name="approvals">已批准步骤标识集合。</param>
    public P4BRemoteStep(
        string id,
        string displayName,
        string? description,
        IRemoteExecutor executor,
        Func<StepContext, string?> scriptFactory,
        bool requiresApproval,
        IReadOnlyCollection<string> approvals)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(executor);
        ArgumentNullException.ThrowIfNull(scriptFactory);
        Id = id;
        DisplayName = displayName;
        Description = description;
        _executor = executor;
        _scriptFactory = scriptFactory;
        _requiresApproval = requiresApproval;
        _approvals = approvals;
    }

    /// <inheritdoc />
    public string Id { get; }

    /// <inheritdoc />
    public string DisplayName { get; }

    /// <inheritdoc />
    public string? Description { get; }

    /// <summary>判断步骤是否已获批准（支持前缀批准，例如 B11 覆盖 B11-secedit-apply）。</summary>
    /// <param name="stepId">步骤标识。</param>
    /// <param name="approvals">批准集合。</param>
    /// <returns>是否已批准。</returns>
    public static bool IsApproved(string stepId, IReadOnlyCollection<string> approvals)
    {
        foreach (var approval in approvals)
        {
            if (stepId.Equals(approval, StringComparison.OrdinalIgnoreCase)
                || stepId.StartsWith(approval + "-", StringComparison.OrdinalIgnoreCase)
                || (approval.EndsWith('-') && stepId.StartsWith(approval, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public async Task<StepResult> ExecuteAsync(
        StepContext context,
        IProgress<StepProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!context.DryRun && _requiresApproval && !IsApproved(Id, _approvals))
        {
            return StepResult.Skip(
                Id,
                "红线步骤未批准：真实执行需 --approve " + Id + " 且清单 approved: true");
        }

        string? script;
        try
        {
            script = _scriptFactory(context);
        }
        catch (Manifests.P4B.P4BManifestException ex)
        {
            return StepResult.Failure(Id, "清单配置不可用：" + ex.Message, ex);
        }

        if (script is null)
        {
            return StepResult.Skip(Id, "清单项未启用或未配置（manifests/p4b 中对应条目未启用/未批准）。");
        }

        var result = await _executor.RunAsync(new RemoteRequest(Id, script), cancellationToken)
            .ConfigureAwait(false);
        var data = new Dictionary<string, object?>
        {
            ["dryRun"] = context.DryRun,
            ["exitCode"] = result.ExitCode,
            ["attempts"] = result.Attempts,
            ["durationMs"] = result.Duration.TotalMilliseconds,
            ["rawJson"] = result.Json,
            ["stdout"] = Truncate(result.StandardOutput, 2000),
            ["stderr"] = Truncate(result.StandardError, 2000),
            ["target"] = _executor.Target.Host + ":" + _executor.Target.Port
        };

        if (!result.Succeeded)
        {
            return StepResult.Failure(
                Id,
                "远程执行失败（目标 " + _executor.Target.Host + ":" + _executor.Target.Port
                    + "，退出码 " + result.ExitCode + "，尝试 " + result.Attempts + " 次）："
                    + (result.Message ?? result.StandardError),
                data: data);
        }

        var output = P4BJson.Parse(result.Json);
        if (output is null)
        {
            return StepResult.Failure(
                Id,
                "远程返回缺少结构化 JSON（脚本输出异常），请检查脚本结尾输出。",
                data: data);
        }

        data["output"] = output;
        if (!context.DryRun && !output.Verified)
        {
            return StepResult.Failure(Id, "回读验证未通过（verified=false），详见报告。", data: data);
        }

        var message = output.Changes.Count + " 项变更，" + output.Skipped.Count + " 项跳过";
        if (context.DryRun)
        {
            message += "（dry-run，未写入）";
        }
        else if (output.RebootRequired)
        {
            message += "，需要重启";
        }

        progress?.Report(new StepProgress(Id, 100, message));
        return StepResult.Success(Id, message, data);
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}

/// <summary>本地步骤（模板生成、报告合成）。</summary>
public sealed class P4BLocalStep : IStep
{
    private readonly Func<StepContext, CancellationToken, Task<StepResult>> _execute;

    /// <summary>创建本地步骤。</summary>
    /// <param name="id">步骤标识。</param>
    /// <param name="displayName">显示名。</param>
    /// <param name="description">说明。</param>
    /// <param name="execute">执行逻辑。</param>
    public P4BLocalStep(
        string id,
        string displayName,
        string? description,
        Func<StepContext, CancellationToken, Task<StepResult>> execute)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(execute);
        Id = id;
        DisplayName = displayName;
        Description = description;
        _execute = execute;
    }

    /// <inheritdoc />
    public string Id { get; }

    /// <inheritdoc />
    public string DisplayName { get; }

    /// <inheritdoc />
    public string? Description { get; }

    /// <inheritdoc />
    public Task<StepResult> ExecuteAsync(
        StepContext context,
        IProgress<StepProgress>? progress,
        CancellationToken cancellationToken)
        => _execute(context, cancellationToken);
}

/// <summary>复核步骤：对本轮日志中已成功的变更步骤重放 dry-run 探针，检查是否仍存在漂移。</summary>
public sealed class P4BVerifyStep : IStep
{
    private readonly IRemoteExecutor _executor;
    private readonly IStepJournalStore _store;
    private readonly string _planId;
    private readonly IReadOnlyList<(string ProbeId, Func<StepContext, string?> Factory)> _probes;

    /// <summary>创建复核步骤。</summary>
    /// <param name="id">步骤标识。</param>
    /// <param name="executor">远程执行器。</param>
    /// <param name="store">步骤日志。</param>
    /// <param name="planId">计划标识。</param>
    /// <param name="probes">探针（步骤标识与 dry-run 脚本工厂）。</param>
    public P4BVerifyStep(
        string id,
        IRemoteExecutor executor,
        IStepJournalStore store,
        string planId,
        IReadOnlyList<(string ProbeId, Func<StepContext, string?> Factory)> probes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(executor);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(planId);
        ArgumentNullException.ThrowIfNull(probes);
        Id = id;
        DisplayName = "配置复核（漂移检查）";
        Description = "对已成功步骤重放 dry-run 探针，确认目标状态与清单一致。";
        _executor = executor;
        _store = store;
        _planId = planId;
        _probes = probes;
    }

    /// <inheritdoc />
    public string Id { get; }

    /// <inheritdoc />
    public string DisplayName { get; }

    /// <inheritdoc />
    public string? Description { get; }

    /// <inheritdoc />
    public async Task<StepResult> ExecuteAsync(
        StepContext context,
        IProgress<StepProgress>? progress,
        CancellationToken cancellationToken)
    {
        var journal = await _store.LoadAsync(_planId, cancellationToken).ConfigureAwait(false);
        var succeeded = new HashSet<string>(StringComparer.Ordinal);
        if (journal is not null)
        {
            foreach (var pair in journal.Steps)
            {
                if (pair.Value.Status == StepStatus.Succeeded)
                {
                    succeeded.Add(pair.Key);
                }
            }
        }

        var drifts = new List<Dictionary<string, object?>>();
        var probed = 0;
        foreach (var (probeId, factory) in _probes)
        {
            if (!succeeded.Contains(probeId))
            {
                continue;
            }

            var script = factory(context);
            if (script is null)
            {
                continue;
            }

            probed++;
            var result = await _executor.RunAsync(new RemoteRequest("verify:" + probeId, script), cancellationToken)
                .ConfigureAwait(false);
            if (!result.Succeeded)
            {
                drifts.Add(new Dictionary<string, object?>
                {
                    ["probe"] = probeId,
                    ["error"] = result.Message ?? result.StandardError
                });
                continue;
            }

            var output = P4BJson.Parse(result.Json);
            if (output is null)
            {
                drifts.Add(new Dictionary<string, object?>
                {
                    ["probe"] = probeId,
                    ["error"] = "无结构化结果"
                });
                continue;
            }

            if (output.WouldChange)
            {
                drifts.Add(new Dictionary<string, object?>
                {
                    ["probe"] = probeId,
                    ["pending"] = output.Changes
                        .Select(static change => change.Target + "：" + change.Current + " → " + change.Desired)
                        .ToArray()
                });
            }
        }

        var data = new Dictionary<string, object?>
        {
            ["probed"] = probed,
            ["driftCount"] = drifts.Count,
            ["drifts"] = drifts
        };

        if (context.DryRun)
        {
            var pending = drifts.Select(static drift => drift["probe"]).ToArray();
            progress?.Report(new StepProgress(Id, 100, "dry-run：待应用变更 " + pending.Length + " 处（演练预期）"));
            return StepResult.Success(
                Id,
                "dry-run：探针确认 " + pending.Length + " 处待应用变更（演练不写入，真实执行后复核），涉及：" + string.Join("，", pending),
                data);
        }

        if (drifts.Count == 0)
        {
            progress?.Report(new StepProgress(Id, 100, "复核通过：" + probed + " 个探针无漂移"));
            return StepResult.Success(Id, "复核通过：" + probed + " 个探针无漂移", data);
        }

        return StepResult.Failure(
            Id,
            "复核发现 " + drifts.Count + " 处漂移（涉及探针："
                + string.Join("，", drifts.Select(static drift => drift["probe"]))
                + "），详见 Data.drifts 与证据。",
            data: data);
    }
}
