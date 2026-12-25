using System.Diagnostics;
using System.Globalization;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;

namespace DesktopOps.Infrastructure.Images.Routing;

/// <summary>
/// 多源镜像获取编排：探测候选源、按选路策略排序、顺序尝试并在无进度/失败时自动切换。
/// 最终校验与哈希缓存复用 <see cref="IImageAcquisitionService"/>。
/// </summary>
public sealed class RoutedImageAcquisitionService : IRoutedImageAcquisitionService
{
    private readonly IImageAcquisitionService _inner;
    private readonly ISourceProbeService _probeService;
    private readonly SourceMetricsStore _metricsStore;
    private readonly SourceRoutingPolicy _policy;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建多源获取编排器。</summary>
    /// <param name="inner">单源获取服务（负责下载、校验与缓存）。</param>
    /// <param name="probeService">候选源探测服务。</param>
    /// <param name="metricsStore">历史选路指标存储。</param>
    /// <param name="policy">选路策略。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public RoutedImageAcquisitionService(
        IImageAcquisitionService inner,
        ISourceProbeService probeService,
        SourceMetricsStore metricsStore,
        SourceRoutingPolicy policy,
        IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(probeService);
        ArgumentNullException.ThrowIfNull(metricsStore);
        ArgumentNullException.ThrowIfNull(policy);
        _inner = inner;
        _probeService = probeService;
        _metricsStore = metricsStore;
        _policy = policy;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<CachedImage> AcquireAsync(
        ImageSourceBatch batch,
        IProgress<ImageTransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Candidates.Count == 0)
        {
            throw new ArgumentException("至少需要一个候选源。", nameof(batch));
        }

        if (batch.Candidates.Count == 1)
        {
            var only = batch.Candidates[0];
            return await _inner.AcquireAsync(
                new ImageSourceDescriptor(only.Kind, only.Location, batch.ExpectedSha256),
                progress,
                cancellationToken).ConfigureAwait(false);
        }

        progress?.Report(new ImageTransferProgress(
            "选路",
            0,
            null,
            $"正在探测 {batch.Candidates.Count} 个候选源…"));
        var probes = await _probeService.ProbeAsync(batch.Candidates, _policy, cancellationToken)
            .ConfigureAwait(false);
        var history = _metricsStore.Load();
        var ranked = SourceRouter.Rank(
            batch.Candidates,
            probes,
            history,
            _policy,
            DateTimeOffset.UtcNow);
        progress?.Report(new ImageTransferProgress("选路", 0, null, BuildPlanMessage(ranked)));
        await LogAsync(
            "image.route.selected",
            new Dictionary<string, object?>
            {
                ["plan"] = string.Join(" > ", ranked.Select(item =>
                    item.Candidate.Kind.ToString() + ":" + ShortId(item.Candidate.Id)))
            }).ConfigureAwait(false);

