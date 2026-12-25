using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Images.P2P;

/// <summary>Aria2 Next ED2K 下载器配置。</summary>
/// <param name="ExecutablePath">aria2-next.exe 路径。</param>
/// <param name="NodesFilePath">可选的 nodes.dat（Kad 引导节点）。</param>
/// <param name="NoProgressTimeout">无下载进度超时。</param>
/// <param name="StartupTimeout">RPC 启动超时。</param>
/// <param name="PollInterval">状态轮询间隔。</param>
public sealed record Aria2NextEd2kOptions(
    string ExecutablePath,
    string? NodesFilePath = null,
    TimeSpan? NoProgressTimeout = null,
    TimeSpan? StartupTimeout = null,
    TimeSpan? PollInterval = null,
    bool EnablePortMapping = true);

/// <summary>
/// 基于 Aria2 Next（原生 ED2K/Kad）子进程与本地 JSON-RPC 的 ED2K 下载器。
/// 可执行文件缺失或启动失败时回退到内置 ED2K 客户端。
/// </summary>
public sealed class Aria2NextEd2kImageDownloader : IEd2kImageDownloader
{
    private static readonly TimeSpan DefaultNoProgressTimeout = TimeSpan.FromSeconds(90);
    private readonly Aria2NextEd2kOptions _options;
    private readonly IProcessRunner _processRunner;
    private readonly string _serversManifestPath;
    private readonly IEd2kImageDownloader? _fallback;
    private readonly IStructuredLogger? _logger;
    private readonly byte[] _probeClientHash = RandomNumberGenerator.GetBytes(16);

