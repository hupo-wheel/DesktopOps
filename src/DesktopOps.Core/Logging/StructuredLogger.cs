using System.Diagnostics;

namespace DesktopOps.Core.Logging;

/// <summary>把日志分发给多个接收器；单个接收器失败不会中断调用方。</summary>
public sealed class StructuredLogger : IStructuredLogger
{
    private readonly IReadOnlyList<IStructuredLogSink> _sinks;

    /// <summary>创建结构化日志器。</summary>
    /// <param name="sinks">日志接收器集合。</param>
    public StructuredLogger(IEnumerable<IStructuredLogSink> sinks)
    {
        ArgumentNullException.ThrowIfNull(sinks);
        _sinks = sinks.ToArray();
    }

    /// <inheritdoc />
    public async Task LogAsync(LogEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        foreach (var sink in _sinks)
        {
            try
            {
                await sink.WriteAsync(LogRedactor.Redact(entry), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // 日志接收器故障不能中断业务流程
            catch (Exception ex)
            {
                Debug.WriteLine($"结构化日志接收器失败：{ex}");
            }
#pragma warning restore CA1031
        }
    }
}
