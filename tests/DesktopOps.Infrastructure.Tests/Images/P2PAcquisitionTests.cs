using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using DesktopOps.Core.Images;
using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Images.P2P;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class P2PAcquisitionTests
{
    [Fact]
    public async Task Acquire_Ed2k_Uses_Downloader_And_Hashes_Payload()
    {
        using var workspace = new TempDirectory();
        var cacheRoot = Path.Combine(workspace.Path, "cache");
        var payload = "ed2k-image-bytes"u8.ToArray();
        var downloader = new FakeEd2kDownloader(payload);
        using var httpClient = new HttpClient(new NeverHandler(), disposeHandler: false);
        var service = new ImageAcquisitionService(
            new ImageCacheOptions { CacheRoot = cacheRoot },
            httpClient,
            ed2kDownloader: downloader);
        var source = new ImageSourceDescriptor(
            ImageSourceKind.Ed2k,
            $"ed2k://|file|install.iso|{payload.Length}|0123456789ABCDEF0123456789ABCDEF|/");

        var result = await service.AcquireAsync(source);

        result.Sha256.Should().Be(Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant());
        result.FileName.Should().Be("install.iso");
        downloader.Requests.Should().ContainSingle();
        downloader.Requests[0].Parallelism.Should().BeInRange(1, DownloadConcurrency.MaxParallelSegments);
        (await File.ReadAllBytesAsync(result.FilePath)).Should().Equal(payload);
    }

    [Fact]
    public async Task Acquire_BitTorrent_Uses_Downloader_And_Deduplicates()
    {
        using var workspace = new TempDirectory();
        var cacheRoot = Path.Combine(workspace.Path, "cache");
        var payload = "torrent-image-bytes"u8.ToArray();
        var downloader = new FakeBitTorrentDownloader(payload);
        using var httpClient = new HttpClient(new NeverHandler(), disposeHandler: false);
        var service = new ImageAcquisitionService(
            new ImageCacheOptions { CacheRoot = cacheRoot },
            httpClient,
            torrentDownloader: downloader);
        var sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var source = new ImageSourceDescriptor(
            ImageSourceKind.BitTorrent,
            "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Win11.iso",
            sha256);

        var first = await service.AcquireAsync(source);
        var second = await service.AcquireAsync(source);

        first.Deduplicated.Should().BeFalse();
        second.Deduplicated.Should().BeTrue();
        second.FilePath.Should().Be(first.FilePath);
        downloader.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Acquire_P2P_Without_Downloader_Reports_Configuration_Error()
    {
        using var workspace = new TempDirectory();
        using var httpClient = new HttpClient(new NeverHandler(), disposeHandler: false);
        var service = new ImageAcquisitionService(
            new ImageCacheOptions { CacheRoot = Path.Combine(workspace.Path, "cache") },
            httpClient);
        var source = new ImageSourceDescriptor(
            ImageSourceKind.Ed2k,
            $"ed2k://|file|install.iso|100|0123456789ABCDEF0123456789ABCDEF|/");

        Func<Task> act = () => service.AcquireAsync(source);

        await act.Should().ThrowAsync<ImageAcquisitionException>();
    }

    [Fact]
    public async Task Acquire_Http_LargeFile_Uses_Multiple_Range_Segments()
    {
        using var workspace = new TempDirectory();
        var cacheRoot = Path.Combine(workspace.Path, "cache");
        var payload = new byte[DownloadConcurrency.HttpSegmentThresholdBytes + 1024 * 1024];
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)(i * 31 % 251);
        }

        var handler = new RangeHandler(payload);
        using var httpClient = new HttpClient(handler, disposeHandler: false);
        var service = new ImageAcquisitionService(
            new ImageCacheOptions { CacheRoot = cacheRoot },
            httpClient);
        var sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var source = new ImageSourceDescriptor(
            ImageSourceKind.Http,
            "https://downloads.example.invalid/large.iso",
            sha256);

        var result = await service.AcquireAsync(source);

        result.SizeBytes.Should().Be(payload.Length);
        result.Sha256.Should().Be(sha256);
        handler.RangeRequests.Should().BeGreaterThan(1);
        handler.MaxConcurrentRequests.Should().BeGreaterThan(1);
    }

    private sealed class FakeEd2kDownloader(byte[] payload) : IEd2kImageDownloader
    {
        public List<P2PDownloadRequest> Requests { get; } = [];

        public async Task DownloadAsync(
            P2PDownloadRequest request,
            IProgress<ImageTransferProgress>? progress,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            await File.WriteAllBytesAsync(request.DestinationPath, payload, cancellationToken);
            progress?.Report(new ImageTransferProgress("下载", payload.Length, payload.Length, "fake"));
        }
    }

    private sealed class FakeBitTorrentDownloader(byte[] payload) : IBitTorrentImageDownloader
    {
        public int Calls { get; private set; }

        public async Task DownloadAsync(
            P2PDownloadRequest request,
            IProgress<ImageTransferProgress>? progress,
            CancellationToken cancellationToken)
        {
            Calls++;
            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            await File.WriteAllBytesAsync(request.DestinationPath, payload, cancellationToken);
        }
    }

    private sealed class NeverHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("本测试不应发起 HTTP 请求。");
    }

    private sealed class RangeHandler(byte[] payload) : HttpMessageHandler
    {
        private int _active;
        private int _rangeRequests;
        private int _maxConcurrent;

        public int RangeRequests => Volatile.Read(ref _rangeRequests);

        public int MaxConcurrentRequests => Volatile.Read(ref _maxConcurrent);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var active = Interlocked.Increment(ref _active);
            InterlockedMax(ref _maxConcurrent, active);
            try
            {
                var range = request.Headers.Range?.Ranges.SingleOrDefault();
                if (range is null)
                {
                    var full = new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(payload)
                    };
                    full.Headers.ETag = new EntityTagHeaderValue("\"range-test\"");
                    return full;
                }

                Interlocked.Increment(ref _rangeRequests);
                var from = (int)(range.From ?? 0);
                var to = (int)(range.To ?? payload.Length - 1);
                var slice = payload[from..(to + 1)];
                var content = new ByteArrayContent(slice);
                content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, payload.Length);
                var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = content
                };
                response.Headers.ETag = new EntityTagHeaderValue("\"range-test\"");
                await Task.Delay(10, cancellationToken);
                return response;
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int current;
            while (value > (current = Volatile.Read(ref target)))
            {
                if (Interlocked.CompareExchange(ref target, value, current) == current)
                {
                    break;
                }
            }
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "desktopops-p2p-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
                // 清理失败忽略。
            }
        }
    }
}
