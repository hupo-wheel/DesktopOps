using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Images.P2P;

namespace DesktopOps.Infrastructure.Images;

/// <summary>本地/SMB 复制、HTTP 下载（含多线程分段）与 P2P 下载编排。</summary>
internal sealed class ImageTransferOperations
{
    private readonly HttpClient _httpClient;
    private readonly IStructuredLogger? _logger;
    private readonly int _bufferSize;
    private readonly HttpSegmentedDownloader _segmented;
    private readonly IBitTorrentImageDownloader? _torrentDownloader;
    private readonly IEd2kImageDownloader? _ed2kDownloader;

    public ImageTransferOperations(
        HttpClient httpClient,
        int bufferSize,
        IStructuredLogger? logger,
        IBitTorrentImageDownloader? torrentDownloader = null,
        IEd2kImageDownloader? ed2kDownloader = null)
    {
        _httpClient = httpClient;
        _bufferSize = bufferSize;
        _logger = logger;
        _segmented = new HttpSegmentedDownloader(httpClient);
        _torrentDownloader = torrentDownloader;
        _ed2kDownloader = ed2kDownloader;
    }

    public Task TransferAsync(
        ImageCacheLayout layout,
        ImageSourceDescriptor source,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
        => source.Kind switch
        {
            ImageSourceKind.LocalFile or ImageSourceKind.SmbShare
                => CopyLocalAsync(layout, source, progress, cancellationToken),
            ImageSourceKind.Http
                => DownloadHttpAsync(layout, source, progress, cancellationToken),
            ImageSourceKind.Ed2k
                => DownloadEd2kAsync(layout, source, progress, cancellationToken),
            ImageSourceKind.BitTorrent
                => DownloadBitTorrentAsync(layout, source, progress, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(source), "未知的镜像源类型。")
        };

    private async Task DownloadEd2kAsync(
        ImageCacheLayout layout,
        ImageSourceDescriptor source,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (_ed2kDownloader is null)
        {
            throw new ImageAcquisitionException("当前环境未配置 ED2K 下载组件。");
        }

        await _ed2kDownloader.DownloadAsync(
            new P2PDownloadRequest(
                source.Location.Trim(),
                layout.P2PWorkingDirectory,
                layout.PartPath,
                DownloadConcurrency.DetectParallelism()),
            progress,
            cancellationToken).ConfigureAwait(false);
        EnsureDownloadedFile(layout.PartPath, "ED2K");
    }

    private async Task DownloadBitTorrentAsync(
        ImageCacheLayout layout,
        ImageSourceDescriptor source,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (_torrentDownloader is null)
        {
            throw new ImageAcquisitionException("当前环境未配置 BitTorrent 下载组件。");
        }

        Directory.CreateDirectory(layout.IncomingDirectory);
        await _torrentDownloader.DownloadAsync(
            new P2PDownloadRequest(
                source.Location.Trim(),
                layout.P2PWorkingDirectory,
                layout.PartPath,
                DownloadConcurrency.DetectParallelism()),
            progress,
            cancellationToken).ConfigureAwait(false);
        EnsureDownloadedFile(layout.PartPath, "BitTorrent");
    }

    private static void EnsureDownloadedFile(string path, string kind)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length == 0)
        {
            throw new ImageAcquisitionException($"{kind} 下载结束但未生成有效文件。");
        }
    }

    private async Task CopyLocalAsync(
        ImageCacheLayout layout,
        ImageSourceDescriptor source,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        var sourcePath = source.Kind == ImageSourceKind.LocalFile
            ? Path.GetFullPath(source.Location)
            : source.Location.Trim();
        var sourceInfo = new FileInfo(sourcePath);
        if (!sourceInfo.Exists || sourceInfo.Length == 0)
        {
            throw new ImageAcquisitionException($"源文件不存在或为空：{sourcePath}");
        }

        var partInfo = new FileInfo(layout.PartPath);
        var state = await ImageTransferStateStore.ReadAsync(layout.StatePath, cancellationToken)
            .ConfigureAwait(false);
        var offset = partInfo.Exists
            && state?.SourceLength == sourceInfo.Length
            && state.SourceLastWriteUtcTicks == sourceInfo.LastWriteTimeUtc.Ticks
            && partInfo.Length <= sourceInfo.Length
                ? partInfo.Length
                : 0L;

        if (offset == 0 && partInfo.Exists)
        {
            ImageTransferStateStore.DeleteAll(layout);
        }

        await ImageTransferStateStore.WriteAsync(
            layout.StatePath,
            new IncomingTransferState(
                TotalBytes: sourceInfo.Length,
                SourceLength: sourceInfo.Length,
                SourceLastWriteUtcTicks: sourceInfo.LastWriteTimeUtc.Ticks),
            cancellationToken).ConfigureAwait(false);

        progress?.Report(new ImageTransferProgress("复制", offset, sourceInfo.Length, "开始复制源文件。"));

        if (offset < sourceInfo.Length)
        {
            await using var sourceStream = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                _bufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (offset > 0)
            {
                sourceStream.Seek(offset, SeekOrigin.Begin);
            }

            await using var destination = new FileStream(
                layout.PartPath,
                offset > 0 ? FileMode.Append : FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                _bufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await CopyStreamAsync(
                sourceStream,
                destination,
                offset,
                sourceInfo.Length,
                "复制",
                progress,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            progress?.Report(new ImageTransferProgress(
                "复制",
                sourceInfo.Length,
                sourceInfo.Length,
                "源文件已完整暂存。"));
        }
    }

    private async Task DownloadHttpAsync(
        ImageCacheLayout layout,
        ImageSourceDescriptor source,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        var uri = new Uri(source.Location.Trim(), UriKind.Absolute);
        var state = await ImageTransferStateStore.ReadAsync(layout.StatePath, cancellationToken)
            .ConfigureAwait(false);
        if (File.Exists(layout.PartPath) && state is null)
        {
            ImageTransferStateStore.TryDeleteFile(layout.PartPath);
        }

        var segmentedTried = false;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var partInfo = new FileInfo(layout.PartPath);
            var partLength = partInfo.Exists ? partInfo.Length : 0L;

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (partLength > 0)
            {
                request.Headers.Range = new RangeHeaderValue(partLength, null);
                var validator = state?.ETag ?? state?.LastModified;
                if (!string.IsNullOrWhiteSpace(validator))
                {
                    request.Headers.TryAddWithoutValidation("If-Range", validator);
                }
            }

            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new ImageAcquisitionException("HTTP 下载超时。");
            }
            catch (HttpRequestException)
            {
                throw new ImageAcquisitionException("HTTP 下载失败，请检查网络和源地址。");
            }

            using (response)
            {
                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable
                    && partLength > 0
                    && attempt == 0)
                {
                    ImageTransferStateStore.DeleteAll(layout);
                    state = null;
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new ImageAcquisitionException(
                        $"HTTP 下载失败：状态码 {(int)response.StatusCode}。");
                }

                var contentRange = response.Content.Headers.ContentRange;
                if (response.StatusCode == HttpStatusCode.PartialContent
                    && contentRange?.From is { } rangeFrom
                    && rangeFrom != partLength)
                {
                    throw new ImageAcquisitionException("HTTP 断点范围与本地缓存不一致。");
                }

                var isResume = response.StatusCode == HttpStatusCode.PartialContent && partLength > 0;
                var contentLength = response.Content.Headers.ContentLength;
                long? totalBytes = contentRange?.Length
                    ?? (contentLength is { } length
                        ? isResume ? length + partLength : length
                        : null);

                if (!segmentedTried
                    && !isResume
                    && totalBytes is >= DownloadConcurrency.HttpSegmentThresholdBytes)
                {
                    segmentedTried = true;
                    var seeded = await _segmented.TryDownloadAsync(
                        layout,
                        uri,
                        totalBytes.Value,
                        response.Headers.ETag?.ToString(),
                        response.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture),
                        progress,
                        cancellationToken).ConfigureAwait(false);
                    if (seeded)
                    {
                        await LogAsync(
                            LogLevel.Information,
                            "image.transfer.segmented",
                            new Dictionary<string, object?>
                            {
                                ["threads"] = DownloadConcurrency.DetectParallelism(),
                                ["totalBytes"] = totalBytes
                            }).ConfigureAwait(false);
                        return;
                    }

                    // 服务器不支持 Range 或分段不可用：释放当前响应，重新发起单连接下载。
                    continue;
                }

                state = new IncomingTransferState(
                    TotalBytes: totalBytes,
                    ETag: response.Headers.ETag?.ToString(),
                    LastModified: response.Content.Headers.LastModified?.ToString(
                        "R",
                        CultureInfo.InvariantCulture));

                await ImageTransferStateStore.WriteAsync(layout.StatePath, state, cancellationToken)
                    .ConfigureAwait(false);
                await LogAsync(
                    LogLevel.Information,
                    isResume ? "image.transfer.resumed" : "image.transfer.started",
                    new Dictionary<string, object?>
                    {
                        ["offset"] = isResume ? partLength : 0,
                        ["totalBytes"] = totalBytes
                    }).ConfigureAwait(false);

                progress?.Report(new ImageTransferProgress(
                    "下载",
                    isResume ? partLength : 0,
                    totalBytes,
                    isResume ? "从断点继续下载。" : "开始下载。"));

                await using var contentStream = await response.Content
                    .ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var destination = new FileStream(
                    layout.PartPath,
                    isResume ? FileMode.Append : FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    _bufferSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                await CopyStreamAsync(
                    contentStream,
                    destination,
                    isResume ? partLength : 0,
                    totalBytes,
                    "下载",
                    progress,
                    cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        throw new ImageAcquisitionException("HTTP 下载失败：服务器拒绝了断点范围。");
    }

    private async Task CopyStreamAsync(
        Stream source,
        Stream destination,
        long initialBytes,
        long? totalBytes,
        string stage,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(_bufferSize);
        var stopwatch = Stopwatch.StartNew();
        var lastReportMilliseconds = 0L;
        var transferred = initialBytes;

        try
        {
            while (true)
            {
                var read = await source.ReadAsync(
                    buffer.AsMemory(0, _bufferSize),
                    cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                await destination.WriteAsync(
                    buffer.AsMemory(0, read),
                    cancellationToken).ConfigureAwait(false);
                transferred += read;

                if (progress is not null)
                {
                    var elapsed = stopwatch.ElapsedMilliseconds;
                    if (transferred == totalBytes || elapsed - lastReportMilliseconds >= 250)
                    {
                        progress.Report(new ImageTransferProgress(stage, transferred, totalBytes));
                        lastReportMilliseconds = elapsed;
                    }
                }
            }

            progress?.Report(new ImageTransferProgress(stage, transferred, totalBytes, "传输完成。"));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private Task LogAsync(
        LogLevel level,
        string message,
        IReadOnlyDictionary<string, object?>? properties = null,
        string? exception = null)
        => _logger?.LogAsync(
            LogEntry.Create(level, message, null, properties, exception),
            CancellationToken.None) ?? Task.CompletedTask;
}
