using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Images.P2P;
using MonoTorrent;
using MonoTorrent.Client;
using MonoTorrent.Dht;

namespace DesktopOps.Infrastructure.Images.Routing;

/// <summary>候选源探测入口。</summary>
public interface ISourceProbeService
{
    /// <summary>并发探测全部候选源。</summary>
    /// <param name="candidates">候选源。</param>
    /// <param name="policy">选路策略。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>按候选源 Id 映射的探测结果。</returns>
    Task<IReadOnlyDictionary<string, SourceRouteProbe>> ProbeAsync(
        IReadOnlyList<ImageSourceCandidate> candidates,
        SourceRoutingPolicy policy,
        CancellationToken cancellationToken);
}

/// <summary>按协议并发探测本地/SMB、HTTP、ED2K 与 BitTorrent 候选源。</summary>
public sealed class SourceProbeService : ISourceProbeService
{
    private readonly HttpClient _httpClient;
    private readonly string _ed2kServersManifestPath;
    private readonly string? _btTrackersManifestPath;
    private readonly IStructuredLogger? _logger;
    private readonly byte[] _probeClientHash = RandomNumberGenerator.GetBytes(16);

    /// <summary>创建探测服务。</summary>
    /// <param name="httpClient">HTTP 客户端。</param>
    /// <param name="ed2kServersManifestPath">ED2K 服务器清单路径。</param>
    /// <param name="btTrackersManifestPath">BT 公共 Tracker 清单路径（可选；用于补全无 tr= 的磁力链接）。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public SourceProbeService(
        HttpClient httpClient,
        string ed2kServersManifestPath,
        string? btTrackersManifestPath = null,
        IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
        _ed2kServersManifestPath = ed2kServersManifestPath ?? string.Empty;
        _btTrackersManifestPath = btTrackersManifestPath;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, SourceRouteProbe>> ProbeAsync(
        IReadOnlyList<ImageSourceCandidate> candidates,
        SourceRoutingPolicy policy,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(policy);
        var tasks = candidates.Select(async candidate =>
        {
            var probe = await ProbeOneAsync(candidate, policy, cancellationToken).ConfigureAwait(false);
            return (candidate.Id, Probe: probe);
        }).ToList();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return results.ToDictionary(item => item.Id, item => item.Probe, StringComparer.Ordinal);
    }

