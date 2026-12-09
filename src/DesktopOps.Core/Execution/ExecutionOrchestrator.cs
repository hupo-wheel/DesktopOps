using DesktopOps.Core.Logging;

namespace DesktopOps.Core.Execution;

/// <summary>顺序执行步骤的默认编排器。</summary>
public sealed class ExecutionOrchestrator : IExecutionOrchestrator
{
    private readonly IStep[] _steps;
    private readonly IStructuredLogger _logger;
    private readonly ExecutionOptions _options;

    /// <summary>创建编排器。</summary>
    /// <param name="steps">按执行顺序排列的步骤。</param>
    /// <param name="logger">结构化日志器。</param>
    /// <param name="options">编排选项（可选）。</param>
    public ExecutionOrchestrator(
        IEnumerable<IStep> steps,
        IStructuredLogger logger,
        ExecutionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(logger);

        _steps = steps.ToArray();
        if (_steps.Any(static step => string.IsNullOrWhiteSpace(step.Id)))
        {
            throw new ArgumentException("步骤 Id 不能为空。", nameof(steps));
        }

        var duplicate = _steps.GroupBy(static step => step.Id, StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException($"步骤 Id 重复：{duplicate.Key}", nameof(steps));
        }

        _logger = logger;
        _options = options ?? new ExecutionOptions();
    }

    /// <inheritdoc />
    public async Task<RunResult> RunAsync(
        ExecutionRequest request,
        IProgress<RunProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ArgumentException("运行名称不能为空。", nameof(request));
        }

        var runId = Guid.NewGuid();
        var startedAt = DateTimeOffset.UtcNow;
        var stateMachine = new ExecutionStateMachine();
        var executed = new List<ExecutedStep>(_steps.Length);
        var context = new StepContext(runId, request.Name, request.DryRun, _logger, request.Data);

        stateMachine.TransitionTo(ExecutionState.Running);
        progress?.Report(new RunProgress(runId, ExecutionState.Running, 0, _steps.Length, Message: "开始执行"));
        await LogAsync(LogLevel.Information, "run.started", null, new Dictionary<string, object?>
        {
            ["runId"] = runId,
            ["runName"] = request.Name,
            ["dryRun"] = request.DryRun,
            ["totalSteps"] = _steps.Length
        }).ConfigureAwait(false);

        var hasFailure = false;

