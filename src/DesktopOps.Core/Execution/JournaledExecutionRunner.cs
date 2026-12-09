using DesktopOps.Core.Logging;

namespace DesktopOps.Core.Execution;

/// <summary>断点续跑执行结果。</summary>
/// <param name="Succeeded">是否全部步骤成功（含历史已完成步骤）。</param>
/// <param name="Executed">本次实际执行（或尝试执行）的步骤结果。</param>
/// <param name="SkippedStepIds">因日志记录为已完成而跳过的步骤。</param>
/// <param name="FailedStepId">失败或被取消的步骤标识（成功时为 null）。</param>
public sealed record JournaledRunResult(
    bool Succeeded,
    IReadOnlyList<StepResult> Executed,
    IReadOnlyList<string> SkippedStepIds,
    string? FailedStepId);

/// <summary>带步骤日志的顺序执行器：已成功步骤在重跑时跳过，实现断点续跑。</summary>
public sealed class JournaledExecutionRunner
{
    private readonly IStepJournalStore _store;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建执行器。</summary>
    /// <param name="store">步骤日志存储。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public JournaledExecutionRunner(IStepJournalStore store, IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _logger = logger;
    }

    /// <summary>执行计划；已成功步骤跳过，失败即停并保留日志供续跑。</summary>
    /// <param name="planId">计划标识。</param>
    /// <param name="steps">按顺序排列的步骤。</param>
    /// <param name="context">步骤上下文。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行结果。</returns>
    public async Task<JournaledRunResult> RunAsync(
        string planId,
        IReadOnlyList<IStep> steps,
        StepContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(planId);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(context);

        var duplicate = steps
            .GroupBy(static step => step.Id, StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException($"步骤 Id 重复：{duplicate.Key}", nameof(steps));
        }

        var journal = await _store.LoadAsync(planId, cancellationToken).ConfigureAwait(false)
            ?? ExecutionJournal.Empty(planId);
        var executed = new List<StepResult>(steps.Count);
        var skipped = new List<string>();

        foreach (var step in steps)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (journal.Steps.TryGetValue(step.Id, out var existing)
                && existing.Status == StepStatus.Succeeded)
            {
                skipped.Add(step.Id);
                await LogAsync(
                    LogLevel.Information,
                    "journal.step.skipped",
                    step.Id,
                    "日志记录为已完成，跳过").ConfigureAwait(false);
                continue;
            }

            var attempts = existing?.Attempts ?? 0;
            var startedAt = DateTimeOffset.UtcNow;
            StepResult result;

            try
            {
                result = await step.ExecuteAsync(context, null, cancellationToken).ConfigureAwait(false)
                    ?? StepResult.Failure(step.Id, "步骤返回了空结果。");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // 单个步骤异常必须转为可续跑的失败记录
            catch (Exception ex)
            {
                result = StepResult.Failure(step.Id, ex.Message, ex);
            }
#pragma warning restore CA1031

            await _store.SaveStepAsync(
                planId,
                new StepJournalEntry(
                    step.Id,
                    result.Status,
                    startedAt,
                    DateTimeOffset.UtcNow,
                    attempts + 1,
                    result.Message),
                cancellationToken).ConfigureAwait(false);

            executed.Add(result);
            await LogAsync(
                result.Status == StepStatus.Succeeded ? LogLevel.Information : LogLevel.Warning,
                "journal.step.completed",
                step.Id,
                result.Status + ": " + result.Message).ConfigureAwait(false);

            if (result.Status is StepStatus.Failed or StepStatus.Cancelled)
            {
                return new JournaledRunResult(false, executed, skipped, step.Id);
            }
        }

        return new JournaledRunResult(true, executed, skipped, null);
    }

    private Task LogAsync(LogLevel level, string message, string stepId, string detail)
        => _logger?.LogAsync(
            LogEntry.Create(level, message, stepId, new Dictionary<string, object?>
            {
                ["detail"] = detail
            }),
            CancellationToken.None) ?? Task.CompletedTask;
}
