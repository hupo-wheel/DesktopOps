using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Images.P2P;

/// <summary>Aria2 Next BitTorrent 下载器配置。</summary>
/// <param name="ExecutablePath">aria2-next.exe 路径。</param>
/// <param name="NoProgressTimeout">无下载进度超时。</param>
/// <param name="StartupTimeout">RPC 启动超时。</param>
/// <param name="PollInterval">状态轮询间隔。</param>
public sealed record Aria2NextTorrentOptions(
    string ExecutablePath,
    TimeSpan? NoProgressTimeout = null,
    TimeSpan? StartupTimeout = null,
    TimeSpan? PollInterval = null);

/// <summary>
/// 基于 Aria2 Next 子进程与本地 JSON-RPC 的 BitTorrent 下载器。
/// 可执行文件缺失或启动失败时回退到 MonoTorrent 下载器。
/// </summary>
public sealed class Aria2NextBitTorrentImageDownloader : IBitTorrentImageDownloader
{
    private static readonly TimeSpan DefaultNoProgressTimeout = TimeSpan.FromSeconds(120);
    private readonly Aria2NextTorrentOptions _options;
    private readonly IProcessRunner _processRunner;
    private readonly string _trackersManifestPath;
    private readonly IBitTorrentImageDownloader? _fallback;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建 Aria2 Next BitTorrent 下载器。</summary>
    /// <param name="options">下载器配置。</param>
    /// <param name="processRunner">外部进程执行器。</param>
    /// <param name="trackersManifestPath">公共 Tracker 清单路径（trackers.yaml）。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    /// <param name="fallback">aria2-next 不可用时的回退下载器（可选）。</param>
    public Aria2NextBitTorrentImageDownloader(
        Aria2NextTorrentOptions options,
        IProcessRunner processRunner,
        string trackersManifestPath,
        IStructuredLogger? logger = null,
        IBitTorrentImageDownloader? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(processRunner);
        _options = options;
        _processRunner = processRunner;
        _trackersManifestPath = trackersManifestPath ?? string.Empty;
        _logger = logger;
        _fallback = fallback;
    }

