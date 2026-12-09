namespace DesktopOps.Core.Logging;

/// <summary>保留最近若干条日志的内存接收器，适用于测试与运行时查看。</summary>
public sealed class InMemoryLogSink : IStructuredLogSink
{
    private readonly object _gate = new();
    private readonly Queue<LogEntry> _entries;
    private readonly int _capacity;

    /// <summary>创建内存日志接收器。</summary>
    /// <param name="capacity">最多保留的日志条数。</param>
    public InMemoryLogSink(int capacity = 500)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "容量必须大于 0。");
        }

        _capacity = capacity;
        _entries = new Queue<LogEntry>(capacity);
    }

    /// <inheritdoc />
    public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            _entries.Enqueue(entry);
            while (_entries.Count > _capacity)
            {
                _entries.Dequeue();
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>获取当前日志快照，按写入顺序排列。</summary>
    /// <returns>日志快照。</returns>
    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (_gate)
        {
            return _entries.ToArray();
        }
    }

    /// <summary>清空日志。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }
}
