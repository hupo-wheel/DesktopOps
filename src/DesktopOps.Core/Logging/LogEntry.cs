namespace DesktopOps.Core.Logging;

/// <summary>一条结构化日志记录。</summary>
/// <param name="Timestamp">记录时间。</param>
/// <param name="Level">日志级别。</param>
/// <param name="Message">日志消息。</param>
/// <param name="StepId">关联的步骤标识（可选）。</param>
/// <param name="Properties">结构化字段（可选）。</param>
/// <param name="Exception">异常文本（可选）。</param>
public sealed record LogEntry(
    DateTimeOffset Timestamp,
    LogLevel Level,
    string Message,
    string? StepId = null,
    IReadOnlyDictionary<string, object?>? Properties = null,
    string? Exception = null)
{
    /// <summary>使用当前 UTC 时间创建日志记录。</summary>
    /// <param name="level">日志级别。</param>
    /// <param name="message">日志消息。</param>
    /// <param name="stepId">关联的步骤标识（可选）。</param>
    /// <param name="properties">结构化字段（可选）。</param>
    /// <param name="exception">异常文本（可选）。</param>
    /// <returns>新的日志记录。</returns>
    public static LogEntry Create(
        LogLevel level,
        string message,
        string? stepId = null,
        IReadOnlyDictionary<string, object?>? properties = null,
        string? exception = null)
        => new(DateTimeOffset.UtcNow, level, message, stepId, properties, exception);
}