    /// <summary>创建 Aria2 Next ED2K 下载器。</summary>
    /// <param name="options">下载器配置。</param>
    /// <param name="processRunner">外部进程执行器。</param>
    /// <param name="serversManifestPath">ED2K 服务器清单路径。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    /// <param name="fallback">aria2-next 不可用时的回退下载器（可选）。</param>
    public Aria2NextEd2kImageDownloader(
        Aria2NextEd2kOptions options,
        IProcessRunner processRunner,
        string serversManifestPath,
        IStructuredLogger? logger = null,
        IEd2kImageDownloader? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(processRunner);
        _options = options;
        _processRunner = processRunner;
        _serversManifestPath = serversManifestPath ?? string.Empty;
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
        if (!P2PLinkParser.TryParseEd2k(request.Location, out var link) || link is null)
        {
            throw new ImageAcquisitionException("ED2K 链接格式无效。");
        }

        if (string.IsNullOrWhiteSpace(_options.ExecutablePath) || !File.Exists(_options.ExecutablePath))
        {
            await RunFallbackAsync(request, progress, "未找到 aria2-next 可执行文件。", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        try
        {
            await DownloadWithAria2Async(request, link, progress, cancellationToken).ConfigureAwait(false);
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
            throw new ImageAcquisitionException("aria2-next ED2K 下载组件不可用：" + reason);
        }

        await LogAsync(
            LogLevel.Warning,
            "ed2k.aria2.unavailable",
            new Dictionary<string, object?> { ["reason"] = reason }).ConfigureAwait(false);
        await _fallback.DownloadAsync(request, progress, cancellationToken).ConfigureAwait(false);
    }

    private async Task DownloadWithAria2Async(
        P2PDownloadRequest request,
        Ed2kFileLink link,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        var servers = Ed2kServerList.Load(_serversManifestPath);
        if (servers.Count == 0)
        {
            throw new ImageAcquisitionException("未找到 ED2K 服务器清单（manifests/ed2k/servers.yaml）。");
        }

        var orderedServers = await OrderServersBySourcesAsync(
            servers,
            link,
            progress,
            cancellationToken).ConfigureAwait(false);
        var serverArgument = Aria2NextRpc.BuildServerArgument(orderedServers);
        var destinationPath = Path.GetFullPath(request.DestinationPath);
        var destinationDirectory = Path.GetDirectoryName(destinationPath)
            ?? throw new ImageAcquisitionException("ED2K 下载目标路径无效。");
        Directory.CreateDirectory(destinationDirectory);
        Directory.CreateDirectory(request.WorkingDirectory);
        var stateDirectory = Path.Combine(request.WorkingDirectory, "state");
        Directory.CreateDirectory(stateDirectory);

        var port = Aria2NextRpc.ReserveLoopbackPort();
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var configPath = Path.Combine(request.WorkingDirectory, $"aria2-{Guid.NewGuid():N}.conf");
        var connections = Math.Clamp(
            Math.Max(100, DownloadConcurrency.DetectPeerConnections() * 2),
            100,
            200);
        var config = Aria2NextRpc.BuildConfig(
            port,
            secret,
            serverArgument,
            connections,
            _options.EnablePortMapping);
        await File.WriteAllTextAsync(configPath, config, new UTF8Encoding(false), cancellationToken)
            .ConfigureAwait(false);

        var arguments = Aria2NextRpc.BuildArguments(configPath, stateDirectory, _options.NodesFilePath);
        using var processCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var processTask = StartProcess(request, arguments, processCts.Token);
        using var rpcHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var rpc = new Aria2RpcClient(rpcHttp, new Uri($"http://127.0.0.1:{port}/jsonrpc"), secret);

        try
        {
            await WaitForRpcReadyAsync(rpc, processTask, cancellationToken).ConfigureAwait(false);
            await LogAsync(
                LogLevel.Information,
                "ed2k.aria2.started",
                new Dictionary<string, object?>
                {
                    ["serverCount"] = servers.Count,
                    ["kadEnabled"] = !string.IsNullOrWhiteSpace(_options.NodesFilePath)
                        && File.Exists(_options.NodesFilePath)
                }).ConfigureAwait(false);

            var addParameters = new JsonArray
            {
                new JsonArray(JsonValue.Create(link.ToUri())),
                new JsonObject
                {
                    ["dir"] = destinationDirectory,
                    ["out"] = Path.GetFileName(destinationPath),
                    ["continue"] = "true",
                    ["allow-overwrite"] = "true",
                    ["auto-file-renaming"] = "false"
                }
            };
            var gidResult = await rpc.CallAsync("aria2.addUri", addParameters, cancellationToken)
                .ConfigureAwait(false);
            var gid = gidResult.GetString();
            if (string.IsNullOrWhiteSpace(gid))
            {
                throw new ImageAcquisitionException("aria2-next 未返回 ED2K 任务标识。");
            }

            await PollUntilCompletedAsync(rpc, gid, link, destinationPath, progress, cancellationToken)
                .ConfigureAwait(false);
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
                or Ed2kProtocolException
                or TimeoutException)
        {
            throw new ImageAcquisitionException("aria2-next ED2K 下载失败：" + exception.Message, exception);
        }
        finally
        {
            await StopAsync(rpc, processCts, processTask).ConfigureAwait(false);
            TryDeleteFile(configPath);
        }
    }

    private async Task<IReadOnlyList<Ed2kServerEndpoint>> OrderServersBySourcesAsync(
        IReadOnlyList<Ed2kServerEndpoint> servers,
        Ed2kFileLink link,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (servers.Count <= 1)
        {
            return servers;
        }

        progress?.Report(new ImageTransferProgress("下载", 0, link.SizeBytes, "正在选择最佳 ED2K 服务器…"));
        var probes = servers.Select(async (server, index) =>
        {
            if (!IPAddress.TryParse(server.Host, out var address))
            {
                return (Server: server, Index: index, Sources: -1, LatencyMs: long.MaxValue);
            }

            var stopwatch = Stopwatch.StartNew();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                using var session = await Ed2kServerSession.LoginAsync(
                    new IPEndPoint(address, server.Port),
                    _probeClientHash,
                    timeout.Token).ConfigureAwait(false);
                var sources = await session.AskSourcesAsync(link.FileHashHex, link.SizeBytes, timeout.Token)
                    .ConfigureAwait(false);
                return (Server: server, Index: index, Sources: sources.Count, LatencyMs: stopwatch.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is IOException
                    or SocketException
                    or TimeoutException
                    or OperationCanceledException
                    or Ed2kProtocolException)
            {
                return (Server: server, Index: index, Sources: -1, LatencyMs: long.MaxValue);
            }
        }).ToList();

        var results = await Task.WhenAll(probes).ConfigureAwait(false);
        var ordered = results
            .Where(item => item.Sources > 0)
            .OrderByDescending(item => item.Sources)
            .ThenBy(item => item.LatencyMs)
            .ThenBy(item => item.Index)
            .Concat(results.Where(item => item.Sources == 0).OrderBy(item => item.Index))
            .Concat(results.Where(item => item.Sources < 0).OrderBy(item => item.Index))
            .Select(item => item.Server)
            .ToList();
        await LogAsync(
            LogLevel.Information,
            "ed2k.aria2.server-order",
            new Dictionary<string, object?>
            {
                ["first"] = ordered[0].Host + ":" + ordered[0].Port.ToString(CultureInfo.InvariantCulture),
                ["sources"] = results.Where(item => item.Sources > 0).Sum(item => item.Sources),
                ["probed"] = results.Length
            }).ConfigureAwait(false);
        return ordered;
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
                exception is HttpRequestException or IOException or JsonException or Ed2kProtocolException)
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
        Ed2kFileLink link,
        string destinationPath,
        IProgress<ImageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        var pollInterval = _options.PollInterval ?? TimeSpan.FromMilliseconds(500);
        var noProgressTimeout = _options.NoProgressTimeout ?? DefaultNoProgressTimeout;
        var parameters = new JsonArray(JsonValue.Create(gid));
        var lastCompleted = 0L;
        var lastProgressAt = Stopwatch.StartNew();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var statusElement = await rpc.CallAsync("aria2.tellStatus", parameters, cancellationToken)
                .ConfigureAwait(false);
            var status = Aria2Ed2kStatus.Parse(statusElement, link.SizeBytes);
            if (status.CompletedLength > lastCompleted)
            {
                lastCompleted = status.CompletedLength;
                lastProgressAt.Restart();
            }

            if (status.State == "complete")
            {
                var info = new FileInfo(destinationPath);
                if (!info.Exists || info.Length == 0)
                {
                    throw new ImageAcquisitionException("aria2-next 报告下载完成但未找到输出文件。");
                }

                progress?.Report(new ImageTransferProgress(
                    "下载",
                    info.Length,
                    info.Length,
                    "ED2K 下载完成。"));
                await LogAsync(
                    LogLevel.Information,
                    "ed2k.aria2.completed",
                    new Dictionary<string, object?>
                    {
                        ["sizeBytes"] = info.Length,
                        ["peerCount"] = status.PeerCount,
                        ["server"] = status.ServerName
                    }).ConfigureAwait(false);
                return;
            }

            if (status.State is "error" or "removed")
            {
                var detail = string.IsNullOrWhiteSpace(status.ErrorMessage)
                    ? status.State
                    : status.ErrorMessage;
                throw new ImageAcquisitionException(
                    $"aria2-next ED2K 下载失败（{status.ErrorCode ?? status.State}）：{detail}");
            }

            progress?.Report(new ImageTransferProgress(
                "下载",
                status.CompletedLength,
                status.TotalLength > 0 ? status.TotalLength : link.SizeBytes,
                BuildProgressDetail(status)));

            if (lastProgressAt.Elapsed >= noProgressTimeout)
            {
                await LogAsync(
                    LogLevel.Warning,
                    "ed2k.aria2.no-progress",
                    new Dictionary<string, object?>
                    {
                        ["peerCount"] = status.PeerCount,
                        ["deadPeerCount"] = status.DeadPeerCount,
                        ["connectedServerCount"] = status.ConnectedServerCount,
                        ["serverCount"] = status.ServerCount,
                        ["kadNodeCount"] = status.KadNodeCount,
                        ["kadRouterCount"] = status.KadRouterCount
                    }).ConfigureAwait(false);
                var reason = status.PeerCount > 0
                    ? "已有源但长时间无数据"
                    : "ED2K 服务器与 Kad 未返回可用源";
                throw new ImageAcquisitionException(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "ED2K 下载超时：{0}（{1:F0} 秒内无下载进度；已连接服务器 {2}/{3}，Kad 节点 {4}，候选源 {5}）。",
                        reason,
                        noProgressTimeout.TotalSeconds,
                        status.ConnectedServerCount,
                        status.ServerCount,
                        status.KadNodeCount,
                        status.PeerCount));
            }

            await Task.Delay(pollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string BuildProgressDetail(Aria2Ed2kStatus status)
    {
        if (status.PeerCount == 0)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "正在等待可用源（服务器 {0}/{1}，Kad 节点 {2}）",
                status.ConnectedServerCount,
                status.ServerCount,
                status.KadNodeCount);
        }

        var server = string.IsNullOrWhiteSpace(status.ServerName)
            ? string.Format(
                CultureInfo.InvariantCulture,
                "服务器 {0}/{1}",
                status.ConnectedServerCount,
                status.ServerCount)
            : status.ServerName;
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0} 个源 · {1} · {2}/s",
            status.PeerCount,
            server,
            FormatRate(status.DownloadSpeed));
    }

    private static string FormatRate(long bytesPerSecond)
    {
        return bytesPerSecond >= 1024 * 1024
            ? string.Format(CultureInfo.InvariantCulture, "{0:F1} MB", bytesPerSecond / (1024d * 1024d))
            : string.Format(CultureInfo.InvariantCulture, "{0:F0} KB", bytesPerSecond / 1024d);
    }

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

    private Task LogAsync(
        LogLevel level,
        string message,
        IReadOnlyDictionary<string, object?>? properties = null,
        string? exception = null)
        => _logger?.LogAsync(
            LogEntry.Create(level, message, null, properties, exception),
            CancellationToken.None) ?? Task.CompletedTask;
}

