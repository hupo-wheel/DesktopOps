using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using DesktopOps.Core.Images;
using Microsoft.Win32.SafeHandles;

namespace DesktopOps.Infrastructure.Images.P2P;

/// <summary>自研最小 ED2K 客户端：并发探测低延迟服务器，多源并行分片下载，自动淘汰慢源与断点续传。</summary>
public sealed class Ed2kImageDownloader : IEd2kImageDownloader
{
    private const byte ProtocolEd2k = 0xE3;
    private const int ChunkSize = 184320;
    private const int MaxChunksPerRequest = 3;
    private const int MaxSourcesPerFile = 256;
    private readonly string _serversManifestPath;
    private readonly byte[] _clientHash = RandomNumberGenerator.GetBytes(16);

    /// <summary>创建 ED2K 下载器。</summary>
    /// <param name="serversManifestPath">servers.yaml 清单路径。</param>
    public Ed2kImageDownloader(string serversManifestPath)
    {
        _serversManifestPath = serversManifestPath ?? string.Empty;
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

        var directory = Path.GetDirectoryName(request.DestinationPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var chunks = BuildChunks(link.SizeBytes);
        var states = LoadOrInitializeState(request.DestinationPath, link.SizeBytes, chunks.Count);
        var pending = new ConcurrentQueue<int>();
        long completedBytes = 0;
        var completedCount = 0;        for (var i = 0; i < chunks.Count; i++)
        {
            if (states[i] == 2)
            {
                completedBytes += chunks[i].Length;
                completedCount++;
            }
            else
            {
                states[i] = 0;
                pending.Enqueue(i);
            }
        }

        var statePath = request.DestinationPath + ".ed2k.state";
        using var handle = OpenDestinationHandle(request.DestinationPath, link.SizeBytes);
        var progressState = new ProgressReporter(progress, link.SizeBytes, completedBytes);
        progressState.Report(0, "正在探测 ED2K 服务器并获取文件源…");

        if (completedCount < chunks.Count)
        {
            var parallelism = Math.Clamp(request.Parallelism, 1, DownloadConcurrency.MaxParallelSegments);
            try
            {
                for (var round = 0; round < 2 && Volatile.Read(ref completedCount) < chunks.Count; round++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (round > 0)
                    {
                        progressState.Report(0, "正在重新获取文件源…");
                        await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
                    }

                    var sources = await DiscoverSourcesAsync(link, parallelism, round == 0, cancellationToken)
                        .ConfigureAwait(false);
                    if (sources.Count == 0)
                    {
                        continue;
                    }

                    var sourceQueue = new ConcurrentQueue<IPEndPoint>(sources.Take(MaxSourcesPerFile));
                    var workers = Enumerable.Range(0, parallelism)
                        .Select(_ => Task.Run(
                            () => RunWorkerAsync(
                                link,
                                handle,
                                chunks,
                                states,
                                pending,
                                sourceQueue,
                                progressState,
                                () => Volatile.Read(ref completedCount),
                                () => Interlocked.Increment(ref completedCount),
                                cancellationToken),
                            cancellationToken))
                        .ToArray();
                    await Task.WhenAll(workers).ConfigureAwait(false);
                    SaveState(statePath, states);
                }
            }
            catch (OperationCanceledException)
            {
                SaveState(statePath, states);
                throw;
            }

            if (Volatile.Read(ref completedCount) < chunks.Count)
            {
                SaveState(statePath, states);
                throw new ImageAcquisitionException("ED2K 下载未完成：没有可用源或源连接超时；已下载的分片已保留，可重试续传。");
            }
        }

        progressState.Report(0, "分片已全部下载，正在校验文件哈希…");
        var actual = Ed2kHash.ComputeFile(request.DestinationPath);
        if (!string.Equals(actual, link.FileHashHex, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(statePath);
            TryDelete(request.DestinationPath);
            throw new ImageAcquisitionException($"ED2K 哈希校验失败：期望 {link.FileHashHex}，实际 {actual}。");
        }

        TryDelete(statePath);
        progressState.Report(0, "ED2K 校验通过。");
    }

    private async Task RunWorkerAsync(
        Ed2kFileLink link,
        SafeFileHandle handle,
        List<Ed2kChunk> chunks,
        int[] states,
        ConcurrentQueue<int> pending,
        ConcurrentQueue<IPEndPoint> sources,
        ProgressReporter progress,
        Func<int> completedCount,
        Func<int> markCompleted,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && completedCount() < chunks.Count)
        {
            if (!sources.TryDequeue(out var endpoint))
            {
                return;
            }

            var inFlight = new List<int>();
            var active = false;
            try
            {
                using var peer = await Ed2kPeerConnection.ConnectAsync(endpoint, _clientHash, link, cancellationToken)
                    .ConfigureAwait(false);
                progress.SetActiveSources(1);
                active = true;
                while (!cancellationToken.IsCancellationRequested && completedCount() < chunks.Count)
                {
                    var batch = ClaimChunks(pending, states, inFlight, chunks);
                    if (batch.Count == 0)
                    {
                        if (completedCount() >= chunks.Count)
                        {
                            break;
                        }

                        // 其余分片正由其他源处理，等待它们完成或重新入队。
                        await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    var buffers = batch.Select(index => new byte[chunks[index].Length]).ToArray();
                    var received = new int[batch.Count];
                    var completedBatch = new bool[batch.Count];
                    await peer.RequestChunksAsync(
                        chunks,
                        batch,
                        async (chunkIndex, begin, data) =>
                        {
                            var batchIndex = -1;
                            for (var i = 0; i < batch.Count; i++)
                            {
                                if (batch[i] == chunkIndex)
                                {
                                    batchIndex = i;
                                    break;
                                }
                            }

                            if (batchIndex < 0)
                            {
                                return;
                            }

                            var chunk = chunks[chunkIndex];
                            var offsetInChunk = begin - chunk.Start;
                            if (offsetInChunk < 0 || offsetInChunk + data.Length > chunk.Length)
                            {
                                throw new Ed2kProtocolException("对端返回了越界分片数据。");
                            }

                            Buffer.BlockCopy(data, 0, buffers[batchIndex], (int)offsetInChunk, data.Length);
                            received[batchIndex] += data.Length;
                            if (received[batchIndex] >= chunk.Length && !completedBatch[batchIndex])
                            {
                                completedBatch[batchIndex] = true;
                                await RandomAccess.WriteAsync(
                                    handle,
                                    buffers[batchIndex].AsMemory(0, chunk.Length),
                                    chunk.Start,
                                    cancellationToken).ConfigureAwait(false);
                                states[chunkIndex] = 2;
                                inFlight.Remove(chunkIndex);
                                markCompleted();
                                progress.AddBytes(chunk.Length);
                            }
                        },
                        completedBatch,
                        cancellationToken).ConfigureAwait(false);

                    for (var i = 0; i < batch.Count; i++)
                    {
                        if (!completedBatch[i])
                        {
                            ReleaseChunk(batch[i], states, pending, inFlight);
                        }
                    }
                }
            }
            catch (Exception exception) when (
                exception is IOException
                    or SocketException
                    or Ed2kProtocolException
                    or TimeoutException
                    or OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    foreach (var index in inFlight)
                    {
                        ReleaseChunk(index, states, pending, inFlight);
                    }

                    throw;
                }

                foreach (var index in inFlight.ToArray())
                {
                    ReleaseChunk(index, states, pending, inFlight);
                }
            }
            finally
            {
                if (active)
                {
                    progress.SetActiveSources(-1);
                }
            }
        }
    }

    private static List<int> ClaimChunks(
        ConcurrentQueue<int> pending,
        int[] states,
        List<int> inFlight,
        List<Ed2kChunk> chunks)
    {
        var batch = new List<int>(MaxChunksPerRequest);
        while (batch.Count < MaxChunksPerRequest && pending.TryDequeue(out var index))
        {
            if (states[index] == 2)
            {
                continue;
            }

            if (Interlocked.CompareExchange(ref states[index], 1, 0) != 0)
            {
                continue;
            }

            _ = chunks;
            batch.Add(index);
            inFlight.Add(index);
        }

        return batch;
    }

    private static void ReleaseChunk(int index, int[] states, ConcurrentQueue<int> pending, List<int> inFlight)
    {
        if (Interlocked.CompareExchange(ref states[index], 0, 1) == 1)
        {
            pending.Enqueue(index);
        }

        inFlight.Remove(index);
    }

    private async Task<IReadOnlyList<IPEndPoint>> DiscoverSourcesAsync(
        Ed2kFileLink link,
        int parallelism,
        bool preferFastServers,
        CancellationToken cancellationToken)
    {
        var manifestEndpoints = Ed2kServerList.Load(_serversManifestPath);
        if (manifestEndpoints.Count == 0)
        {
            throw new ImageAcquisitionException("未找到 ED2K 服务器清单（manifests/ed2k/servers.yaml）。");
        }

        var endpoints = new List<IPEndPoint>();
        foreach (var server in manifestEndpoints)
        {
            if (IPAddress.TryParse(server.Host, out var address))
            {
                endpoints.Add(new IPEndPoint(address, server.Port));
                continue;
            }

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                var addresses = await Dns.GetHostAddressesAsync(server.Host, timeout.Token).ConfigureAwait(false);
                endpoints.AddRange(addresses
                    .Where(item => item.AddressFamily == AddressFamily.InterNetwork)
                    .Select(item => new IPEndPoint(item, server.Port)));
            }
            catch (Exception exception) when (exception is SocketException or OperationCanceledException)
            {
                // 单个主机名解析失败不影响其他服务器。
            }
        }

        if (endpoints.Count == 0)
        {
            throw new ImageAcquisitionException("ED2K 服务器清单中没有可用地址。");
        }

        // 并发登录全部服务器并测延迟：优先使用响应快的服务器，其余作为回退保障稳定。
        var loginTasks = endpoints.Distinct().Select(async endpoint =>
        {
            var probe = Stopwatch.StartNew();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                var session = await Ed2kServerSession.LoginAsync(endpoint, _clientHash, timeout.Token).ConfigureAwait(false);
                return (Session: session, LatencyMs: probe.ElapsedMilliseconds);
            }
            catch (Exception exception) when (
                exception is IOException or SocketException or TimeoutException or OperationCanceledException or Ed2kProtocolException)
            {
                return (Session: (Ed2kServerSession?)null, LatencyMs: long.MaxValue);
            }
        }).ToList();
        var loggedIn = (await Task.WhenAll(loginTasks).ConfigureAwait(false))
            .Where(item => item.Session is not null)
            .OrderBy(item => preferFastServers ? item.LatencyMs : 0)
            .ThenBy(item => item.LatencyMs)
            .ToList();
        if (loggedIn.Count == 0)
        {
            return [];
        }

