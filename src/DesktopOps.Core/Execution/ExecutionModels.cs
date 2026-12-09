namespace DesktopOps.Core.Execution;

/// <summary>运行状态。</summary>
public enum ExecutionState
{
    /// <summary>已创建，尚未开始。</summary>
    Created,

    /// <summary>正在执行。</summary>
    Running,

    /// <summary>全部步骤完成且没有失败。</summary>
    Completed,

    /// <summary>存在失败步骤或运行异常。</summary>
    Failed,

    /// <summary>已取消。</summary>
    Cancelled
}

/// <summary>一次执行请求。</summary>
/// <param name="Name">运行名称。</param>
/// <param name="DryRun">是否演练模式。</param>
/// <param name="Data">运行级共享数据（可选）。</param>
public sealed record ExecutionRequest(
    string Name,
    bool DryRun = false,
    IReadOnlyDictionary<string, object?>? Data = null);

/// <summary>编排行为选项。</summary>
/// <param name="StopOnFailure">步骤失败后是否停止后续步骤。</param>
public sealed record ExecutionOptions(bool StopOnFailure = true);

/// <summary>已执行步骤及其时间信息。</summary>
/// <param name="Step">步骤。</param>
/// <param name="Result">步骤结果。</param>
/// <param name="StartedAt">开始时间。</param>
/// <param name="CompletedAt">完成时间。</param>
public sealed record ExecutedStep(
    IStep Step,
    StepResult Result,
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt)
{
    /// <summary>步骤耗时。</summary>
    public TimeSpan Duration => CompletedAt - StartedAt;
}

/// <summary>一次运行的最终结果。</summary>
/// <param name="RunId">运行标识。</param>
/// <param name="Name">运行名称。</param>
/// <param name="DryRun">是否演练模式。</param>
/// <param name="State">最终状态。</param>
/// <param name="Steps">已执行步骤。</param>
/// <param name="StartedAt">开始时间。</param>
/// <param name="CompletedAt">结束时间。</param>
public sealed record RunResult(
    Guid RunId,
    string Name,
    bool DryRun,
    ExecutionState State,
    IReadOnlyList<ExecutedStep> Steps,
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt)
{
    /// <summary>运行耗时。</summary>
    public TimeSpan Duration => CompletedAt - StartedAt;

    /// <summary>运行是否成功完成。</summary>
    public bool Succeeded => State == ExecutionState.Completed;
}

/// <summary>运行进度快照。</summary>
/// <param name="RunId">运行标识。</param>
/// <param name="State">当前运行状态。</param>
/// <param name="CompletedSteps">已完成步骤数。</param>
/// <param name="TotalSteps">步骤总数。</param>
/// <param name="CurrentStepId">当前步骤标识（可选）。</param>
/// <param name="CurrentStepPercent">当前步骤百分比（可选）。</param>
/// <param name="Message">进度说明（可选）。</param>
public sealed record RunProgress(
    Guid RunId,
    ExecutionState State,
    int CompletedSteps,
    int TotalSteps,
    string? CurrentStepId = null,
    double? CurrentStepPercent = null,
    string? Message = null);