/// <summary>aria2-next 配置、参数与端口辅助。</summary>
internal static class Aria2NextRpc
{
    internal static string BuildServerArgument(IReadOnlyList<Ed2kServerEndpoint> servers)
        => string.Join(",", servers.Select(server => $"{server.Host.Trim()}:{server.Port}"));

    internal static string BuildConfig(
        int rpcPort,
        string rpcSecret,
        string serverArgument,
        int maxConnections,
        bool enablePortMapping = true)
    {
        var builder = new StringBuilder();
        builder.AppendLine("enable-rpc=true");
        builder.AppendLine("rpc-listen-all=false");
        builder.Append("rpc-listen-port=").AppendLine(rpcPort.ToString(CultureInfo.InvariantCulture));
        builder.Append("rpc-secret=").AppendLine(rpcSecret);
        builder.Append("ed2k-server=").AppendLine(serverArgument);
        builder.AppendLine("ed2k-listen-port=0");
        builder.AppendLine("ed2k-udp-listen-port=0");
        builder.Append("ed2k-port-mapping=").AppendLine(enablePortMapping ? "true" : "false");
        builder.Append("ed2k-max-connections=").AppendLine(maxConnections.ToString(CultureInfo.InvariantCulture));
        builder.AppendLine("quiet=true");
        builder.AppendLine("summary-interval=0");
        return builder.ToString();
    }