        try
        {
            for (var index = 0; index < _steps.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var step = _steps[index];
                var stepStartedAt = DateTimeOffset.UtcNow;

                progress?.Report(new RunProgress(
                    runId,
                    ExecutionState.Running,
                    index,
                    _steps.Length,
                    step.Id,
                    0,
                    "开始"));
                await LogAsync(LogLevel.Information, "step.started", step.Id, new Dictionary<string, object?>
                {
                    ["stepName"] = step.DisplayName,
                    ["dryRun"] = request.DryRun
                }).ConfigureAwait(false);

                var stepProgress = new DelegateProgress<StepProgress>(value =>
                    progress?.Report(new RunProgress(
                        runId,
                        ExecutionState.Running,
                        index,
                        _steps.Length,
                        step.Id,
                        value.Percent,
                        value.Message)));

                StepResult result;
                try
                {
                    var returned = await step.ExecuteAsync(context, stepProgress, cancellationToken).ConfigureAwait(false);
                    result = returned is null
                        ? StepResult.Failure(step.Id, "步骤返回了空结果。")
                        : string.Equals(returned.StepId, step.Id, StringComparison.Ordinal)
                            ? returned
                            : StepResult.Failure(step.Id, $"步骤返回了不匹配的结果 Id：'{returned.StepId}'。");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    var cancelledAt = DateTimeOffset.UtcNow;
                    executed.Add(new ExecutedStep(
                        step,
                        StepResult.Cancel(step.Id, "执行已取消。"),
                        stepStartedAt,
                        cancelledAt));
                    await LogAsync(LogLevel.Warning, "step.cancelled", step.Id).ConfigureAwait(false);
                    progress?.Report(new RunProgress(
                        runId,
                        ExecutionState.Cancelled,
                        executed.Count,
                        _steps.Length,
                        step.Id,
                        100,
                        "已取消"));
                    stateMachine.TransitionTo(ExecutionState.Cancelled);
                    return await CompleteAsync(runId, request, ExecutionState.Cancelled, executed, startedAt, progress)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    result = StepResult.Failure(step.Id, ex.Message, ex);
                }

                var stepCompletedAt = DateTimeOffset.UtcNow;
                var executedStep = new ExecutedStep(step, result, stepStartedAt, stepCompletedAt);
                executed.Add(executedStep);

                var level = result.Status switch
                {
                    StepStatus.Failed => LogLevel.Error,
                    StepStatus.Cancelled => LogLevel.Warning,
                    _ => LogLevel.Information
                };
                await LogAsync(level, "step.completed", step.Id, new Dictionary<string, object?>
                {
                    ["status"] = result.Status.ToString(),
                    ["durationMs"] = executedStep.Duration.TotalMilliseconds,
                    ["message"] = result.Message
                }, result.Exception?.ToString()).ConfigureAwait(false);

                progress?.Report(new RunProgress(
                    runId,
                    ExecutionState.Running,
                    index + 1,
                    _steps.Length,
                    step.Id,
                    100,
                    result.Message));

                if (result.Status == StepStatus.Cancelled)
                {
                    stateMachine.TransitionTo(ExecutionState.Cancelled);
                    return await CompleteAsync(runId, request, ExecutionState.Cancelled, executed, startedAt, progress)
                        .ConfigureAwait(false);
                }

                if (result.Status == StepStatus.Failed)
                {
                    hasFailure = true;
                    if (_options.StopOnFailure)
                    {
                        break;
                    }
                }
            }

            var finalState = hasFailure ? ExecutionState.Failed : ExecutionState.Completed;
            stateMachine.TransitionTo(finalState);
            return await CompleteAsync(runId, request, finalState, executed, startedAt, progress)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (stateMachine.State == ExecutionState.Running)
            {
                stateMachine.TransitionTo(ExecutionState.Cancelled);
            }

            return await CompleteAsync(runId, request, stateMachine.State, executed, startedAt, progress)
                .ConfigureAwait(false);
        }
#pragma warning disable CA1031 // 编排器必须把未预期异常转换为可审计的失败结果
        catch (Exception ex)
        {
            await LogAsync(LogLevel.Critical, "run.unhandled", null, null, ex.ToString()).ConfigureAwait(false);
            if (stateMachine.State == ExecutionState.Running)
            {
                stateMachine.TransitionTo(ExecutionState.Failed);
            }

            return await CompleteAsync(runId, request, stateMachine.State, executed, startedAt, progress)
                .ConfigureAwait(false);
        }
#pragma warning restore CA1031
    }

    private async Task<RunResult> CompleteAsync(
        Guid runId,
        ExecutionRequest request,
        ExecutionState state,
        List<ExecutedStep> executed,
        DateTimeOffset startedAt,
        IProgress<RunProgress>? progress)
    {
        var completedAt = DateTimeOffset.UtcNow;
        var failedCount = executed.Count(static item => item.Result.Status == StepStatus.Failed);

        progress?.Report(new RunProgress(
            runId,
            state,
            executed.Count,
            _steps.Length,
            Message: $"运行结束：{state}"));

        await LogAsync(
            state == ExecutionState.Completed ? LogLevel.Information : LogLevel.Warning,
            "run.completed",
            null,
            new Dictionary<string, object?>
            {
                ["state"] = state.ToString(),
                ["completedSteps"] = executed.Count,
                ["failedSteps"] = failedCount,
                ["durationMs"] = (completedAt - startedAt).TotalMilliseconds
            }).ConfigureAwait(false);

        return new RunResult(
            runId,
            request.Name,
            request.DryRun,
            state,
            executed.ToArray(),
            startedAt,
            completedAt);
    }

    private Task LogAsync(
        LogLevel level,
        string message,
        string? stepId,
        IReadOnlyDictionary<string, object?>? properties = null,
        string? exception = null)
        => _logger.LogAsync(
            LogEntry.Create(level, message, stepId, properties, exception),
            CancellationToken.None);
}
