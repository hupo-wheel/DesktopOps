using System.Collections.ObjectModel;
using DesktopOps.Core.Logging;
using Microsoft.UI.Dispatching;

namespace DesktopOps.App.Services;

/// <summary>把结构化日志桥接为 UI 线程可观察集合。</summary>
public sealed class ObservableLogStore : IStructuredLogSink
{
    private const int Capacity = 2000;

    private readonly DispatcherQueue _dispatcherQueue;
    private readonly ObservableCollection<LogEntry> _entries = [];

    /// <summary>创建 UI 日志存储。</summary>
    /// <param name="dispatcherQueue">UI 线程调度队列。</param>
    public ObservableLogStore(DispatcherQueue dispatcherQueue)
    {
        ArgumentNullException.ThrowIfNull(dispatcherQueue);
        _dispatcherQueue = dispatcherQueue;
        Entries = new ReadOnlyObservableCollection<LogEntry>(_entries);
    }

    /// <summary>当前日志快照集合；变更发生在 UI 线程。</summary>
    public ReadOnlyObservableCollection<LogEntry> Entries { get; }

    /// <inheritdoc />
    public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        cancellationToken.ThrowIfCancellationRequested();

        if (_dispatcherQueue.HasThreadAccess)
        {
            Append(entry);
        }
        else
        {
            _dispatcherQueue.TryEnqueue(() => Append(entry));
        }

        return Task.CompletedTask;
    }

    /// <summary>清空 UI 日志；文件日志不受影响。</summary>
    public void Clear()
    {
        if (_dispatcherQueue.HasThreadAccess)
        {
            _entries.Clear();
        }
        else
        {
            _dispatcherQueue.TryEnqueue(() => _entries.Clear());
        }
    }

    private void Append(LogEntry entry)
    {
        _entries.Add(entry);
        while (_entries.Count > Capacity)
        {
            _entries.RemoveAt(0);
        }
    }
}