    /// <inheritdoc />
    public async Task DownloadAsync(
        P2PDownloadRequest request,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(_options.ExecutablePath) || !File.Exists(_options.ExecutablePath))
        {
            await RunFallbackAsync(request, progress, "未找到 aria2-next 可执行文件。", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        try
        {
            await DownloadWithAria2Async(request, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (Aria2UnavailableException exception)
        {
            await RunFallbackAsync(request, progress, exception.Message, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RunFallbackAsync(
        P2PDownloadRequest request,
        IProgress<ImageTransferProgress>? progress,
        string reason,
        CancellationToken cancellationToken)
    {
        if (_fallback is null)
        {
            throw new ImageAcquisitionException("aria2-next BitTorrent 下载组件不可用：" + reason);
        }

        await LogAsync(
            LogLevel.Warning,
            "bt.aria2.unavailable",
            new Dictionary<string, object?> { ["reason"] = reason }).ConfigureAwait(false);
        await _fallback.DownloadAsync(request, progress, cancellationToken).ConfigureAwait(false);
    }

    private async Task DownloadWithAria2Async(
        P2PDownloadRequest request,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        var location = request.Location.Trim();
        var trackers = TorrentTrackerList.Load(_trackersManifestPath);
        string? magnetLocation = null;
        string? torrentUri = null;
        string? torrentBase64 = null;
        if (P2PLinkParser.TryParseMagnet(location, out var parsed) && parsed is not null)
        {
            magnetLocation = TorrentTrackerList.AppendMissing(location, parsed.Trackers, trackers);
        }
        else
        {
            var source = P2PLinkParser.GetTorrentFileSource(location)
                ?? throw new ImageAcquisitionException("BT 链接格式无效。");
            if (Uri.TryCreate(source, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                torrentUri = uri.AbsoluteUri;
            }
            else
            {
                if (!File.Exists(source))
                {
                    throw new ImageAcquisitionException($"找不到 .torrent 种子文件：{source}");
                }

                var bytes = await File.ReadAllBytesAsync(source, cancellationToken).ConfigureAwait(false);
                torrentBase64 = Convert.ToBase64String(bytes);
            }
        }

        var destinationPath = Path.GetFullPath(request.DestinationPath);
        var destinationDirectory = Path.GetDirectoryName(destinationPath)
            ?? throw new ImageAcquisitionException("BitTorrent 下载目标路径无效。");
        Directory.CreateDirectory(destinationDirectory);
        Directory.CreateDirectory(request.WorkingDirectory);
        var stateDirectory = Path.Combine(request.WorkingDirectory, "state");
        Directory.CreateDirectory(stateDirectory);

        var port = Aria2NextRpc.ReserveLoopbackPort();
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var configPath = Path.Combine(request.WorkingDirectory, $"aria2-bt-{Guid.NewGuid():N}.conf");
        var connections = DownloadConcurrency.DetectPeerConnections();
        var config = Aria2NextTorrentRpc.BuildConfig(port, secret, connections);
        await File.WriteAllTextAsync(configPath, config, new UTF8Encoding(false), cancellationToken)
            .ConfigureAwait(false);

        var arguments = Aria2NextTorrentRpc.BuildArguments(configPath, stateDirectory);
        using var processCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var processTask = StartProcess(request, arguments, processCts.Token);
        using var rpcHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var rpc = new Aria2RpcClient(rpcHttp, new Uri($"http://127.0.0.1:{port}/jsonrpc"), secret);

        try
        {
            await WaitForRpcReadyAsync(rpc, processTask, cancellationToken).ConfigureAwait(false);
            await LogAsync(
                LogLevel.Information,
                "bt.aria2.started",
                new Dictionary<string, object?>
                {
                    ["sourceKind"] = magnetLocation is not null ? "magnet" : torrentUri is not null ? "torrentUri" : "torrentFile",
                    ["trackerCount"] = trackers.Count,
                    ["connections"] = connections
                }).ConfigureAwait(false);

            var options = new JsonObject
            {
                ["dir"] = destinationDirectory,
                ["continue"] = "true",
                ["allow-overwrite"] = "true",
                ["auto-file-renaming"] = "false"
            };
            if (trackers.Count > 0 && magnetLocation is null)
            {
                options["bt-tracker"] = string.Join(",", trackers);
            }

            JsonElement gidResult;
            if (magnetLocation is not null)
            {
                gidResult = await rpc.CallAsync(
                    "aria2.addUri",
                    new JsonArray
                    {
                        new JsonArray(JsonValue.Create(magnetLocation)),
                        options
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            else if (torrentUri is not null)
            {
                gidResult = await rpc.CallAsync(
                    "aria2.addUri",
                    new JsonArray
                    {
                        new JsonArray(JsonValue.Create(torrentUri)),
                        options
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                gidResult = await rpc.CallAsync(
                    "aria2.addTorrent",
                    new JsonArray
                    {
                        JsonValue.Create(torrentBase64),
                        new JsonArray(),
                        options
                    },
                    cancellationToken).ConfigureAwait(false);
            }

            var gid = gidResult.GetString();
            if (string.IsNullOrWhiteSpace(gid))
            {
                throw new ImageAcquisitionException("aria2-next 未返回 BitTorrent 任务标识。");
            }

            await PollUntilCompletedAsync(rpc, gid, destinationPath, destinationDirectory, progress, cancellationToken)
                .ConfigureAwait(false);
            TryDeleteDirectory(request.WorkingDirectory);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Aria2UnavailableException)
        {
            throw;
        }
        catch (ImageAcquisitionException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is HttpRequestException
                or IOException
                or JsonException
                or TimeoutException)
        {
            throw new ImageAcquisitionException("aria2-next BitTorrent 下载失败：" + exception.Message, exception);
        }
        finally
        {
            await StopAsync(rpc, processCts, processTask).ConfigureAwait(false);
            TryDeleteFile(configPath);
        }
    }

    private Task<ProcessResult> StartProcess(
        P2PDownloadRequest request,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        try
        {
            return _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = _options.ExecutablePath,
                    Arguments = arguments,
                    WorkingDirectory = request.WorkingDirectory,
                    OutputEncoding = Encoding.UTF8
                },
                cancellationToken);
        }
        catch (Exception exception) when (
            exception is Win32Exception or InvalidOperationException or IOException)
        {
            return Task.FromException<ProcessResult>(
                new Aria2UnavailableException("aria2-next 启动失败：" + exception.Message, exception));
        }
    }

    private async Task WaitForRpcReadyAsync(
        Aria2RpcClient rpc,
        Task<ProcessResult> processTask,
        CancellationToken cancellationToken)
    {
        var startupTimeout = _options.StartupTimeout ?? TimeSpan.FromSeconds(10);
        using var startupCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        startupCts.CancelAfter(startupTimeout);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (processTask.IsCompleted)
            {
                throw await CreateUnavailableFromProcessAsync(processTask).ConfigureAwait(false);
            }

            if (startupCts.IsCancellationRequested)
            {
                throw new Aria2UnavailableException("aria2-next RPC 启动超时。");
            }

            try
            {
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(startupCts.Token);
                attemptCts.CancelAfter(TimeSpan.FromSeconds(2));
                await rpc.CallAsync("aria2.getVersion", null, attemptCts.Token).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // 单次探测超时或总启动超时，循环顶部统一处理。
            }
            catch (Exception exception) when (
                exception is HttpRequestException or IOException or JsonException)
            {
                // 进程尚未监听端口，继续探测。
            }

            try
            {
                await Task.Delay(200, startupCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new Aria2UnavailableException("aria2-next RPC 启动超时。");
            }
        }
    }

    private static async Task<Aria2UnavailableException> CreateUnavailableFromProcessAsync(Task<ProcessResult> processTask)
    {
        try
        {
            var result = await processTask.ConfigureAwait(false);
            return new Aria2UnavailableException(
                $"aria2-next 启动失败（退出码 {result.ExitCode}）：{ProcessOutput.Snippet(result.StandardError, result.StandardOutput)}");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new Aria2UnavailableException("aria2-next 启动失败：" + exception.Message, exception);
        }
    }

    private async Task PollUntilCompletedAsync(
        Aria2RpcClient rpc,
        string gid,
        string destinationPath,
        string destinationDirectory,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        var pollInterval = _options.PollInterval ?? TimeSpan.FromMilliseconds(500);
        var noProgressTimeout = _options.NoProgressTimeout ?? DefaultNoProgressTimeout;
        var lastCompleted = 0L;
        var lastProgressAt = Stopwatch.StartNew();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var statusElement = await rpc.CallAsync(
                "aria2.tellStatus",
                new JsonArray(JsonValue.Create(gid)),
                cancellationToken).ConfigureAwait(false);
            var status = Aria2TorrentStatus.Parse(statusElement);
            if (status.CompletedLength > lastCompleted)
            {
                lastCompleted = status.CompletedLength;
                lastProgressAt.Restart();
            }

            if (status.State == "complete")
            {
                if (!string.IsNullOrWhiteSpace(status.FollowedByGid))
                {
                    // 磁力链接先完成元数据任务，后续下载由 followedBy 指向的新任务执行。
                    gid = status.FollowedByGid;
                    lastCompleted = 0;
                    lastProgressAt.Restart();
                    await Task.Delay(pollInterval, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var downloadedPath = ResolveDownloadedFile(status.FilePath, destinationDirectory);
                if (downloadedPath is null)
                {
                    throw new ImageAcquisitionException("aria2-next 报告下载完成但未找到输出文件。");
                }

                MoveToDestination(downloadedPath, destinationPath);
                var info = new FileInfo(destinationPath);
                progress?.Report(new ImageTransferProgress("下载", info.Length, info.Length, "BitTorrent 下载完成。"));
                await LogAsync(
                    LogLevel.Information,
                    "bt.aria2.completed",
                    new Dictionary<string, object?>
                    {
                        ["sizeBytes"] = info.Length,
                        ["connections"] = status.Connections
                    }).ConfigureAwait(false);
                return;
            }

            if (status.State is "error" or "removed")
            {
                var detail = string.IsNullOrWhiteSpace(status.ErrorMessage)
                    ? status.State
                    : status.ErrorMessage;
                throw new ImageAcquisitionException(
                    $"aria2-next BitTorrent 下载失败（{status.ErrorCode ?? status.State}）：{detail}");
            }

            if (status.TotalLength > 0)
            {
                progress?.Report(new ImageTransferProgress(
                    "下载",
                    status.CompletedLength,
                    status.TotalLength,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} 个连接 · {1}/s",
                        status.Connections,
                        FormatRate(status.DownloadSpeed))));
            }
            else
            {
                progress?.Report(new ImageTransferProgress("下载", 0, null, "正在通过 Tracker 与 DHT 获取种子元数据…"));
            }

            if (lastProgressAt.Elapsed >= noProgressTimeout)
            {
                await LogAsync(
                    LogLevel.Warning,
                    "bt.aria2.no-progress",
                    new Dictionary<string, object?>
                    {
                        ["connections"] = status.Connections,
                        ["seeders"] = status.Seeders,
                        ["completedLength"] = status.CompletedLength
                    }).ConfigureAwait(false);
                var phase = status.TotalLength > 0 ? "下载" : "获取种子元数据";
                throw new ImageAcquisitionException(string.Format(
                    CultureInfo.InvariantCulture,
                    "BitTorrent {0}超时：{1:F0} 秒内无进度（连接 {2}，做种 {3}）。请稍后重试或更换镜像源。",
                    phase,
                    noProgressTimeout.TotalSeconds,
                    status.Connections,
                    status.Seeders));
            }

            await Task.Delay(pollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string? ResolveDownloadedFile(string? reportedPath, string destinationDirectory)
    {
        if (!string.IsNullOrWhiteSpace(reportedPath) && File.Exists(reportedPath))
        {
            return reportedPath;
        }

        try
        {
            return Directory.EnumerateFiles(destinationDirectory)
                .Where(path => !path.EndsWith(".aria2", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void MoveToDestination(string sourcePath, string destinationPath)
    {
        if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destinationPath), StringComparison.OrdinalIgnoreCase))
        {
            return;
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
        => bytesPerSecond >= 1024 * 1024
            ? string.Format(CultureInfo.InvariantCulture, "{0:F1} MB", bytesPerSecond / (1024d * 1024d))
            : string.Format(CultureInfo.InvariantCulture, "{0:F0} KB", bytesPerSecond / 1024d);

    private static async Task StopAsync(
        Aria2RpcClient rpc,
        CancellationTokenSource processCts,
        Task<ProcessResult> processTask)
    {
        try
        {
            using var shutdownCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await rpc.CallAsync("aria2.forceShutdown", null, shutdownCts.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 进程可能已退出或 RPC 不可用，后面直接取消进程树。
        }

        try
        {
            await processTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            return;
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 启动失败等异常在下载阶段已处理，这里只负责收尾。
        }

        processCts.Cancel();
        try
        {
            await processTask.ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
    }

    private static void TryDeleteFile(string path)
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

    private Task LogAsync(
        LogLevel level,
        string message,
        IReadOnlyDictionary<string, object?>? properties = null,
        string? exception = null)
        => _logger?.LogAsync(
            LogEntry.Create(level, message, null, properties, exception),
            CancellationToken.None) ?? Task.CompletedTask;
}

/// <summary>aria2-next BitTorrent 配置与参数辅助。</summary>
internal static class Aria2NextTorrentRpc
{
    internal static string BuildConfig(int rpcPort, string rpcSecret, int maxConnections)
    {
        var builder = new StringBuilder();
        builder.AppendLine("enable-rpc=true");
        builder.AppendLine("rpc-listen-all=false");
        builder.Append("rpc-listen-port=").AppendLine(rpcPort.ToString(CultureInfo.InvariantCulture));
        builder.Append("rpc-secret=").AppendLine(rpcSecret);
        builder.AppendLine("enable-dht=true");
        builder.AppendLine("enable-peer-exchange=true");
        builder.AppendLine("bt-enable-lpd=false");
        builder.AppendLine("seed-time=0");
        builder.AppendLine("bt-save-metadata=false");
        builder.AppendLine("max-concurrent-downloads=1");
        builder.Append("bt-max-peers=").AppendLine(maxConnections.ToString(CultureInfo.InvariantCulture));
        builder.AppendLine("quiet=true");
        builder.AppendLine("summary-interval=0");
        return builder.ToString();
    }

    internal static IReadOnlyList<string> BuildArguments(string configPath, string stateDirectory)
        =>
        [
            $"--conf-path={configPath}",
            $"--state-dir={stateDirectory}",
            "--summary-interval=0",
            "--quiet=true"
        ];
}

/// <summary>aria2.tellStatus 返回的 BitTorrent 状态。</summary>
internal sealed record Aria2TorrentStatus(
    string State,
    long CompletedLength,
    long TotalLength,
    long DownloadSpeed,
    int Connections,
    int Seeders,
    string? FollowedByGid,
    string? FilePath,
    string? ErrorCode,
    string? ErrorMessage)
{
    internal static Aria2TorrentStatus Parse(JsonElement status)
    {
        var files = status.TryGetProperty("files", out var filesElement)
            && filesElement.ValueKind == JsonValueKind.Array
            ? filesElement
            : default;
        string? filePath = null;
        if (files.ValueKind == JsonValueKind.Array)
        {
            foreach (var file in files.EnumerateArray())
            {
                if (file.TryGetProperty("path", out var pathElement) && pathElement.ValueKind == JsonValueKind.String)
                {
                    filePath = pathElement.GetString();
                    if (!string.IsNullOrWhiteSpace(filePath))
                    {
                        break;
                    }
                }
            }
        }

        string? followedBy = null;
        if (status.TryGetProperty("followedBy", out var followedElement)
            && followedElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in followedElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    followedBy = item.GetString();
                    break;
                }
            }
        }

        return new Aria2TorrentStatus(
            State: ReadString(status, "status") ?? "unknown",
            CompletedLength: ReadInt64(status, "completedLength"),
            TotalLength: ReadInt64(status, "totalLength"),
            DownloadSpeed: ReadInt64(status, "downloadSpeed"),
            Connections: ReadInt32(status, "connections"),
            Seeders: ReadInt32(status, "numSeeders"),
            FollowedByGid: string.IsNullOrWhiteSpace(followedBy) ? null : followedBy,
            FilePath: filePath,
            ErrorCode: ReadString(status, "errorCode"),
            ErrorMessage: ReadString(status, "errorMessage"));
    }

    private static string? ReadString(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(propertyName, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    private static long ReadInt64(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(propertyName, out var value))
        {
            return 0;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
        {
            return number;
        }

        return value.ValueKind == JsonValueKind.String
            && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 0;
    }

    private static int ReadInt32(JsonElement element, string propertyName)
        => (int)Math.Clamp(ReadInt64(element, propertyName), int.MinValue, int.MaxValue);
}
