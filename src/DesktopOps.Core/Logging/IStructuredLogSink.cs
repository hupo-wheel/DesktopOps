namespace DesktopOps.Core.Logging;

/// <summary>结构化日志接收器。</summary>
public interface IStructuredLogSink
{
    /// <summary>异步写入一条日志。</summary>
    /// <param name="entry">日志记录。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>写入完成的任务。</returns>
    Task WriteAsync(LogEntry entry, CancellationToken cancellationToken = default);
}