        var failures = new List<string>();
        var expectedSize = ResolveExpectedSize(batch);
        for (var i = 0; i < ranked.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = ranked[i];
            var hasMore = i < ranked.Count - 1;
            var descriptor = new ImageSourceDescriptor(
                item.Candidate.Kind,
                item.Candidate.Location,
                batch.ExpectedSha256);
            var label = string.Format(
                CultureInfo.InvariantCulture,
                "{0}/{1} {2}",
                i + 1,
                ranked.Count,
                FormatKind(item.Candidate.Kind));

            var stopwatch = Stopwatch.StartNew();
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            long lastActivity = Environment.TickCount64;
            var verifying = 0;
            var progressWrapper = new CandidateProgress(
                progress,
                label,
                () => Interlocked.Exchange(ref lastActivity, Environment.TickCount64),
                isVerifying => Volatile.Write(ref verifying, isVerifying ? 1 : 0));
            using var watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var watchdog = hasMore
                ? WatchNoProgressAsync(
                    () => Volatile.Read(ref lastActivity),
                    () => Volatile.Read(ref verifying),
                    attemptCts,
                    watchdogCts.Token)
                : Task.CompletedTask;

            try
            {
                var result = await _inner.AcquireAsync(
                    descriptor,
                    progressWrapper,
                    attemptCts.Token).ConfigureAwait(false);
                if (expectedSize is { } size && result.SizeBytes != size)
                {
                    TryDeleteWrongCacheFile(result.FilePath);
                    throw new ImageAcquisitionException(
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "下载内容大小 {0} 与镜像声明大小 {1} 不一致。",
                            result.SizeBytes,
                            size));
                }

                var seconds = Math.Max(0.001, stopwatch.Elapsed.TotalSeconds);
                _metricsStore.RecordSuccess(
                    item.Candidate,
                    result.SizeBytes / seconds,
                    DateTimeOffset.UtcNow);
                await LogAsync(
                    "image.route.candidate-succeeded",
                    new Dictionary<string, object?>
                    {
                        ["kind"] = item.Candidate.Kind.ToString(),
                        ["candidate"] = ShortId(item.Candidate.Id),
                        ["elapsedMs"] = stopwatch.ElapsedMilliseconds,
                        ["sizeBytes"] = result.SizeBytes
                    }).ConfigureAwait(false);
                CleanupOtherCandidates(batch, item.Candidate, descriptor);
                return result;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is OperationCanceledException
                    or ImageAcquisitionException
                    or IOException
                    or TimeoutException)
            {
                var reason = exception is OperationCanceledException
                    ? string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} 秒无下载进度",
                        _policy.NoProgressSwitchTimeout.TotalSeconds)
                    : exception.Message;
                failures.Add($"{label}：{reason}");
                _metricsStore.RecordFailure(item.Candidate, _policy.Cooldown, DateTimeOffset.UtcNow);
                await LogAsync(
                    "image.route.candidate-failed",
                    new Dictionary<string, object?>
                    {
                        ["kind"] = item.Candidate.Kind.ToString(),
                        ["candidate"] = ShortId(item.Candidate.Id),
                        ["elapsedMs"] = stopwatch.ElapsedMilliseconds,
                        ["reason"] = reason
                    }).ConfigureAwait(false);
                if (hasMore)
                {
                    progress?.Report(new ImageTransferProgress(
                        "选路",
                        0,
                        null,
                        $"{label} 不可用（{reason}），自动切换到下一个源…"));
                }
            }
            finally
            {
                watchdogCts.Cancel();
                try
                {
                    await watchdog.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        throw new ImageAcquisitionException("全部候选源均不可用：" + string.Join("；", failures));
    }

    private async Task WatchNoProgressAsync(
        Func<long> readLastActivity,
        Func<int> readVerifying,
        CancellationTokenSource attemptCts,
        CancellationToken stopToken)
    {
        var timeoutMs = (long)_policy.NoProgressSwitchTimeout.TotalMilliseconds;
        try
        {
            while (!stopToken.IsCancellationRequested && !attemptCts.IsCancellationRequested)
            {
                await Task.Delay(500, stopToken).ConfigureAwait(false);
                if (readVerifying() == 1)
                {
                    continue;
                }

                if (Environment.TickCount64 - readLastActivity() >= timeoutMs)
                {
                    attemptCts.Cancel();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void CleanupOtherCandidates(
        ImageSourceBatch batch,
        ImageSourceCandidate winner,
        ImageSourceDescriptor winnerDescriptor)
    {
        foreach (var candidate in batch.Candidates)
        {
            if (string.Equals(candidate.Id, winner.Id, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                var layout = new ImageCacheLayout(_inner.CacheRoot, new ImageSourceDescriptor(
                    candidate.Kind,
                    candidate.Location,
                    batch.ExpectedSha256));
                ImageTransferStateStore.DeleteAll(layout);
                ImageTransferStateStore.TryDeleteFile(layout.PartPath + ".aria2");
                ImageTransferStateStore.TryDeleteFile(layout.PartPath + ".ed2k.state");
                if (Directory.Exists(layout.P2PWorkingDirectory))
                {
                    Directory.Delete(layout.P2PWorkingDirectory, recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 清理其他候选临时文件失败不影响已完成的镜像。
            }
        }

        _ = winner;
        _ = winnerDescriptor;
    }

    private static long? ResolveExpectedSize(ImageSourceBatch batch)
    {
        var sizes = batch.Candidates
            .Where(candidate => candidate.SizeBytes is > 0)
            .Select(candidate => candidate.SizeBytes!.Value)
            .Distinct()
            .ToList();
        return sizes.Count == 1 ? sizes[0] : null;
    }

    private static string BuildPlanMessage(IReadOnlyList<RankedImageSource> ranked)
    {
        var parts = ranked.Select((item, index) =>
            string.Format(
                CultureInfo.InvariantCulture,
                "{0}. {1}（{2}）",
                index + 1,
                FormatKind(item.Candidate.Kind),
                item.Reason));
        return "选路结果：" + string.Join("；", parts);
    }

    private static string ShortId(string id) => id.Length <= 12 ? id : id[..12];

    private static string FormatKind(ImageSourceKind kind) => kind switch
    {
        ImageSourceKind.LocalFile => "本地文件",
        ImageSourceKind.SmbShare => "SMB 共享",
        ImageSourceKind.Http => "HTTP(S)",
        ImageSourceKind.Ed2k => "ED2K",
        ImageSourceKind.BitTorrent => "BitTorrent",
        _ => kind.ToString()
    };

    private static void TryDeleteWrongCacheFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private Task LogAsync(string message, IReadOnlyDictionary<string, object?> properties)
        => _logger?.LogAsync(
            LogEntry.Create(LogLevel.Information, message, null, properties),
            CancellationToken.None) ?? Task.CompletedTask;

    private sealed class CandidateProgress(
        IProgress<ImageTransferProgress>? inner,
        string label,
        Action markActivity,
        Action<bool> setVerifying) : IProgress<ImageTransferProgress>
    {
        public void Report(ImageTransferProgress value)
        {
            markActivity();
            setVerifying(string.Equals(value.Stage, "校验", StringComparison.Ordinal));
            if (inner is null)
            {
                return;
            }

            var message = string.IsNullOrWhiteSpace(value.Message)
                ? label
                : label + "：" + value.Message;
            inner.Report(value with { Message = message });
        }
    }
}
