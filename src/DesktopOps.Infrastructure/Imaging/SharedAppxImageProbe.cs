namespace DesktopOps.Infrastructure.Imaging;

/// <summary>允许同步读取已完成 AppX 探测结果的缓存视图（供优化页构造时立即展示）。</summary>
public interface IAppxImageProbeCache
{
    /// <summary>尝试读取已完成的探测结果（仅成功结果会留在内存缓存中）。</summary>
    /// <param name="imagePath">WIM/ESD 绝对路径。</param>
    /// <param name="imageIndex">镜像索引（从 1 开始）。</param>
    /// <param name="cacheKey">缓存键（通常为镜像 SHA256；为空时按路径）。</param>
    /// <param name="result">已完成的探测结果。</param>
    /// <returns>命中时返回 true。</returns>
    bool TryGetCompleted(string imagePath, int imageIndex, string? cacheKey, out AppxProbeResult result);
}

/// <summary>
/// 共享 AppX 探测调度器：同一镜像+索引的并发探测只执行一次，成功结果留在内存缓存；
/// 失败不缓存，允许优化页重新探测。镜像解析阶段与优化页共用同一实例。
/// </summary>
public sealed class SharedAppxImageProbe : IAppxImageProbe, IAppxImageProbeCache
{
    private readonly IAppxImageProbe _inner;
    private readonly object _gate = new();
    private readonly Dictionary<string, Task<AppxProbeResult>> _inFlight = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AppxProbeResult> _completed = new(StringComparer.Ordinal);

    /// <summary>创建共享探测调度器。</summary>
    /// <param name="inner">实际执行探测的探测器。</param>
    public SharedAppxImageProbe(IAppxImageProbe inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
    }

    /// <inheritdoc />
    public Task<AppxProbeResult> ProbeAsync(
        string imagePath,
        int imageIndex,
        string? cacheKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        if (imageIndex < 1)
        {
            return Task.FromResult(AppxProbeResult.Failed("镜像索引无效：" + imageIndex));
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(imagePath);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Task.FromResult(AppxProbeResult.Failed("镜像路径无效：" + exception.Message));
        }

        var key = BuildKey(fullPath, imageIndex, cacheKey);
        Task<AppxProbeResult> task;
        lock (_gate)
        {
            if (_completed.TryGetValue(key, out var completed))
            {
                return Task.FromResult(completed);
            }

            if (!_inFlight.TryGetValue(key, out var running))
            {
                // 先登记占位任务再启动探测：即使底层同步完成，移除时也不会漏掉刚登记的条目。
                var completion = new TaskCompletionSource<AppxProbeResult>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                running = completion.Task;
                _inFlight[key] = running;
                _ = ProbeCoreAsync(key, fullPath, imageIndex, cacheKey, completion);
            }

            task = running;
        }

        return cancellationToken.CanBeCanceled ? task.WaitAsync(cancellationToken) : task;
    }

    /// <inheritdoc />
    public bool TryGetCompleted(
        string imagePath,
        int imageIndex,
        string? cacheKey,
        out AppxProbeResult result)
    {
        result = null!;
        if (string.IsNullOrWhiteSpace(imagePath) || imageIndex < 1)
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(imagePath);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        lock (_gate)
        {
            return _completed.TryGetValue(BuildKey(fullPath, imageIndex, cacheKey), out result!);
        }
    }

    private async Task ProbeCoreAsync(
        string key,
        string fullPath,
        int imageIndex,
        string? cacheKey,
        TaskCompletionSource<AppxProbeResult> completion)
    {
        try
        {
            // 共享任务不随单个调用方的取消令牌中止，避免一个页面的离开取消另一个页面正在等待的探测。
            var result = await _inner.ProbeAsync(fullPath, imageIndex, cacheKey, CancellationToken.None)
                .ConfigureAwait(false);
            lock (_gate)
            {
                if (result.Succeeded)
                {
                    _completed[key] = result;
                }

                _inFlight.Remove(key);
            }

            completion.TrySetResult(result);
        }
        catch (Exception exception)
        {
            lock (_gate)
            {
                _inFlight.Remove(key);
            }

            completion.TrySetException(exception);
        }
    }

    private static string BuildKey(string fullPath, int imageIndex, string? cacheKey)
    {
        var identity = string.IsNullOrWhiteSpace(cacheKey)
            ? "path:" + fullPath.ToLowerInvariant()
            : "sha:" + cacheKey.Trim().ToLowerInvariant();
        return identity + "|" + imageIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