    internal static IReadOnlyList<string> BuildArguments(string configPath, string stateDirectory, string? nodesFilePath)
    {
        var arguments = new List<string>
        {
            $"--conf-path={configPath}",
            $"--state-dir={stateDirectory}",
            "--summary-interval=0",
            "--quiet=true"
        };
        if (!string.IsNullOrWhiteSpace(nodesFilePath) && File.Exists(nodesFilePath))
        {
            arguments.Add($"--ed2k-node-list={nodesFilePath}");
        }

        return arguments;
    }

    internal static int ReserveLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

/// <summary>aria2 JSON-RPC 最小客户端。</summary>
internal sealed class Aria2RpcClient
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _httpClient;
    private readonly Uri _endpoint;
    private readonly string _secret;

    internal Aria2RpcClient(HttpClient httpClient, Uri endpoint, string secret)
    {
        _httpClient = httpClient;
        _endpoint = endpoint;
        _secret = secret;
    }

    internal async Task<JsonElement> CallAsync(string method, JsonArray? parameters, CancellationToken cancellationToken)
    {
        var allParameters = new JsonArray { JsonValue.Create("token:" + _secret) };
        if (parameters is not null)
        {
            foreach (var parameter in parameters)
            {
                allParameters.Add(parameter?.DeepClone());
            }
        }

        var request = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = Guid.NewGuid().ToString("N"),
            ["method"] = method,
            ["params"] = allParameters
        };
        using var content = new StringContent(request.ToJsonString(SerializerOptions), Encoding.UTF8, "application/json");
        using var response = await _httpClient.PostAsync(_endpoint, content, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        if (document.RootElement.TryGetProperty("error", out var error)
            && error.ValueKind == JsonValueKind.Object)
        {
            throw new Ed2kProtocolException(
                "aria2-next RPC 错误：" + (TryGetString(error, "message") ?? "未知错误"));
        }

        if (!document.RootElement.TryGetProperty("result", out var result))
        {
            throw new Ed2kProtocolException("aria2-next RPC 响应缺少 result。");
        }

        return result.Clone();
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }
}

