using System.Buffers;
using System.Security.Cryptography;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Images.P2P;

namespace DesktopOps.Infrastructure.Images;

/// <summary>镜像获取、SHA256 校验与按哈希缓存的实现。</summary>
public sealed class ImageAcquisitionService : IImageAcquisitionService
{
    private readonly string _cacheRoot;
    private readonly IStructuredLogger? _logger;
    private readonly int _bufferSize;
    private readonly ImageTransferOperations _transferOperations;

    /// <summary>创建镜像获取服务。</summary>
    /// <param name="options">缓存选项。</param>
    /// <param name="httpClient">HTTP 客户端。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    /// <param name="torrentDownloader">BitTorrent 下载器（可选）。</param>
    /// <param name="ed2kDownloader">ED2K 下载器（可选）。</param>
    public ImageAcquisitionService(
        ImageCacheOptions options,
        HttpClient httpClient,
        IStructuredLogger? logger = null,
        IBitTorrentImageDownloader? torrentDownloader = null,
        IEd2kImageDownloader? ed2kDownloader = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(httpClient);
        if (string.IsNullOrWhiteSpace(options.CacheRoot))
        {
            throw new ArgumentException("缓存根目录不能为空。", nameof(options));
        }

        if (options.BufferSize < 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "缓冲区至少为 4096 字节。");
        }

        _cacheRoot = Path.GetFullPath(options.CacheRoot);
        _logger = logger;
        _bufferSize = options.BufferSize;
        _transferOperations = new ImageTransferOperations(
            httpClient,
            _bufferSize,
            logger,
            torrentDownloader,
            ed2kDownloader);
    }

    /// <inheritdoc />
    public string CacheRoot => _cacheRoot;

    /// <inheritdoc />
    public async Task<CachedImage> AcquireAsync(
        ImageSourceDescriptor source,
        IProgress<ImageTransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        var validationErrors = ImageSourceValidator.Validate(source);
        if (validationErrors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", validationErrors), nameof(source));
        }

        ImageHash.TryNormalize(source.ExpectedSha256, out var expectedSha256);
        var safeDisplay = ImageSourceDisplay.GetSafeDisplay(source);
        var layout = new ImageCacheLayout(_cacheRoot, source);
        Directory.CreateDirectory(layout.IncomingDirectory);
        Directory.CreateDirectory(layout.ObjectsDirectory);

        var properties = new Dictionary<string, object?>
        {
            ["sourceKind"] = source.Kind.ToString(),
            ["source"] = safeDisplay,
            ["expectedSha256"] = expectedSha256.Length > 0 ? expectedSha256 : null
        };

        await LogAsync(LogLevel.Information, "image.acquire.started", properties).ConfigureAwait(false);

        try
        {
            if (expectedSha256.Length > 0)
            {
                var cached = await FindCachedAsync(layout, expectedSha256, source, safeDisplay, cancellationToken)
                    .ConfigureAwait(false);
                if (cached is not null)
                {
                    await LogAsync(
                        LogLevel.Information,
                        "image.cache.reused",
                        new Dictionary<string, object?>(properties)
                        {
                            ["sha256"] = expectedSha256,
                            ["sizeBytes"] = cached.SizeBytes
                        }).ConfigureAwait(false);
                    return cached;
                }
            }

            await _transferOperations.TransferAsync(layout, source, progress, cancellationToken)
                .ConfigureAwait(false);
            var actualSha256 = await ComputeSha256Async(layout.PartPath, progress, cancellationToken)
                .ConfigureAwait(false);

            if (expectedSha256.Length > 0
                && !string.Equals(actualSha256, expectedSha256, StringComparison.Ordinal))
            {
                ImageTransferStateStore.DeleteAll(layout);
                await LogAsync(
                    LogLevel.Error,
                    "image.hash.mismatch",
                    new Dictionary<string, object?>(properties)
                    {
                        ["actualSha256"] = actualSha256
                    }).ConfigureAwait(false);
                throw new ImageHashMismatchException(expectedSha256, actualSha256);
            }

            var result = await StoreAsync(layout, actualSha256, source, safeDisplay, cancellationToken)
                .ConfigureAwait(false);

            await LogAsync(
                LogLevel.Information,
                "image.acquire.completed",
                new Dictionary<string, object?>(properties)
                {
                    ["sha256"] = actualSha256,
                    ["sizeBytes"] = result.SizeBytes,
                    ["deduplicated"] = result.Deduplicated
                }).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException)
        {
            await LogAsync(LogLevel.Warning, "image.acquire.cancelled", properties).ConfigureAwait(false);
            throw;
        }
        catch (ImageAcquisitionException exception)
        {
            await LogAsync(
                LogLevel.Error,
                "image.acquire.failed",
                properties,
                exception.Message).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or HttpRequestException
                or NotSupportedException)
        {
            await LogAsync(
                LogLevel.Error,
                "image.acquire.failed",
                properties,
                "镜像获取失败，请检查源地址、访问权限和缓存目录。").ConfigureAwait(false);
            throw new ImageAcquisitionException(
                "镜像获取失败，请检查源地址、访问权限和缓存目录。",
                exception);
        }
    }

    private async Task<string> ComputeSha256Async(
        string filePath,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        var fileInfo = new FileInfo(filePath);
        progress?.Report(new ImageTransferProgress("校验", 0, fileInfo.Length, "正在计算 SHA256。"));

        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            _bufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(_bufferSize);

        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(
                    buffer.AsMemory(0, _bufferSize),
                    cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                hash.AppendData(buffer, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        var result = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        progress?.Report(new ImageTransferProgress(
            "校验",
            fileInfo.Length,
            fileInfo.Length,
            "SHA256 校验完成。"));
        return result;
    }

    private async Task<CachedImage?> FindCachedAsync(
        ImageCacheLayout layout,
        string sha256,
        ImageSourceDescriptor source,
        string safeDisplay,
        CancellationToken cancellationToken)
    {
        var objectDirectory = layout.GetObjectDirectory(sha256);
        if (!Directory.Exists(objectDirectory))
        {
            return null;
        }

        foreach (var path in Directory.EnumerateFiles(objectDirectory))
        {
            var fileInfo = new FileInfo(path);
            if (fileInfo.Length == 0)
            {
                continue;
            }

            var actual = await ComputeSha256Async(path, null, cancellationToken).ConfigureAwait(false);
            if (string.Equals(actual, sha256, StringComparison.Ordinal))
            {
                return new CachedImage(
                    path,
                    Path.GetFileName(path),
                    fileInfo.Length,
                    sha256,
                    source.Kind,
                    safeDisplay,
                    Deduplicated: true);
            }
        }

        return null;
    }

    private async Task<CachedImage> StoreAsync(
        ImageCacheLayout layout,
        string sha256,
        ImageSourceDescriptor source,
        string safeDisplay,
        CancellationToken cancellationToken)
    {
        var existing = await FindCachedAsync(layout, sha256, source, safeDisplay, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            ImageTransferStateStore.DeleteAll(layout);
            return existing;
        }

        var finalPath = layout.GetObjectPath(sha256);
        Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);
        File.Move(layout.PartPath, finalPath, overwrite: true);
        ImageTransferStateStore.TryDeleteFile(layout.StatePath);

        var fileInfo = new FileInfo(finalPath);
        return new CachedImage(
            finalPath,
            Path.GetFileName(finalPath),
            fileInfo.Length,
            sha256,
            source.Kind,
            safeDisplay,
            Deduplicated: false);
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
