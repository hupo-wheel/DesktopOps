using System.Buffers;
using System.Security.Cryptography;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Software;

namespace DesktopOps.Infrastructure.Tools;

/// <summary>小工具安装包下载请求。</summary>
/// <param name="ToolId">工具标识（缓存子目录）。</param>
/// <param name="DisplayName">显示名称（日志/进度）。</param>
/// <param name="Url">官方 HTTPS 下载地址。</param>
/// <param name="FileName">保存文件名。</param>
/// <param name="Sha256">期望 SHA256（64 位十六进制）。</param>
/// <param name="Policy">选路策略（可为空）。</param>
public sealed record ToolDownloadRequest(
    string ToolId,
    string DisplayName,
    string Url,
    string FileName,
    string Sha256,
    RoutePolicySection? Policy = null);

/// <summary>小工具安装包下载结果。</summary>
/// <param name="FilePath">已校验的本地文件路径。</param>
/// <param name="RouteId">胜出线路 id。</param>
/// <param name="RouteReason">选路说明。</param>
/// <param name="FromCache">是否复用本地缓存。</param>
public sealed record ToolDownloadOutcome(string FilePath, string RouteId, string RouteReason, bool FromCache);

/// <summary>小工具安装包下载异常。</summary>
public sealed class ToolDownloadException : Exception
{
    public ToolDownloadException(string message)
        : base(message)
    {
    }

    public ToolDownloadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>小工具安装包下载抽象。</summary>
public interface IToolArtifactDownloader
{
    /// <summary>经加权选路下载并校验安装包；幂等复用已校验缓存。</summary>
    Task<ToolDownloadOutcome> DownloadAsync(
        ToolDownloadRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 小工具安装包下载器：复用 SoftwareDownloadRouting 的 BGP 风格选路器（延迟 + 吞吐加权）
/// 与 routePolicy.githubMirrors 镜像策略，单包 SHA256 校验后落盘缓存。
/// </summary>
public sealed class ToolArtifactDownloader : IToolArtifactDownloader
{
    private readonly HttpClient _httpClient;
    private readonly IDownloadRouteSelector _routeSelector;
    private readonly string _cacheRoot;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建下载器。</summary>
    public ToolArtifactDownloader(
        HttpClient httpClient,
        IDownloadRouteSelector routeSelector,
        string cacheRoot,
        IStructuredLogger? logger = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _routeSelector = routeSelector ?? throw new ArgumentNullException(nameof(routeSelector));
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRoot);
        _cacheRoot = Path.GetFullPath(cacheRoot);
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<ToolDownloadOutcome> DownloadAsync(
        ToolDownloadRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ToolDownloadException("下载地址必须是 HTTPS 绝对地址。");
        }

        var candidates = DownloadCandidateBuilder.Build(uri, request.Policy);
        var choice = await _routeSelector.SelectAsync(candidates, request.Policy, cancellationToken).ConfigureAwait(false);
        await LogAsync("tools.download.route", new Dictionary<string, object?>
        {
            ["toolId"] = request.ToolId,
            ["reason"] = choice.Reason,
            ["winner"] = choice.RankedCandidates[0].Id,
            ["candidateCount"] = choice.RankedCandidates.Count
        }).ConfigureAwait(false);

        var directory = Path.Combine(_cacheRoot, request.ToolId);
        Directory.CreateDirectory(directory);
        var finalPath = Path.Combine(directory, request.FileName);
        if (File.Exists(finalPath) && new FileInfo(finalPath).Length > 0
            && string.Equals(await ComputeSha256Async(finalPath, cancellationToken).ConfigureAwait(false), request.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            progress?.Report(100);
            return new ToolDownloadOutcome(finalPath, "cache", choice.Reason, true);
        }

        Exception? lastError = null;
        foreach (var candidate in choice.RankedCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var partPath = finalPath + ".part";
            TryDelete(partPath);
            try
            {
                await DownloadCandidateAsync(candidate.Uri, partPath, request, progress, cancellationToken).ConfigureAwait(false);
                var actual = await ComputeSha256Async(partPath, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(actual, request.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(partPath);
                    throw new ToolDownloadException(
                        $"安装包 SHA256 校验失败：期望 {request.Sha256}，实际 {actual}。");
                }

                File.Move(partPath, finalPath, overwrite: true);
                progress?.Report(100);
                await LogAsync("tools.download.completed", new Dictionary<string, object?>
                {
                    ["toolId"] = request.ToolId,
                    ["route"] = candidate.Id,
                    ["file"] = request.FileName
                }).ConfigureAwait(false);
                return new ToolDownloadOutcome(finalPath, candidate.Id, choice.Reason, false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or ToolDownloadException or UnauthorizedAccessException)
            {
                lastError = exception;
                await LogAsync("tools.download.candidate-failed", new Dictionary<string, object?>
                {
                    ["toolId"] = request.ToolId,
                    ["route"] = candidate.Id,
                    ["error"] = exception.Message
                }).ConfigureAwait(false);
            }
        }

        throw new ToolDownloadException(
            $"“{request.DisplayName}”全部下载线路失败：{lastError?.Message ?? "未知错误"}",
            lastError ?? new IOException("下载失败"));
    }

    private async Task DownloadCandidateAsync(
        Uri uri,
        string partPath,
        ToolDownloadRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, uri);
        message.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        using var response = await _httpClient.SendAsync(
            message,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new ToolDownloadException($"下载失败：HTTP {(int)response.StatusCode}（{uri.Host}）。");
        }

        var total = response.Content.Headers.ContentLength;
        progress?.Report(0);
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        await using var destination = new FileStream(
            partPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        long written = 0;
        try
        {
            while (true)
            {
                var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                written += read;
                if (total is > 0)
                {
                    progress?.Report(Math.Clamp(written / (double)total.Value * 100d, 0, 100));
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            1024 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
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
            // 清临时文件失败不阻断。
        }
    }

    private Task LogAsync(string message, IReadOnlyDictionary<string, object?> properties)
        => _logger?.LogAsync(LogEntry.Create(LogLevel.Information, message, null, properties), CancellationToken.None)
            ?? Task.CompletedTask;
}
