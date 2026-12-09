using Microsoft.UI.Dispatching;

namespace DesktopOps.App.Services;

/// <summary>把后台进度安全地派发到 UI 线程。</summary>
/// <typeparam name="T">进度类型。</typeparam>
public sealed class UiProgress<T> : IProgress<T>
{
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly Action<T> _handler;

    /// <summary>创建 UI 进度接收器。</summary>
    /// <param name="dispatcherQueue">UI 线程调度队列。</param>
    /// <param name="handler">UI 线程处理器。</param>
    public UiProgress(DispatcherQueue dispatcherQueue, Action<T> handler)
    {
        ArgumentNullException.ThrowIfNull(dispatcherQueue);
        ArgumentNullException.ThrowIfNull(handler);
        _dispatcherQueue = dispatcherQueue;
        _handler = handler;
    }

    /// <inheritdoc />
    public void Report(T value)
    {
        if (_dispatcherQueue.HasThreadAccess)
        {
            _handler(value);
        }
        else
        {
            _dispatcherQueue.TryEnqueue(() => _handler(value));
        }
    }
}