        var selected = loggedIn.Take(Math.Clamp(Math.Max(parallelism, 2), 2, 4)).ToList();
        try
        {
            var askTasks = selected.Select(async item =>
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(6));
                    return await item.Session!.AskSourcesAsync(link.FileHashHex, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    exception is IOException or SocketException or TimeoutException or OperationCanceledException or Ed2kProtocolException)
                {
                    return (IReadOnlyList<IPEndPoint>)Array.Empty<IPEndPoint>();
                }
            }).ToList();
            var lists = await Task.WhenAll(askTasks).ConfigureAwait(false);
            return lists.SelectMany(list => list)
                .Where(endpoint => !IPAddress.IsLoopback(endpoint.Address))
                .GroupBy(endpoint => endpoint.ToString(), StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(_ => Random.Shared.Next())
                .ToList();
        }
        finally
        {
            foreach (var item in selected)
            {
                item.Session?.Dispose();
            }
        }
    }

    private static SafeFileHandle OpenDestinationHandle(string path, long size)
    {
        using (var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            if (stream.Length != size)
            {
                stream.SetLength(size);
            }
        }

        return File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, FileOptions.RandomAccess);
    }

    private static int[] LoadOrInitializeState(string path, long size, int chunkCount)
    {
        var states = new int[chunkCount];
        var statePath = path + ".ed2k.state";
        try
        {
            if (File.Exists(path)
                && new FileInfo(path).Length == size
                && File.Exists(statePath))
            {
                var bytes = File.ReadAllBytes(statePath);
                if (bytes.Length == chunkCount)
                {
                    foreach (var value in bytes)
                    {
                        if (value is not (0 or 2))
                        {
                            return states;
                        }
                    }

                    for (var i = 0; i < chunkCount; i++)
                    {
                        states[i] = bytes[i];
                    }

                    return states;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 状态损坏时从头开始。
        }

        return states;
    }

    private static void SaveState(string statePath, int[] states)
    {
        try
        {
            var bytes = new byte[states.Length];
            for (var i = 0; i < states.Length; i++)
            {
                bytes[i] = (byte)states[i];
            }

            var temp = statePath + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, statePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 保存断点状态失败不影响已写入的数据。
        }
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
            // 清理失败忽略。
        }
    }

    private static List<Ed2kChunk> BuildChunks(long size)
    {
        var chunks = new List<Ed2kChunk>();
        long fileOffset = 0;
        while (fileOffset < size)
        {
            var partEnd = Math.Min(fileOffset + Ed2kHash.PartSize, size);
            var position = fileOffset;
            while (position < partEnd)
            {
                var length = (int)Math.Min(ChunkSize, partEnd - position);
                chunks.Add(new Ed2kChunk(chunks.Count, position, length));
                position += length;
            }

            fileOffset = partEnd;
        }

        return chunks;
    }

    internal sealed record Ed2kChunk(int Index, long Start, int Length);

    private sealed class ProgressReporter
    {
        private readonly IProgress<ImageTransferProgress>? _progress;
        private readonly long _totalBytes;
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private readonly object _sync = new();
        private long _bytes;
        private long _lastReportMs;
        private int _activeSources;

        public ProgressReporter(IProgress<ImageTransferProgress>? progress, long totalBytes, long initialBytes)
        {
            _progress = progress;
            _totalBytes = totalBytes;
            _bytes = initialBytes;
        }

        public void SetActiveSources(int delta) => Interlocked.Add(ref _activeSources, delta);

        public void AddBytes(long bytes)
        {
            Interlocked.Add(ref _bytes, bytes);
            Report(0, null);
        }

        public void Report(long _, string? message)
        {
            if (_progress is null)
            {
                return;
            }

            var now = _stopwatch.ElapsedMilliseconds;
            lock (_sync)
            {
                if (message is null && now - _lastReportMs < 500)
                {
                    return;
                }

                _lastReportMs = now;
            }

            var bytes = Interlocked.Read(ref _bytes);
            var seconds = Math.Max(0.001, _stopwatch.Elapsed.TotalSeconds);
            var rate = bytes / seconds;
            var detail = message ?? string.Format(
                CultureInfo.InvariantCulture,
                "{0} 个源连接 · {1}/s",
                Math.Max(1, Volatile.Read(ref _activeSources)),
                FormatRate(rate));
            _progress.Report(new ImageTransferProgress("下载", bytes, _totalBytes, detail));
        }

        private static string FormatRate(double bytesPerSecond)
        {
            return bytesPerSecond >= 1024 * 1024
                ? string.Format(CultureInfo.InvariantCulture, "{0:F1} MB", bytesPerSecond / (1024 * 1024))
                : string.Format(CultureInfo.InvariantCulture, "{0:F0} KB", bytesPerSecond / 1024);
        }
    }
}

