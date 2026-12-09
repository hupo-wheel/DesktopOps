using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using DesktopOps.Core.Images;
using DesktopOps.Infrastructure.Images;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class ImageAcquisitionServiceTests
{
    [Fact]
    public async Task Acquire_LocalFile_Copies_Hashes_And_Deduplicates()
    {
        using var workspace = new TestWorkspace();
        var sourcePath = workspace.CreateFile("source/install.wim", "local-image-content");
        var cacheRoot = workspace.CreateDirectory("cache");
        var payload = await File.ReadAllBytesAsync(sourcePath);
        var sha256 = Sha256Hex(payload);
        using var httpClient = CreateHttpClient(UnusedHandler());
        var service = new ImageAcquisitionService(
            new ImageCacheOptions { CacheRoot = cacheRoot },
            httpClient);
        var progress = new CollectingTransferProgress();

        var first = await service.AcquireAsync(
            new ImageSourceDescriptor(ImageSourceKind.LocalFile, sourcePath, sha256),
            progress);

        first.Deduplicated.Should().BeFalse();
        first.Sha256.Should().Be(sha256);
        first.SizeBytes.Should().Be(payload.Length);
        first.FilePath.Should().StartWith(Path.Combine(cacheRoot, "objects"));
        (await File.ReadAllBytesAsync(first.FilePath)).Should().Equal(payload);
        progress.Items.Should().Contain(item => item.Stage == "复制");
        progress.Items.Should().Contain(item => item.Stage == "校验");

        var second = await service.AcquireAsync(
            new ImageSourceDescriptor(ImageSourceKind.LocalFile, sourcePath, sha256));

        second.Deduplicated.Should().BeTrue();
        second.FilePath.Should().Be(first.FilePath);
    }

    [Fact]
    public async Task Acquire_LocalFile_With_Wrong_Hash_Deletes_Partial_Files()
    {
        using var workspace = new TestWorkspace();
        var sourcePath = workspace.CreateFile("source/install.wim", "image-content");
        var cacheRoot = workspace.CreateDirectory("cache");
        using var httpClient = CreateHttpClient(UnusedHandler());
        var service = new ImageAcquisitionService(
            new ImageCacheOptions { CacheRoot = cacheRoot },
            httpClient);
        var wrongHash = new string('0', 64);

        Func<Task> action = () => service.AcquireAsync(
            new ImageSourceDescriptor(ImageSourceKind.LocalFile, sourcePath, wrongHash));

        await action.Should().ThrowAsync<ImageHashMismatchException>();
        Directory.EnumerateFiles(cacheRoot, "*", SearchOption.AllDirectories)
            .Should().BeEmpty();
    }

    [Fact]
    public async Task Acquire_LocalFile_Resumes_From_Recorded_Offset()
    {
        using var workspace = new TestWorkspace();
        var sourcePath = workspace.CreateFile("source/install.wim", new string('a', 250_000));
        var cacheRoot = workspace.CreateDirectory("cache");
        var payload = await File.ReadAllBytesAsync(sourcePath);
        var source = new ImageSourceDescriptor(ImageSourceKind.LocalFile, sourcePath);
        var layout = new ImageCacheLayout(cacheRoot, source);
        Directory.CreateDirectory(layout.IncomingDirectory);
        var half = payload.Length / 2;
        await File.WriteAllBytesAsync(layout.PartPath, payload[..half]);
        await ImageTransferStateStore.WriteAsync(
            layout.StatePath,
            new IncomingTransferState(
                TotalBytes: payload.Length,
                SourceLength: payload.Length,
                SourceLastWriteUtcTicks: File.GetLastWriteTimeUtc(sourcePath).Ticks),
            CancellationToken.None);

        using var httpClient = CreateHttpClient(UnusedHandler());
        var service = new ImageAcquisitionService(
            new ImageCacheOptions { CacheRoot = cacheRoot },
            httpClient);
        var progress = new CollectingTransferProgress();

        var result = await service.AcquireAsync(source, progress);

        result.Sha256.Should().Be(Sha256Hex(payload));
        (await File.ReadAllBytesAsync(result.FilePath)).Should().Equal(payload);
        progress.Items.Should().Contain(item =>
            item.Stage == "复制" && item.BytesTransferred == half);
    }

    [Fact]
    public async Task Acquire_Http_Downloads_Once_And_Reuses_Hash_Cache()
    {
        using var workspace = new TestWorkspace();
        var cacheRoot = workspace.CreateDirectory("cache");
        var payload = Encoding.UTF8.GetBytes("http-image-content");
        var sha256 = Sha256Hex(payload);
        var handler = new StubHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            response.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
            return response;
        });
        using var httpClient = CreateHttpClient(handler);
        var service = new ImageAcquisitionService(
            new ImageCacheOptions { CacheRoot = cacheRoot },
            httpClient);
        var source = new ImageSourceDescriptor(
            ImageSourceKind.Http,
            "https://downloads.example.invalid/install.wim",
            sha256);

        var first = await service.AcquireAsync(source);
        var second = await service.AcquireAsync(source);

        handler.Requests.Should().ContainSingle();
        first.Deduplicated.Should().BeFalse();
        second.Deduplicated.Should().BeTrue();
        second.FilePath.Should().Be(first.FilePath);
        first.Sha256.Should().Be(sha256);
    }

    [Fact]
    public async Task Acquire_Http_Resumes_With_Range_And_IfRange()
    {
        using var workspace = new TestWorkspace();
        var cacheRoot = workspace.CreateDirectory("cache");
        var payload = Encoding.UTF8.GetBytes(new string('b', 40_000));
        var source = new ImageSourceDescriptor(
            ImageSourceKind.Http,
            "https://downloads.example.invalid/install.wim");
        var layout = new ImageCacheLayout(cacheRoot, source);
        Directory.CreateDirectory(layout.IncomingDirectory);
        var half = payload.Length / 2;
        await File.WriteAllBytesAsync(layout.PartPath, payload[..half]);
        await ImageTransferStateStore.WriteAsync(
            layout.StatePath,
            new IncomingTransferState(
                TotalBytes: payload.Length,
                ETag: "\"v1\""),
            CancellationToken.None);

        var handler = new StubHttpMessageHandler(request =>
        {
            var offset = request.Headers.Range?.Ranges.Single().From
                ?? throw new InvalidOperationException("请求缺少 Range。");
            return StubHttpMessageHandler.CreatePartialResponse(
                payload[(int)offset..],
                offset,
                payload.Length,
                "\"v1\"");
        });
        using var httpClient = CreateHttpClient(handler);
        var service = new ImageAcquisitionService(
            new ImageCacheOptions { CacheRoot = cacheRoot },
            httpClient);

        var result = await service.AcquireAsync(source);

        var request = handler.Requests.Should().ContainSingle().Subject;
        request.Range.Should().Be($"bytes={half}-");
        request.IfRange.Should().Be("\"v1\"");
        (await File.ReadAllBytesAsync(result.FilePath)).Should().Equal(payload);
    }

    private static StubHttpMessageHandler UnusedHandler()
        => new(_ => throw new InvalidOperationException("本测试不应发起 HTTP 请求。"));

    private static HttpClient CreateHttpClient(HttpMessageHandler handler)
        => new(handler, disposeHandler: false);

    private static string Sha256Hex(byte[] payload)
        => Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
}
