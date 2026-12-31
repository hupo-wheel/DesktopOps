using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using DesktopOps.Core.Logging;

namespace DesktopOps.Infrastructure.Software;

/// <summary>下载线路候选（官方直连或镜像）。</summary>
public sealed record DownloadCandidate(
    string Id,
    Uri Uri,
    bool IsMirror,
    IReadOnlyDictionary<string, string>? Headers = null);

/// <summary>单条线路的探测结果。</summary>
public sealed record DownloadRouteProbeResult(
    string Id,
    Uri Uri,
    bool Healthy,
    TimeSpan Latency,
    double BytesPerSecond,
    string? Error);

/// <summary>选路结果：按评分从优到劣排序的候选线路。</summary>
public sealed record DownloadRouteChoice(
    IReadOnlyList<DownloadCandidate> RankedCandidates,
    IReadOnlyList<DownloadRouteProbeResult> Probes,
    string Reason);

/// <summary>下载线路候选构建：GitHub 资源同时生成直连与镜像线路，其余地址仅直连。</summary>
public static class DownloadCandidateBuilder
{
    /// <summary>为下载地址构建候选线路（复用 routePolicy.githubMirrors）。</summary>
    /// <param name="original">官方下载地址。</param>
    /// <param name="policy">线路策略（可为空）。</param>
    /// <returns>候选线路（至少一条）。</returns>
    public static IReadOnlyList<DownloadCandidate> Build(Uri original, RoutePolicySection? policy)
    {
        ArgumentNullException.ThrowIfNull(original);
        var candidates = new List<DownloadCandidate> { new("official", original, IsMirror: false) };
        if (!original.AbsoluteUri.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
        {
            return candidates;
        }

        foreach (var mirror in policy?.GithubMirrors ?? [])
        {
            if (string.IsNullOrWhiteSpace(mirror.Id) || string.IsNullOrWhiteSpace(mirror.Prefix))
            {
                continue;
            }

            var prefix = mirror.Prefix!.EndsWith('/') ? mirror.Prefix : mirror.Prefix + "/";
            if (Uri.TryCreate(prefix + original.AbsoluteUri, UriKind.Absolute, out var mirrorUri))
            {
                candidates.Add(new DownloadCandidate("mirror-" + mirror.Id, mirrorUri, IsMirror: true));
            }
        }

        return candidates;
    }
}

/// <summary>下载线路探测接口。</summary>
public interface IDownloadRouteProbe
{
    /// <summary>探测单条线路的可用性、首包延迟和吞吐。</summary>
    Task<DownloadRouteProbeResult> ProbeAsync(
        DownloadCandidate candidate,
        RoutePolicySection policy,
        CancellationToken cancellationToken = default);
}

/// <summary>下载线路选择接口（BGP 风格：低延迟 + 高吞吐加权评分）。</summary>
public interface IDownloadRouteSelector
{
    /// <summary>从候选线路中选择并排序。</summary>
    Task<DownloadRouteChoice> SelectAsync(
        IReadOnlyList<DownloadCandidate> candidates,
        RoutePolicySection? policy,
        CancellationToken cancellationToken = default);
}

/// <summary>基于 HTTP Range 小样本探测的选路探测实现。</summary>
public sealed class HttpDownloadRouteProbe : IDownloadRouteProbe
{
    private readonly HttpClient _httpClient;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建探测实现。</summary>
    public HttpDownloadRouteProbe(HttpClient httpClient, IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<DownloadRouteProbeResult> ProbeAsync(
        DownloadCandidate candidate,
        RoutePolicySection policy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var timeoutMs = policy.ProbeTimeoutMilliseconds ?? 2500;
        var probeBytes = Math.Clamp(policy.ProbeBytes ?? 65536, 1024, 1048576);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(timeoutMs));
        var stopwatch = Stopwatch.StartNew();
        var headersAt = TimeSpan.Zero;
        var bytesRead = 0L;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, candidate.Uri);
            request.Headers.Range = new RangeHeaderValue(0, probeBytes - 1);
            request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            if (candidate.Headers is not null)
            {
                foreach (var pair in candidate.Headers)
                {
                    request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
                }
            }
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            headersAt = stopwatch.Elapsed;
            if (!response.IsSuccessStatusCode)
            {
                return new DownloadRouteProbeResult(
                    candidate.Id,
                    candidate.Uri,
                    false,
                    headersAt,
                    0,
                    $"HTTP {(int)response.StatusCode}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var buffer = new byte[Math.Min(probeBytes, 16384)];
            while (bytesRead < probeBytes)
            {
                var read = await stream.ReadAsync(
                    buffer.AsMemory(0, (int)Math.Min(buffer.Length, probeBytes - bytesRead)),
                    timeout.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                bytesRead += read;
            }

            var elapsed = stopwatch.Elapsed;
            if (bytesRead == 0)
            {
                return new DownloadRouteProbeResult(
                    candidate.Id,
                    candidate.Uri,
                    false,
                    headersAt,
                    0,
                    "探测响应为空");
            }

            var prefix = Encoding.ASCII.GetString(buffer, 0, (int)Math.Min(bytesRead, 512)).TrimStart();
            var isIndexEndpoint = candidate.Uri.AbsolutePath.Contains("/simple", StringComparison.OrdinalIgnoreCase);
            if (!isIndexEndpoint && prefix.StartsWith('<'))
            {
                return new DownloadRouteProbeResult(
                    candidate.Id,
                    candidate.Uri,
                    false,
                    headersAt,
                    0,
                    "探测响应疑似 HTML 错误页");
            }

            var seconds = Math.Max(elapsed.TotalSeconds, 0.0001);
            var throughput = bytesRead / seconds;
            var result = new DownloadRouteProbeResult(
                candidate.Id,
                candidate.Uri,
                headersAt != TimeSpan.Zero,
                headersAt,
                throughput,
                null);
            await LogAsync("software.route.probe", new Dictionary<string, object?>
            {
                ["candidate"] = candidate.Id,
                ["host"] = candidate.Uri.Host,
                ["healthy"] = result.Healthy,
                ["latencyMs"] = Math.Round(result.Latency.TotalMilliseconds, 1),
                ["bytesPerSecond"] = Math.Round(result.BytesPerSecond, 0)
            }).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new DownloadRouteProbeResult(candidate.Id, candidate.Uri, false, stopwatch.Elapsed, 0, "探测超时");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidOperationException)
        {
            return new DownloadRouteProbeResult(candidate.Id, candidate.Uri, false, stopwatch.Elapsed, 0, exception.Message);
        }
    }

    private Task LogAsync(string message, IReadOnlyDictionary<string, object?> properties)
        => _logger?.LogAsync(LogEntry.Create(LogLevel.Information, message, null, properties), CancellationToken.None)
            ?? Task.CompletedTask;
}

/// <summary>BGP 风格加权选路器：综合首包延迟与下载吞吐，带短期结果缓存。</summary>
public sealed class DownloadRouteSelector : IDownloadRouteSelector
{
    private readonly IDownloadRouteProbe _probe;
    private readonly IStructuredLogger? _logger;
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, (DownloadRouteChoice Choice, DateTimeOffset ExpiresAt)> _cache =
        new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>创建选路器。</summary>
    public DownloadRouteSelector(
        IDownloadRouteProbe probe,
        IStructuredLogger? logger = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(probe);
        _probe = probe;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<DownloadRouteChoice> SelectAsync(
        IReadOnlyList<DownloadCandidate> candidates,
        RoutePolicySection? policy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (candidates.Count == 0)
        {
            throw new ArgumentException("没有可用的下载线路。", nameof(candidates));
        }

        if (candidates.Count == 1)
        {
            return new DownloadRouteChoice(candidates, [], "仅有一条候选线路，直接使用。");
        }

        var effectivePolicy = policy ?? new RoutePolicySection();
        var key = BuildCacheKey(candidates, effectivePolicy);
        var now = _timeProvider.GetUtcNow();
        var cacheMinutes = effectivePolicy.CacheMinutes ?? 30;
        if (cacheMinutes > 0)
        {
            lock (_gate)
            {
                if (_cache.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
                {
                    return cached.Choice;
                }
            }
        }

        var probeResults = await Task.WhenAll(
            candidates.Select(candidate => _probe.ProbeAsync(candidate, effectivePolicy, cancellationToken)))
            .ConfigureAwait(false);
        var byId = probeResults.ToDictionary(result => result.Id, StringComparer.Ordinal);
        var healthy = candidates
            .Where(candidate => byId.TryGetValue(candidate.Id, out var result) && result.Healthy)
            .ToList();
        var unhealthy = candidates
            .Where(candidate => !byId.TryGetValue(candidate.Id, out var result) || !result.Healthy)
            .ToList();

        List<DownloadCandidate> ranked;
        string reason;
        if (healthy.Count == 0)
        {
            ranked = [.. candidates];
            reason = "全部线路探测失败，按清单顺序回退。";
        }
        else
        {
            var results = healthy.Select(candidate => byId[candidate.Id]).ToList();
            var minLatency = results.Min(result => result.Latency.TotalMilliseconds);
            var maxLatency = results.Max(result => result.Latency.TotalMilliseconds);
            var minThroughput = results.Min(result => result.BytesPerSecond);
            var maxThroughput = results.Max(result => result.BytesPerSecond);
            var latencyWeight = effectivePolicy.LatencyWeight ?? 0.6;
            var throughputWeight = effectivePolicy.ThroughputWeight ?? 0.4;
            var scored = healthy
                .Select((candidate, index) =>
                {
                    var result = byId[candidate.Id];
                    var latencyScore = maxLatency - minLatency < 0.001
                        ? 1d
                        : 1d - (result.Latency.TotalMilliseconds - minLatency) / (maxLatency - minLatency);
                    var throughputScore = maxThroughput - minThroughput < 0.001
                        ? 1d
                        : (result.BytesPerSecond - minThroughput) / (maxThroughput - minThroughput);
                    var score = latencyScore * latencyWeight + throughputScore * throughputWeight;
                    return (Candidate: candidate, Score: score, Index: index);
                })
                .OrderByDescending(item => item.Score)
                .ThenBy(item => item.Index)
                .Select(item => item.Candidate)
                .ToList();
            ranked = [.. scored, .. unhealthy];
            var best = byId[ranked[0].Id];
            reason = $"按延迟 {latencyWeight:0.##} + 吞吐 {throughputWeight:0.##} 加权，选择 {ranked[0].Id}（首包 {best.Latency.TotalMilliseconds:0} ms）。";
        }

        var choice = new DownloadRouteChoice(ranked, probeResults, reason);
        if (cacheMinutes > 0)
        {
            lock (_gate)
            {
                _cache[key] = (choice, now.AddMinutes(cacheMinutes));
            }
        }

        await LogAsync("software.route.selected", new Dictionary<string, object?>
        {
            ["reason"] = reason,
            ["winner"] = ranked[0].Id,
            ["candidateCount"] = candidates.Count,
            ["healthyCount"] = healthy.Count
        }).ConfigureAwait(false);
        return choice;
    }

    private static string BuildCacheKey(IReadOnlyList<DownloadCandidate> candidates, RoutePolicySection policy)
        => string.Join(
            "|",
            policy.LatencyWeight ?? 0.6,
            policy.ThroughputWeight ?? 0.4,
            policy.ProbeTimeoutMilliseconds ?? 2500,
            policy.ProbeBytes ?? 65536,
            string.Join(",", candidates.Select(candidate => candidate.Id + "=" + candidate.Uri.AbsoluteUri)));

    private Task LogAsync(string message, IReadOnlyDictionary<string, object?> properties)
        => _logger?.LogAsync(LogEntry.Create(LogLevel.Information, message, null, properties), CancellationToken.None)
            ?? Task.CompletedTask;
}
