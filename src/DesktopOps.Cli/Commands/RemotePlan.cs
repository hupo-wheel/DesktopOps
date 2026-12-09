using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopOps.Core.Execution;
using DesktopOps.Core.Remote;
using DesktopOps.Infrastructure.Remote;

namespace DesktopOps.Cli.Commands;

/// <summary>远程计划定义。</summary>
public sealed record RemotePlan(string PlanId, IReadOnlyList<RemotePlanStepSpec> Steps);

/// <summary>远程计划步骤定义。</summary>
public sealed record RemotePlanStepSpec(string Id, string Kind, string? Text, int Seconds);

/// <summary>把计划定义转换为可执行的远程步骤。</summary>
internal static partial class RemotePlanSteps
{
    /// <summary>校验计划（构建脚本但不执行）。</summary>
    /// <param name="plan">计划。</param>
    public static void Validate(RemotePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!PlanIdRegex().IsMatch(plan.PlanId))
        {
            throw new UsageException("planId 只能包含 1-32 位字母或数字。");
        }

        if (plan.Steps.Count == 0)
        {
            throw new UsageException("计划至少需要一个步骤。");
        }

        foreach (var spec in plan.Steps)
        {
            _ = BuildScript(plan.PlanId, spec);
        }
    }

    /// <summary>创建可执行步骤。</summary>
    /// <param name="plan">计划。</param>
    /// <param name="executor">远程执行器。</param>
    /// <returns>步骤列表。</returns>
    public static IReadOnlyList<IStep> CreateSteps(RemotePlan plan, IRemoteExecutor executor)
    {
        ArgumentNullException.ThrowIfNull(executor);
        Validate(plan);
        return plan.Steps
            .Select(spec => (IStep)new RemotePlanStep(spec.Id, BuildScript(plan.PlanId, spec), executor))
            .ToArray();
    }

    private static string BuildScript(string planId, RemotePlanStepSpec spec)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(spec.Id);
        if (!StepIdRegex().IsMatch(spec.Id))
        {
            throw new UsageException($"stepId 非法：'{spec.Id}'（1-32 位字母或数字）。");
        }

        return spec.Kind switch
        {
            "appendMarker" => RemoteProbeScripts.BuildAppendMarker(
                planId,
                spec.Text ?? throw new UsageException($"步骤 '{spec.Id}' 缺少 text。")),
            "sleep" => RemoteProbeScripts.BuildSleep(spec.Seconds),
            "preflight" => RemoteProbeScripts.Preflight,
            _ => throw new UsageException($"步骤 '{spec.Id}' 的 kind 不受支持：'{spec.Kind}'。")
        };
    }

    [GeneratedRegex("^[A-Za-z0-9]{1,32}$")]
    private static partial Regex PlanIdRegex();

    [GeneratedRegex("^[A-Za-z0-9]{1,32}$")]
    private static partial Regex StepIdRegex();
}

/// <summary>执行单个远程脚本的步骤。</summary>
internal sealed class RemotePlanStep : IStep
{
    private readonly IRemoteExecutor _executor;
    private readonly string _script;

    public RemotePlanStep(string id, string script, IRemoteExecutor executor)
    {
        Id = id;
        _script = script;
        _executor = executor;
    }

    public string Id { get; }

    public string DisplayName => "远程步骤 " + Id;

    public string? Description => null;

    public async Task<StepResult> ExecuteAsync(
        StepContext context,
        IProgress<StepProgress>? progress,
        CancellationToken cancellationToken)
    {
        var result = await _executor.RunAsync(
            new RemoteRequest("plan:" + Id, _script),
            cancellationToken).ConfigureAwait(false);
        return result.Succeeded
            ? StepResult.Success(Id, "远程执行成功", new Dictionary<string, object?> { ["json"] = result.Json })
            : StepResult.Failure(Id, result.Message ?? "远程执行失败。");
    }
}
