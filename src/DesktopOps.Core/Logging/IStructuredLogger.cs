namespace DesktopOps.Core.Logging;

/// <summary>结构化日志写入入口。</summary>
public interface IStructuredLogger
{
    /// <summary>异步写入一条结构化日志。</summary>
    /// <param name="entry">日志记录。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>写入完成的任务。</returns>
    Task LogAsync(LogEntry entry, CancellationToken cancellationToken = default);
}