/// <summary>ED2K 协议异常。</summary>
internal sealed class Ed2kProtocolException : Exception
{
    public Ed2kProtocolException(string message)
        : base(message)
    {
    }
}

/// <summary>eD2k 服务器登录与源查询会话。</summary>
internal sealed class Ed2kServerSession : IDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;

    private Ed2kServerSession(TcpClient client)
    {
        _client = client;
        _stream = client.GetStream();
    }

    public static async Task<Ed2kServerSession> LoginAsync(IPEndPoint endpoint, byte[] clientHash, CancellationToken cancellationToken)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(endpoint.Address, endpoint.Port, cancellationToken).ConfigureAwait(false);
            var session = new Ed2kServerSession(client);
            await session.SendPacketAsync(0x01, BuildHelloPayload(clientHash), cancellationToken).ConfigureAwait(false);
            while (true)
            {
                var packet = await session.ReadPacketAsync(cancellationToken).ConfigureAwait(false);
                if (packet.Opcode == 0x40)
                {
                    return session;
                }
            }
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async Task<IReadOnlyList<IPEndPoint>> AskSourcesAsync(string fileHashHex, CancellationToken cancellationToken)
    {
        var hash = Convert.FromHexString(fileHashHex);
        await SendPacketAsync(0x19, hash, cancellationToken).ConfigureAwait(false);
        var result = new List<IPEndPoint>();
        try
        {
            while (true)
            {
                var packet = await ReadPacketAsync(cancellationToken).ConfigureAwait(false);
                if (packet.Opcode is 0x42 or 0x36 or 0x37)
                {
                    result.AddRange(ParseFoundSources(packet.Payload.Span, hash));
                    if (result.Count > 0)
                    {
                        return result;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && result.Count > 0)
        {
            return result;
        }
    }

    public Task SendPacketAsync(byte opcode, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
        => SendPacketAsync(_stream, opcode, payload, cancellationToken);

    public async Task<(byte Protocol, byte Opcode, ReadOnlyMemory<byte> Payload)> ReadPacketAsync(CancellationToken cancellationToken)
        => await ReadPacketAsync(_stream, cancellationToken).ConfigureAwait(false);

    public void Dispose()
    {
        _stream.Dispose();
        _client.Dispose();
    }

    internal static byte[] BuildHelloPayload(byte[] clientHash)
    {
        var payload = new byte[16 + 4 + 2 + 4];
        clientHash.CopyTo(payload, 0);
        return payload;
    }

    internal static async Task SendPacketAsync(
        NetworkStream stream,
        byte opcode,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken,
        byte protocol = 0xE3)
    {
        var frame = new byte[1 + 4 + 1 + payload.Length];
        frame[0] = protocol;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(1, 4), payload.Length + 1);
        frame[5] = opcode;
        payload.Span.CopyTo(frame.AsSpan(6));
        await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<(byte Protocol, byte Opcode, ReadOnlyMemory<byte> Payload)> ReadPacketAsync(
        NetworkStream stream,
        CancellationToken cancellationToken)
    {
        var header = new byte[5];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var protocol = header[0];
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1, 4));
        if (length <= 0 || length > 8 * 1024 * 1024)
        {
            throw new Ed2kProtocolException("收到非法大小的 ED2K 数据包。");
        }

        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        if (protocol != 0xE3 && protocol != 0xC5)
        {
            return (protocol, 0, ReadOnlyMemory<byte>.Empty);
        }

        return (protocol, payload[0], payload.AsMemory(1));
    }

    private static IReadOnlyList<IPEndPoint> ParseFoundSources(ReadOnlySpan<byte> payload, byte[] expectedHash)
    {
        if (payload.Length < 17 || !payload[..16].SequenceEqual(expectedHash))
        {
            return Array.Empty<IPEndPoint>();
        }

        var rest = payload[16..];
        var entries = Array.Empty<byte>();
        if (rest.Length >= 1 && rest.Length == 1 + rest[0] * 6)
        {
            entries = rest[1..].ToArray();
        }
        else if (rest.Length >= 2)
        {
            var count16 = BinaryPrimitives.ReadUInt16LittleEndian(rest);
            if (rest.Length == 2 + count16 * 6)
            {
                entries = rest[2..].ToArray();
            }
        }

        if (entries.Length == 0 && rest.Length >= 6)
        {
            entries = rest.ToArray();
        }

        var result = new List<IPEndPoint>();
        for (var offset = 0; offset + 6 <= entries.Length; offset += 6)
        {
            var addressBytes = entries.AsSpan(offset, 4).ToArray();
            if (addressBytes[0] == 0)
            {
                continue;
            }

            var address = new IPAddress(addressBytes);
            var port = BinaryPrimitives.ReadUInt16LittleEndian(entries.AsSpan(offset + 4, 2));
            if (port == 0 || IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any))
            {
                continue;
            }

            result.Add(new IPEndPoint(address, port));
        }

        return result;
    }
}