    private async Task<SourceRouteProbe> ProbeOneAsync(
        ImageSourceCandidate candidate,
        SourceRoutingPolicy policy,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(policy.ProbeTimeout);
        try
        {
            return candidate.Kind switch
            {
                ImageSourceKind.LocalFile or ImageSourceKind.SmbShare => ProbeLocal(candidate),
                ImageSourceKind.Http => await ProbeHttpAsync(candidate, timeout.Token).ConfigureAwait(false),
                ImageSourceKind.Ed2k => await ProbeEd2kAsync(candidate, timeout.Token).ConfigureAwait(false),
                ImageSourceKind.BitTorrent => await ProbeBitTorrentAsync(candidate, policy.ProbeTimeout, cancellationToken).ConfigureAwait(false),
                _ => SourceRouteProbe.Unknown
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException
                or SocketException
                or HttpRequestException
                or TimeoutException
                or OperationCanceledException
                or Ed2kProtocolException
                or InvalidOperationException)
        {
            await LogAsync(
                "source.probe.failed",
                new Dictionary<string, object?>
                {
                    ["kind"] = candidate.Kind.ToString(),
                    ["candidate"] = ShortId(candidate.Id),
                    ["reason"] = exception.Message
                }).ConfigureAwait(false);
            return new SourceRouteProbe(false, 0, (long)policy.ProbeTimeout.TotalMilliseconds, "探测失败");
        }
    }

    private static SourceRouteProbe ProbeLocal(ImageSourceCandidate candidate)
    {
        var info = new FileInfo(candidate.Location);
        return info.Exists && info.Length > 0
            ? new SourceRouteProbe(true, -1, 0, $"本地可读，{info.Length} 字节")
            : new SourceRouteProbe(false, 0, 0, "文件不存在或为空");
    }

    private async Task<SourceRouteProbe> ProbeHttpAsync(ImageSourceCandidate candidate, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        using var head = new HttpRequestMessage(HttpMethod.Head, candidate.Location);
        try
        {
            using var response = await _httpClient.SendAsync(
                head,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return new SourceRouteProbe(true, -1, stopwatch.ElapsedMilliseconds, $"HTTP {(int)response.StatusCode}");
            }
        }
        catch (HttpRequestException)
        {
            // 部分服务器不支持 HEAD，回退 Range 0-0 探测。
        }

        using var range = new HttpRequestMessage(HttpMethod.Get, candidate.Location);
        range.Headers.Range = new RangeHeaderValue(0, 0);
        try
        {
            using var response = await _httpClient.SendAsync(
                range,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? new SourceRouteProbe(true, -1, stopwatch.ElapsedMilliseconds, $"HTTP {(int)response.StatusCode}")
                : new SourceRouteProbe(false, 0, stopwatch.ElapsedMilliseconds, $"HTTP {(int)response.StatusCode}");
        }
        catch (HttpRequestException)
        {
            return new SourceRouteProbe(false, 0, stopwatch.ElapsedMilliseconds, "HTTP 不可达");
        }
    }

    private async Task<SourceRouteProbe> ProbeEd2kAsync(ImageSourceCandidate candidate, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(candidate.ProtocolHash) || candidate.SizeBytes is not > 0)
        {
            return SourceRouteProbe.Unknown;
        }

        var servers = Ed2kServerList.Load(_ed2kServersManifestPath);
        if (servers.Count == 0)
        {
            return new SourceRouteProbe(false, 0, 0, "缺少 ED2K 服务器清单");
        }

        var tasks = servers.Select(async server =>
        {
            if (!IPAddress.TryParse(server.Host, out var address))
            {
                return (Server: server, Reachable: false, Sources: 0, LatencyMs: long.MaxValue);
            }

            var stopwatch = Stopwatch.StartNew();
            try
            {
                using var session = await Ed2kServerSession.LoginAsync(
                    new IPEndPoint(address, server.Port),
                    _probeClientHash,
                    cancellationToken).ConfigureAwait(false);
                var sources = await session.AskSourcesAsync(
                    candidate.ProtocolHash,
                    candidate.SizeBytes.Value,
                    cancellationToken).ConfigureAwait(false);
                return (Server: server, Reachable: true, Sources: sources.Count, LatencyMs: stopwatch.ElapsedMilliseconds);
            }
            catch (Exception exception) when (
                exception is IOException
                    or SocketException
                    or TimeoutException
                    or OperationCanceledException
                    or Ed2kProtocolException)
            {
                return (Server: server, Reachable: false, Sources: 0, LatencyMs: long.MaxValue);
            }
        }).ToList();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var reachable = results.Where(item => item.Reachable).ToList();
        if (reachable.Count == 0)
        {
            return new SourceRouteProbe(false, 0, (long)TimeSpan.FromSeconds(8).TotalMilliseconds, "ED2K 服务器均不可达");
        }

        var best = reachable
            .OrderByDescending(item => item.Sources)
            .ThenBy(item => item.LatencyMs)
            .First();
        return new SourceRouteProbe(
            true,
            best.Sources,
            best.LatencyMs,
            $"{best.Server.Host}:{best.Server.Port} 返回 {best.Sources} 个源（{reachable.Count}/{results.Length} 服务器可达）");
    }

    private async Task<SourceRouteProbe> ProbeBitTorrentAsync(
        ImageSourceCandidate candidate,
        TimeSpan probeTimeout,
        CancellationToken cancellationToken)
    {
        var magnetLocation = candidate.Location.Trim();
        var defaultTrackers = TorrentTrackerList.Load(_btTrackersManifestPath ?? string.Empty);
        if (P2PLinkParser.TryParseMagnet(magnetLocation, out var parsedMagnet) && parsedMagnet is not null)
        {
            if (defaultTrackers.Count > 0)
            {
                var augmented = TorrentTrackerList.AppendMissing(
                    magnetLocation,
                    parsedMagnet.Trackers,
                    defaultTrackers);
                if (!string.Equals(augmented, magnetLocation, StringComparison.Ordinal))
                {
                    magnetLocation = augmented;
                }
            }
        }

        if (!P2PLinkParser.TryParseMagnet(magnetLocation, out var augmentedMagnet)
            || augmentedMagnet is null
            || !MagnetLink.TryParse(magnetLocation, out var magnet)
            || magnet is null)
        {
            // .torrent 文件/URL 在下载阶段由 MonoTorrent 解析，这里只确认来源格式有效，不重复下载。
            var source = P2PLinkParser.GetTorrentFileSource(candidate.Location);
            var reachable = !string.IsNullOrWhiteSpace(source)
                && (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || File.Exists(source));
            return new SourceRouteProbe(reachable, -1, 0, reachable ? "种子源有效" : "种子源不可达");
        }

        var trackerProbe = await ProbeTrackersAsync(
            augmentedMagnet.InfoHashHex,
            augmentedMagnet.Trackers.Count > 0 ? augmentedMagnet.Trackers : defaultTrackers,
            cancellationToken).ConfigureAwait(false);
        if (trackerProbe is not null)
        {
            return trackerProbe;
        }

        var root = Path.Combine(Path.GetTempPath(), "desktopops-bt-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dataDirectory = Path.Combine(root, "data");
        var cacheDirectory = Path.Combine(root, "cache");
        Directory.CreateDirectory(dataDirectory);
        Directory.CreateDirectory(cacheDirectory);
        var stopwatch = Stopwatch.StartNew();
        var settings = new EngineSettingsBuilder
        {
            CacheDirectory = cacheDirectory,
            AutoSaveLoadDhtCache = false,
            AutoSaveLoadFastResume = false,
            AutoSaveLoadMagnetLinkMetadata = false,
            DiskCacheBytes = DownloadConcurrency.DiskCacheBytes,
            MaximumConnections = 16,
            MaximumHalfOpenConnections = 8,
            AllowPortForwarding = false,
            AllowLocalPeerDiscovery = false,
            ConnectionTimeout = TimeSpan.FromSeconds(5),
            UsePartialFiles = true
        }.ToSettings();
        var torrentSettings = new TorrentSettingsBuilder
        {
            AllowDht = true,
            AllowPeerExchange = true,
            CreateContainingDirectory = true,
            MaximumConnections = 8,
            UploadSlots = 1
        }.ToSettings();
        var engine = new ClientEngine(settings);
        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        probeCts.CancelAfter(probeTimeout);
        try
        {
            var manager = await engine.AddAsync(magnet, dataDirectory, torrentSettings).ConfigureAwait(false);
            await manager.StartAsync().ConfigureAwait(false);
            try
            {
                while (!manager.HasMetadata && !probeCts.IsCancellationRequested)
                {
                    await Task.Delay(250, probeCts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }

            cancellationToken.ThrowIfCancellationRequested();
            var peers = manager.Peers.Available + manager.OpenConnections;
            var hasMetadata = manager.HasMetadata;
            try
            {
                await manager.StopAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException)
            {
            }

            return hasMetadata
                ? new SourceRouteProbe(true, Math.Max(1, peers), stopwatch.ElapsedMilliseconds, $"元数据就绪，{peers} 个对等节点")
                : new SourceRouteProbe(true, 0, stopwatch.ElapsedMilliseconds, "探测窗口内未取得元数据");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new SourceRouteProbe(true, 0, stopwatch.ElapsedMilliseconds, "探测窗口内未取得元数据");
        }
        finally
        {
            engine.Dispose();
            TryDeleteDirectory(root);
        }
    }

    private async Task<SourceRouteProbe?> ProbeTrackersAsync(
        string infoHashHex,
        IReadOnlyList<string> trackers,
        CancellationToken cancellationToken)
    {
        if (infoHashHex.Length != 40 || !infoHashHex.All(Uri.IsHexDigit))
        {
            return null;
        }

        byte[] hash;
        try
        {
            hash = Convert.FromHexString(infoHashHex);
        }
        catch (FormatException)
        {
            return null;
        }

        var hashParam = string.Concat(hash.Select(value => "%" + value.ToString("X2", CultureInfo.InvariantCulture)));
        var scrapeUris = trackers
            .Select(BuildScrapeUri)
            .Where(uri => uri is not null)
            .Select(uri => uri!)
            .DistinctBy(uri => uri.AbsoluteUri, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (scrapeUris.Count == 0)
        {
            return null;
        }

        var stopwatch = Stopwatch.StartNew();
        using var trackerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = scrapeUris
            .Select(uri => QueryTrackerAsync(uri, hashParam, trackerCts.Token))
            .ToList();
        while (pending.Count > 0)
        {
            var finished = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(finished);
            var item = await finished.ConfigureAwait(false);
            var peers = (long)item.Complete + item.Incomplete;
            if (item.Ok && peers > 0)
            {
                trackerCts.Cancel();
                return new SourceRouteProbe(
                    true,
                    (int)Math.Min(int.MaxValue, peers),
                    stopwatch.ElapsedMilliseconds,
                    $"Tracker 报告 {item.Complete} 个做种、{item.Incomplete} 个下载");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return null;
    }

    private async Task<(int Complete, int Incomplete, bool Ok)> QueryTrackerAsync(
        Uri scrapeUri,
        string hashParam,
        CancellationToken cancellationToken)
    {
        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestCts.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var builder = new UriBuilder(scrapeUri);
            var query = builder.Query.TrimStart('?');
            builder.Query = (query.Length > 0 ? query + "&" : string.Empty) + "info_hash=" + hashParam;
            using var response = await _httpClient.GetAsync(
                builder.Uri,
                HttpCompletionOption.ResponseHeadersRead,
                requestCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (Complete: 0, Incomplete: 0, Ok: false);
            }

            var body = await response.Content.ReadAsByteArrayAsync(requestCts.Token).ConfigureAwait(false);
            var stats = ParseScrape(body);
            return stats is { } value
                ? (Complete: value.Complete, Incomplete: value.Incomplete, Ok: true)
                : (Complete: 0, Incomplete: 0, Ok: false);
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException or SocketException or OperationCanceledException)
        {
            return (Complete: 0, Incomplete: 0, Ok: false);
        }
    }

    private static Uri? BuildScrapeUri(string tracker)
    {
        if (!Uri.TryCreate(tracker, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        var path = uri.AbsolutePath;
        var index = path.LastIndexOf("announce", StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return null;
        }

        return new UriBuilder(uri) { Path = path[..index] + "scrape" }.Uri;
    }

    private static (int Complete, int Incomplete)? ParseScrape(byte[] body)
    {
        var text = Encoding.Latin1.GetString(body);
        if (!text.Contains("5:files", StringComparison.Ordinal))
        {
            return null;
        }

        var complete = ReadBencodeInt(text, "8:completei");
        var incomplete = ReadBencodeInt(text, "10:incompletei");
        if (complete is null && incomplete is null)
        {
            return null;
        }

        return (Math.Max(0, complete ?? 0), Math.Max(0, incomplete ?? 0));
    }

    private static int? ReadBencodeInt(string text, string marker)
    {
        var index = text.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
        {
            return null;
        }

        var start = index + marker.Length;
        var end = text.IndexOf('e', start);
        if (end < 0
            || !int.TryParse(
                text.AsSpan(start, end - start),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var value))
        {
            return null;
        }

        return value;
    }

    private static string ShortId(string id) => id.Length <= 12 ? id : id[..12];

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private Task LogAsync(string message, IReadOnlyDictionary<string, object?> properties)
        => _logger?.LogAsync(
            LogEntry.Create(LogLevel.Warning, message, null, properties),
            CancellationToken.None) ?? Task.CompletedTask;
}
