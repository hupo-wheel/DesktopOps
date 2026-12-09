namespace DesktopOps.Core.Execution;

/// <summary>单个步骤在日志中的持久化记录。</summary>
/// <param name="StepId">步骤标识。</param>
/// <param name="Status">最近一次执行状态。</param>
/// <param name="StartedAt">最近一次开始时间。</param>
/// <param name="CompletedAt">最近一次完成时间（未完成时为 null）。</param>
/// <param name="Attempts">累计尝试次数。</param>
/// <param name="Message">结果说明。</param>
public sealed record StepJournalEntry(
    string StepId,
    StepStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    int Attempts,
    string? Message);

/// <summary>一次计划执行的步骤日志快照。</summary>
/// <param name="PlanId">计划标识。</param>
/// <param name="Steps">按步骤标识索引的记录。</param>
public sealed record ExecutionJournal(
    string PlanId,
    IReadOnlyDictionary<string, StepJournalEntry> Steps)
{
    /// <summary>创建空日志。</summary>
    /// <param name="planId">计划标识。</param>
    /// <returns>空日志。</returns>
    public static ExecutionJournal Empty(string planId)
        => new(planId, new Dictionary<string, StepJournalEntry>(StringComparer.Ordinal));
}

/// <summary>步骤日志存储；用于断点续跑。</summary>
public interface IStepJournalStore
{
    /// <summary>加载计划日志；不存在或损坏时返回 null。</summary>
    /// <param name="planId">计划标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>日志快照或 null。</returns>
    Task<ExecutionJournal?> LoadAsync(string planId, CancellationToken cancellationToken = default);

    /// <summary>保存单步记录（合并到已存在的日志）。</summary>
    /// <param name="planId">计划标识。</param>
    /// <param name="entry">步骤记录。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>写入完成的任务。</returns>
    Task SaveStepAsync(string planId, StepJournalEntry entry, CancellationToken cancellationToken = default);
}