/// <summary>eD2k 对等客户端连接：握手、申请上传并下载分片。</summary>
internal sealed class Ed2kPeerConnection : IDisposable
{
    private static readonly TimeSpan PacketTimeout = TimeSpan.FromSeconds(20);
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly byte[] _hash;
    private readonly Ed2kFileLink _link;

    private Ed2kPeerConnection(TcpClient client, Ed2kFileLink link)
    {
        _client = client;
        _stream = client.GetStream();
        _hash = Convert.FromHexString(link.FileHashHex);
        _link = link;
    }

    public static async Task<Ed2kPeerConnection> ConnectAsync(
        IPEndPoint endpoint,
        byte[] clientHash,
        Ed2kFileLink link,
        CancellationToken cancellationToken)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                connectTimeout.CancelAfter(TimeSpan.FromSeconds(4));
                await client.ConnectAsync(endpoint.Address, endpoint.Port, connectTimeout.Token).ConfigureAwait(false);
            }

            var connection = new Ed2kPeerConnection(client, link);
            await connection.HandshakeAsync(clientHash, cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async Task RequestChunksAsync(
        IReadOnlyList<Ed2kImageDownloader.Ed2kChunk> chunks,
        IReadOnlyList<int> batch,
        Func<int, long, byte[], Task> onData,
        bool[] completedBatch,
        CancellationToken cancellationToken)
    {
        var largeFile = _link.SizeBytes > uint.MaxValue;
        var usesLargeFileProtocol = largeFile;
        byte[] requestPayload;
        if (usesLargeFileProtocol)
        {
            requestPayload = new byte[16 + 3 * 8 + 3 * 8];
            _hash.CopyTo(requestPayload, 0);
            for (var i = 0; i < 3; i++)
            {
                var begin = i < batch.Count ? (ulong)chunks[batch[i]].Start : 0UL;
                var end = i < batch.Count ? (ulong)(chunks[batch[i]].Start + chunks[batch[i]].Length) : 0UL;
                BinaryPrimitives.WriteUInt64LittleEndian(requestPayload.AsSpan(16 + i * 8, 8), begin);
                BinaryPrimitives.WriteUInt64LittleEndian(requestPayload.AsSpan(16 + 24 + i * 8, 8), end);
            }

            await SendPacketAsync(0xA3, requestPayload, cancellationToken, 0xC5).ConfigureAwait(false);
        }
        else
        {
            requestPayload = new byte[16 + 3 * 4 + 3 * 4];
            _hash.CopyTo(requestPayload, 0);
            for (var i = 0; i < 3; i++)
            {
                var begin = i < batch.Count ? (uint)chunks[batch[i]].Start : 0;
                var end = i < batch.Count ? (uint)(chunks[batch[i]].Start + chunks[batch[i]].Length) : 0;
                BinaryPrimitives.WriteUInt32LittleEndian(requestPayload.AsSpan(16 + i * 4, 4), begin);
                BinaryPrimitives.WriteUInt32LittleEndian(requestPayload.AsSpan(16 + 12 + i * 4, 4), end);
            }

            await SendPacketAsync(0x47, requestPayload, cancellationToken).ConfigureAwait(false);
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (protocol, opcode, payload) = await ReadPacketWithTimeoutAsync(cancellationToken).ConfigureAwait(false);
            if (usesLargeFileProtocol && protocol == 0xC5 && opcode == 0xA2)
            {
                var span = payload.Span;
                if (span.Length < 32 || !span[..16].SequenceEqual(_hash))
                {
                    continue;
                }

                var begin = (long)BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(16, 8));
                var end = (long)BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(24, 8));
                if (end <= begin || end - begin != span.Length - 32)
                {
                    continue;
                }

                await AcceptDataAsync(chunks, batch, onData, completedBatch, begin, end, payload.Slice(32)).ConfigureAwait(false);
                if (completedBatch.All(item => item))
                {
                    return;
                }
            }
            else if (!usesLargeFileProtocol && protocol == 0xE3 && opcode == 0x46)
            {
                var span = payload.Span;
                if (span.Length < 24 || !span[..16].SequenceEqual(_hash))
                {
                    continue;
                }

                var begin = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(16, 4));
                var end = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(20, 4));
                if (end <= begin || end - begin != span.Length - 24)
                {
                    continue;
                }

                await AcceptDataAsync(chunks, batch, onData, completedBatch, begin, end, payload.Slice(24)).ConfigureAwait(false);
                if (completedBatch.All(item => item))
                {
                    return;
                }
            }
            else if (opcode == 0x48)
            {
                throw new Ed2kProtocolException("对端已不再共享该文件。");
            }
        }
    }

    private static async Task AcceptDataAsync(
        IReadOnlyList<Ed2kImageDownloader.Ed2kChunk> chunks,
        IReadOnlyList<int> batch,
        Func<int, long, byte[], Task> onData,
        bool[] completedBatch,
        long begin,
        long end,
        ReadOnlyMemory<byte> data)
    {
        for (var i = 0; i < batch.Count; i++)
        {
            var chunk = chunks[batch[i]];
            if (begin >= chunk.Start && end <= chunk.Start + chunk.Length)
            {
                await onData(batch[i], begin, data.ToArray()).ConfigureAwait(false);
                return;
            }
        }
    }

    public void Dispose()
    {
        _stream.Dispose();
        _client.Dispose();
    }

    private async Task HandshakeAsync(byte[] clientHash, CancellationToken cancellationToken)
    {
        await SendPacketAsync(0x01, Ed2kServerSession.BuildHelloPayload(clientHash), cancellationToken).ConfigureAwait(false);
        await WaitForOpcodeAsync([0x4C], TimeSpan.FromSeconds(6), cancellationToken).ConfigureAwait(false);
        await SendPacketAsync(0x58, _hash, cancellationToken).ConfigureAwait(false);
        await SendPacketAsync(0x4F, _hash, cancellationToken).ConfigureAwait(false);
        await WaitForOpcodeAsync([0x50, 0x48], TimeSpan.FromSeconds(8), cancellationToken).ConfigureAwait(false);
        await SendPacketAsync(0x54, _hash, cancellationToken).ConfigureAwait(false);
        var state = await WaitForOpcodeAsync([0x55, 0x5C, 0x48], TimeSpan.FromSeconds(15), cancellationToken)
            .ConfigureAwait(false);
        if (state != 0x55)
        {
            throw new Ed2kProtocolException("对端未接受上传请求（排队或未共享）。");
        }
    }

    private async Task<byte> WaitForOpcodeAsync(byte[] expected, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);
        try
        {
            while (true)
            {
                var (_, opcode, _) = await Ed2kServerSession.ReadPacketAsync(_stream, linked.Token).ConfigureAwait(false);
                if (expected.Contains(opcode))
                {
                    return opcode;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("等待对端响应超时。");
        }
    }

    private async Task<(byte Protocol, byte Opcode, ReadOnlyMemory<byte> Payload)> ReadPacketWithTimeoutAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(PacketTimeout);
        try
        {
            return await Ed2kServerSession.ReadPacketAsync(_stream, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("等待对端分片数据超时。");
        }
    }

    private Task SendPacketAsync(byte opcode, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken, byte protocol = 0xE3)
        => Ed2kServerSession.SendPacketAsync(_stream, opcode, payload, cancellationToken, protocol);
}
