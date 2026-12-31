using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using DesktopOps.Core.Images;
using DesktopOps.Infrastructure.Images.P2P;

namespace DesktopOps.Infrastructure.Images;

/// <summary>IDM 风格的多线程 HTTP Range 分段下载（按核心数自适应并发并控制上限）。</summary>
internal sealed class HttpSegmentedDownloader
{
    private const long MinimumSegmentBytes = 4L * 1024 * 1024;
    private readonly HttpClient _httpClient;

    public HttpSegmentedDownloader(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    /// <summary>镜像下载入口：兼容原有 ImageCacheLayout 调用。</summary>
    public Task<bool> TryDownloadAsync(
        ImageCacheLayout layout,
        Uri uri,
        long totalBytes,
        string? etag,
        string? lastModified,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
        => TryDownloadAsync(
            layout.PartPath,
            layout.IncomingDirectory,
            uri,
            totalBytes,
            etag,
            lastModified,
            progress,
            cancellationToken);

    /// <summary>尝试多线程分段下载任意文件；服务器不支持 Range 时返回 false 并保留原响应供单线程回退。</summary>
    public async Task<bool> TryDownloadAsync(
        string partPath,
        string? directory,
        Uri uri,
        long totalBytes,
        string? etag,
        string? lastModified,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        var parallelism = DownloadConcurrency.DetectParallelism();
        if (parallelism < 2 || totalBytes < DownloadConcurrency.HttpSegmentThresholdBytes)
        {
            return false;
        }

        var segmentCount = (int)Math.Clamp(totalBytes / MinimumSegmentBytes, 1, parallelism);
        if (segmentCount < 2)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var segmentLength = totalBytes / segmentCount;
        var segmentFiles = new List<string>(segmentCount);
        var segmentBytes = new long[segmentCount];
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var lastReport = 0L;

        void Report(bool force, string? message = null)
        {
            if (progress is null)
            {
                return;
            }

            var now = stopwatch.ElapsedMilliseconds;
            if (!force && now - lastReport < 250)
            {
                return;
            }

            lastReport = now;
            var bytes = Interlocked.Read(ref segmentBytes[0]);
            for (var i = 1; i < segmentBytes.Length; i++)
            {
                bytes += Interlocked.Read(ref segmentBytes[i]);
            }

            progress.Report(new ImageTransferProgress(
                "下载",
                bytes,
                totalBytes,
                message ?? string.Format(CultureInfo.InvariantCulture, "{0} 线程分段下载", segmentCount)));
        }

        for (var i = 0; i < segmentCount; i++)
        {
            segmentFiles.Add(partPath + ".seg" + i.ToString(CultureInfo.InvariantCulture));
            TryDelete(segmentFiles[i]);
        }

        try
        {
            Report(true, "正在准备多线程分段下载…");
            var unsupported = 0;
            var tasks = Enumerable.Range(0, segmentCount).Select(async index =>
            {
                try
                {
                    var start = (long)index * segmentLength;
                    var end = index == segmentCount - 1 ? totalBytes - 1 : start + segmentLength - 1;
                    await DownloadSegmentAsync(
                        uri,
                        start,
                        end,
                        segmentFiles[index],
                        etag,
                        lastModified,
                        bytes => Interlocked.Exchange(ref segmentBytes[index], bytes),
                        () => Report(false),
                        headers,
                        linked.Token).ConfigureAwait(false);
                }
                catch (SegmentUnsupportedException)
                {
                    Interlocked.Exchange(ref unsupported, 1);
                    linked.Cancel();
                }
                catch (OperationCanceledException) when (Volatile.Read(ref unsupported) == 1)
                {
                    // 其他分段因不支持 Range 而终止。
                }
            }).ToArray();
            await Task.WhenAll(tasks).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref unsupported) == 1)
            {
                foreach (var file in segmentFiles)
                {
                    TryDelete(file);
                }

                return false;
            }

            await MergeSegmentsAsync(segmentFiles, partPath, totalBytes, progress, cancellationToken)
                .ConfigureAwait(false);
            Report(true, "多线程分段下载完成。");
            foreach (var file in segmentFiles)
            {
                TryDelete(file);
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            linked.Cancel();
            foreach (var file in segmentFiles)
            {
                TryDelete(file);
            }

            throw;
        }
        catch
        {
            linked.Cancel();
            foreach (var file in segmentFiles)
            {
                TryDelete(file);
            }

            throw;
        }
    }

    private async Task DownloadSegmentAsync(
        Uri uri,
        long start,
        long end,
        string path,
        string? etag,
        string? lastModified,
        Action<long> reportBytes,
        Action report,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken cancellationToken)
    {
        var expectedLength = end - start + 1;
        Exception? lastError = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Range = new RangeHeaderValue(start, end);
                if (!string.IsNullOrWhiteSpace(etag ?? lastModified))
                {
                    request.Headers.TryAddWithoutValidation("If-Range", etag ?? lastModified);
                }

                if (headers is not null)
                {
                    foreach (var pair in headers)
                    {
                        request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
                    }
                }

                using var response = await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.PartialContent)
                {
                    throw new SegmentUnsupportedException();
                }

                var range = response.Content.Headers.ContentRange;
                if (range?.From is { } from && from != start)
                {
                    throw new ImageAcquisitionException("HTTP 分段范围与预期不一致。");
                }

                var length = response.Content.Headers.ContentLength;
                if (length is { } headerLength && headerLength > 0 && headerLength != expectedLength)
                {
                    throw new ImageAcquisitionException("HTTP 分段长度与预期不一致。");
                }

                await using var content = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var file = new FileStream(
                    path,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    DownloadConcurrency.StreamBufferBytes,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                var buffer = ArrayPool<byte>.Shared.Rent(DownloadConcurrency.StreamBufferBytes);
                var written = 0L;
                try
                {
                    while (true)
                    {
                        var read = await content.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                        if (read == 0)
                        {
                            break;
                        }

                        await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        written += read;
                        reportBytes(written);
                        report();
                        if (written > expectedLength)
                        {
                            throw new ImageAcquisitionException("HTTP 分段响应超过预期长度。");
                        }
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                if (written != expectedLength)
                {
                    throw new IOException("HTTP 分段数据不完整。");
                }

                reportBytes(expectedLength);
                report();
                return;
            }
            catch (SegmentUnsupportedException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or ImageAcquisitionException)
            {
                lastError = exception;
                if (responseIsRateLimited(exception) || attempt < 2)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), cancellationToken).ConfigureAwait(false);
                }
            }
        }

        throw new ImageAcquisitionException(
            "HTTP 分段下载失败：" + (lastError?.Message ?? "未知错误"),
            lastError);
    }

    private static bool responseIsRateLimited(Exception exception)
        => exception is HttpRequestException or ImageAcquisitionException;

    private static async Task MergeSegmentsAsync(
        IReadOnlyList<string> segmentFiles,
        string destinationPath,
        long totalBytes,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        await using var destination = new FileStream(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            DownloadConcurrency.StreamBufferBytes,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = ArrayPool<byte>.Shared.Rent(DownloadConcurrency.StreamBufferBytes);
        var merged = 0L;
        try
        {
            foreach (var file in segmentFiles)
            {
                await using var source = new FileStream(
                    file,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    DownloadConcurrency.StreamBufferBytes,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                while (true)
                {
                    var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    merged += read;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        if (merged != totalBytes)
        {
            throw new ImageAcquisitionException("HTTP 分段合并后的长度与预期不一致。");
        }

        progress?.Report(new ImageTransferProgress("下载", totalBytes, totalBytes, "分段合并完成。"));
    }

    private static void TryDelete(string path)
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
            // 清理临时分片失败忽略。
        }
    }

    private sealed class SegmentUnsupportedException : Exception
    {
    }
}