/// <summary>aria2.tellStatus 返回的 ED2K 状态。</summary>
internal sealed record Aria2Ed2kStatus(
    string State,
    long CompletedLength,
    long TotalLength,
    long DownloadSpeed,
    int PeerCount,
    int DeadPeerCount,
    int ServerCount,
    int ConnectedServerCount,
    int KadNodeCount,
    int KadRouterCount,
    string? ServerName,
    string? ErrorCode,
    string? ErrorMessage)
{
    internal static Aria2Ed2kStatus Parse(JsonElement status, long fallbackLength)
    {
        var ed2k = status.TryGetProperty("ed2k", out var ed2kElement) && ed2kElement.ValueKind == JsonValueKind.Object
            ? ed2kElement
            : default;
        var totalLength = ReadInt64(status, "totalLength");
        return new Aria2Ed2kStatus(
            State: ReadString(status, "status") ?? "unknown",
            CompletedLength: ReadInt64(status, "completedLength"),
            TotalLength: totalLength > 0 ? totalLength : fallbackLength,
            DownloadSpeed: ReadInt64(status, "downloadSpeed"),
            PeerCount: ReadInt32(ed2k, "peerCount"),
            DeadPeerCount: ReadInt32(ed2k, "deadPeerCount"),
            ServerCount: ReadInt32(ed2k, "serverCount"),
            ConnectedServerCount: ReadInt32(ed2k, "connectedServerCount"),
            KadNodeCount: ReadInt32(ed2k, "kadNodeCount"),
            KadRouterCount: ReadInt32(ed2k, "kadRouterCount"),
            ServerName: ReadString(ed2k, "serverName"),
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

/// <summary>aria2-next 可执行文件缺失或启动失败（可回退内置客户端）。</summary>
internal sealed class Aria2UnavailableException : Exception
{
    internal Aria2UnavailableException(string message)
        : base(message)
    {
    }

    internal Aria2UnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>子进程输出摘要。</summary>
internal static class ProcessOutput
{
    internal static string Snippet(string standardError, string standardOutput, int maxChars = 300)
    {
        var text = string.IsNullOrWhiteSpace(standardError) ? standardOutput : standardError;
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return "无输出";
        }

        return trimmed.Length <= maxChars ? trimmed : trimmed[..maxChars] + "…";
    }
}
