namespace DesktopOps.App.Services;

/// <summary>关闭协调器阶段。</summary>
public enum ShutdownPhase
{
    /// <summary>尚未收到关闭请求。</summary>
    Idle,

    /// <summary>正在执行有界清理。</summary>
    ShuttingDown,

    /// <summary>清理与窗口收尾已完成。</summary>
    Completed
}

/// <summary>一次窗口关闭协调结果。</summary>
/// <param name="Phase">结束时阶段。</param>
/// <param name="TimedOut">清理是否因超时被放弃。</param>
/// <param name="Error">清理抛出的异常（已捕获，不阻断关闭）。</param>
public sealed record ShutdownResult(ShutdownPhase Phase, bool TimedOut, Exception? Error);

/// <summary>
/// 不依赖 WinUI 的窗口关闭协调器：首次关闭先取消并执行一次有界清理，清理完成后再关闭窗口；
/// 重入关闭一律取消直到清理完成，避免异步清理与窗口/服务释放竞态。
/// </summary>
public sealed class WindowShutdownCoordinator
{
    private readonly object _gate = new();
    private readonly TimeSpan _timeout;
    private ShutdownPhase _phase = ShutdownPhase.Idle;
    private ShutdownResult? _lastResult;

    /// <summary>创建协调器。</summary>
    /// <param name="timeout">清理最长等待时间；默认 5 秒。</param>
    public WindowShutdownCoordinator(TimeSpan? timeout = null)
    {
        _timeout = timeout ?? TimeSpan.FromSeconds(5);
        if (_timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "超时必须大于零。");
        }
    }

    /// <summary>最近一次关闭协调结果（未关闭时为 null）。</summary>
    public ShutdownResult? LastResult
    {
        get
        {
            lock (_gate)
            {
                return _lastResult;
            }
        }
    }

    /// <summary>当前阶段。</summary>
    public ShutdownPhase Phase
    {
        get
        {
            lock (_gate)
            {
                return _phase;
            }
        }
    }

    /// <summary>
    /// 处理一次关闭事件。返回 true 表示本次关闭已被接管（调用方应取消窗口关闭），
    /// 清理完成后通过 detach 与 close 回调收尾；返回 false 表示已完成，可直接放行关闭。
    /// </summary>
    /// <param name="requestCancel">取消本次关闭的回调（例如设置 Closing 事件 args.Cancel = true）。</param>
    /// <param name="shutdown">实际清理委托，接收超时取消令牌。</param>
    /// <param name="detach">清理结束后解除事件订阅的回调。</param>
    /// <param name="close">清理结束后再次关闭窗口的回调。</param>
    /// <returns>是否接管了本次关闭。</returns>
    public async Task<bool> HandleClosingAsync(
        Action requestCancel,
        Func<CancellationToken, Task> shutdown,
        Action detach,
        Action close)
    {
        ArgumentNullException.ThrowIfNull(requestCancel);
        ArgumentNullException.ThrowIfNull(shutdown);
        ArgumentNullException.ThrowIfNull(detach);
        ArgumentNullException.ThrowIfNull(close);

        Task<ShutdownResult> task;
        lock (_gate)
        {
            if (_phase == ShutdownPhase.Completed)
            {
                return false;
            }

            requestCancel();
            if (_phase == ShutdownPhase.ShuttingDown)
            {
                return true;
            }

            _phase = ShutdownPhase.ShuttingDown;
            task = RunCoreAsync(shutdown);
        }

        await task.ConfigureAwait(true);
        try
        {
            detach();
        }
        finally
        {
            close();
        }

        return true;
    }

    private async Task<ShutdownResult> RunCoreAsync(Func<CancellationToken, Task> shutdown)
    {
        var timedOut = false;
        Exception? error = null;
        using var timeoutCts = new CancellationTokenSource();
        try
        {
            var shutdownTask = shutdown(timeoutCts.Token);
            try
            {
                await shutdownTask.WaitAsync(_timeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                timedOut = true;
                timeoutCts.Cancel();
                _ = shutdownTask.ContinueWith(
                    static observed => _ = observed.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
            catch (Exception exception)
            {
                error = exception;
            }
        }
        catch (Exception exception)
        {
            error = exception;
        }
        finally
        {
            var result = new ShutdownResult(ShutdownPhase.Completed, timedOut, error);
            lock (_gate)
            {
                _lastResult = result;
                _phase = ShutdownPhase.Completed;
            }
        }

        return _lastResult!;
    }
}
