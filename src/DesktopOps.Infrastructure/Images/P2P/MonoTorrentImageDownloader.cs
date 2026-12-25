using System.Globalization;
using DesktopOps.Core.Images;
using MonoTorrent;
using MonoTorrent.Client;
using MonoTorrent.Dht;

namespace DesktopOps.Infrastructure.Images.P2P;

/// <summary>基于 MonoTorrent 的单文件 BitTorrent 下载器（磁力与 .torrent）。</summary>
public sealed class MonoTorrentImageDownloader : IBitTorrentImageDownloader
{
    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan DhtLostGracePeriod = TimeSpan.FromSeconds(15);
    private readonly HttpClient _httpClient;
    private readonly string _trackersManifestPath;

    /// <summary>创建下载器。</summary>
    /// <param name="httpClient">用于读取 http(s) .torrent 地址的客户端。</param>
    /// <param name="trackersManifestPath">公共 Tracker 清单路径（trackers.yaml，可选）。</param>
    public MonoTorrentImageDownloader(HttpClient httpClient, string trackersManifestPath = "")
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
        _trackersManifestPath = trackersManifestPath ?? string.Empty;
    }

    /// <inheritdoc />
    public async Task DownloadAsync(
        P2PDownloadRequest request,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Directory.CreateDirectory(request.WorkingDirectory);
        var dataDirectory = Path.Combine(request.WorkingDirectory, "data");
        var cacheDirectory = Path.Combine(request.WorkingDirectory, "cache");
        Directory.CreateDirectory(dataDirectory);
        Directory.CreateDirectory(cacheDirectory);

        var connections = Math.Clamp(
            Math.Max(DownloadConcurrency.DetectPeerConnections(), request.Parallelism),
            4,
            DownloadConcurrency.MaxPeerConnectionsCap);
        var engineSettings = new EngineSettingsBuilder
        {
            CacheDirectory = cacheDirectory,
            AutoSaveLoadDhtCache = true,
            AutoSaveLoadFastResume = true,
            AutoSaveLoadMagnetLinkMetadata = true,
            DiskCacheBytes = DownloadConcurrency.DiskCacheBytes,
            MaximumConnections = connections,
            MaximumHalfOpenConnections = Math.Clamp(request.Parallelism * 2, 4, 16),
            AllowPortForwarding = false,
            AllowLocalPeerDiscovery = false,
            ConnectionTimeout = TimeSpan.FromSeconds(20),
            UsePartialFiles = true
        }.ToSettings();
        var torrentSettings = new TorrentSettingsBuilder
        {
            AllowDht = true,
            AllowPeerExchange = true,
            CreateContainingDirectory = true,
            MaximumConnections = Math.Clamp(request.Parallelism * 2, 4, 16),
            UploadSlots = 2
        }.ToSettings();

        var engine = new ClientEngine(engineSettings);
        string? completedPath = null;
        try
        {
            var manager = await AddTorrentAsync(engine, request, dataDirectory, torrentSettings, progress, cancellationToken)
                .ConfigureAwait(false);
            if (manager.Torrent is null || manager.Torrent.Files.Count != 1)
            {
                await SafeStopAsync(manager).ConfigureAwait(false);
                throw new ImageAcquisitionException("仅支持单文件种子或磁力链接；多文件合集请改用其中的单文件资源。");
            }

            await manager.StartAsync().ConfigureAwait(false);
            var totalBytes = manager.Torrent.Size;
            var lastReport = 0L;
            while (!manager.Complete)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var elapsed = Environment.TickCount64;
                if (elapsed - lastReport >= 500)
                {
                    lastReport = elapsed;
                    var downloaded = (long)Math.Clamp(manager.Progress * totalBytes, 0, totalBytes);
                    progress?.Report(new ImageTransferProgress(
                        "下载",
                        downloaded,
                        totalBytes,
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "{0} 个连接 · {1}/s",
                            manager.OpenConnections,
                            FormatRate(engine.TotalDownloadRate))));
                }

                await Task.Delay(400, cancellationToken).ConfigureAwait(false);
            }

            progress?.Report(new ImageTransferProgress("下载", totalBytes, totalBytes, "BitTorrent 下载完成。"));
            await SafeStopAsync(manager).ConfigureAwait(false);
            completedPath = manager.Files[0].DownloadCompleteFullPath;
            if (string.IsNullOrWhiteSpace(completedPath))
            {
                completedPath = manager.Files[0].FullPath;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ImageAcquisitionException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new ImageAcquisitionException("BitTorrent 下载失败：" + exception.Message, exception);
        }
        finally
        {
            engine.Dispose();
        }

        if (string.IsNullOrWhiteSpace(completedPath) || !File.Exists(completedPath))
        {
            throw new ImageAcquisitionException("BitTorrent 下载完成但未找到输出文件。");
        }

        MoveToDestination(completedPath, request.DestinationPath);
        TryDeleteDirectory(request.WorkingDirectory);
    }

    private async Task<TorrentManager> AddTorrentAsync(
        ClientEngine engine,
        P2PDownloadRequest request,
        string dataDirectory,
        TorrentSettings torrentSettings,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (P2PLinkParser.TryParseMagnet(request.Location, out _))
        {
            var magnetLocation = request.Location.Trim();
            if (!MagnetLink.TryParse(magnetLocation, out var magnet) || magnet is null)
            {
                throw new ImageAcquisitionException("磁力链接格式无效。");
            }

            var trackers = TorrentTrackerList.Load(_trackersManifestPath);
            if (trackers.Count > 0)
            {
                var augmented = TorrentTrackerList.AppendMissing(
                    magnetLocation,
                    magnet.AnnounceUrls,
                    trackers);
                if (!string.Equals(augmented, magnetLocation, StringComparison.Ordinal)
                    && MagnetLink.TryParse(augmented, out var augmentedMagnet)
                    && augmentedMagnet is not null)
                {
                    magnetLocation = augmented;
                    magnet = augmentedMagnet;
                }
            }

            progress?.Report(new ImageTransferProgress("下载", 0, magnet.Size, "正在通过 Tracker 与 DHT 获取种子元数据…"));
            var manager = await engine.AddAsync(magnet, dataDirectory, torrentSettings).ConfigureAwait(false);
            await manager.StartAsync().ConfigureAwait(false);
            await WaitForMetadataAsync(engine, manager, cancellationToken).ConfigureAwait(false);
            return manager;
        }

        var source = P2PLinkParser.GetTorrentFileSource(request.Location)
            ?? throw new ImageAcquisitionException("BT 链接格式无效。");
        Torrent torrent;
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            byte[] bytes;
            try
            {
                bytes = await _httpClient.GetByteArrayAsync(uri, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException)
            {
                throw new ImageAcquisitionException("下载 .torrent 种子文件失败。", exception);
            }

            try
            {
                torrent = Torrent.Load(bytes);
            }
            catch (Exception exception)
            {
                throw new ImageAcquisitionException("解析 .torrent 种子文件失败。", exception);
            }
        }
        else
        {
            if (!File.Exists(source))
            {
                throw new ImageAcquisitionException($"找不到 .torrent 种子文件：{source}");
            }

            try
            {
                torrent = Torrent.Load(source);
            }
            catch (Exception exception)
            {
                throw new ImageAcquisitionException("解析 .torrent 种子文件失败。", exception);
            }
        }

        if (torrent.Files.Count != 1)
        {
            throw new ImageAcquisitionException("仅支持单文件种子或磁力链接；多文件合集请改用其中的单文件资源。");
        }

        return await engine.AddAsync(torrent, dataDirectory, torrentSettings).ConfigureAwait(false);
    }

    private static async Task WaitForMetadataAsync(
        ClientEngine engine,
        TorrentManager manager,
        CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + (long)MetadataTimeout.TotalMilliseconds;
        var sawDhtActive = false;
        var sawPeers = false;
        var dhtLostSince = 0L;
        while (!manager.HasMetadata)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (manager.Peers.Available > 0 || manager.OpenConnections > 0)
            {
                sawPeers = true;
            }

            var dhtState = engine.Dht?.State;
            if (dhtState is DhtState.Initialising or DhtState.Ready)
            {
                sawDhtActive = true;
                dhtLostSince = 0;
            }
            else if (dhtState == DhtState.NotReady && sawDhtActive && !sawPeers)
            {
                var now = Environment.TickCount64;
                if (dhtLostSince == 0)
                {
                    dhtLostSince = now;
                }
                else if (now - dhtLostSince >= (long)DhtLostGracePeriod.TotalMilliseconds)
                {
                    await SafeStopAsync(manager).ConfigureAwait(false);
                    throw new ImageAcquisitionException(
                        "DHT 引导失败且未发现可用节点；请使用带 Tracker 的磁力链接、改用 .torrent 种子文件或稍后重试。");
                }
            }

            if (Environment.TickCount64 >= deadline)
            {
                await SafeStopAsync(manager).ConfigureAwait(false);
                throw new ImageAcquisitionException("获取种子元数据超时；请检查磁力链接的 Tracker 或稍后重试。");
            }

            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task SafeStopAsync(TorrentManager manager)
    {
        try
        {
            await manager.StopAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException)
        {
            // 引擎停止阶段忽略已释放状态。
        }
    }

    private static void MoveToDestination(string sourcePath, string destinationPath)
    {
        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        try
        {
            File.Move(sourcePath, destinationPath, overwrite: true);
        }
        catch (IOException)
        {
            File.Copy(sourcePath, destinationPath, overwrite: true);
            File.Delete(sourcePath);
        }
    }

    private static string FormatRate(long bytesPerSecond)
    {
        if (bytesPerSecond >= 1024 * 1024)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:F1} MB", bytesPerSecond / (1024d * 1024d));
        }

        return string.Format(CultureInfo.InvariantCulture, "{0:F0} KB", bytesPerSecond / 1024d);
    }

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
            // 清理失败不影响已完成文件。
        }
    }
}
