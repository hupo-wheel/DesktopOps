using System.Net;
using System.Text;
using DesktopOps.Core.Images;
using DesktopOps.Infrastructure.Images.Routing;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class SourceRoutingTests
{
    private const string Ed2kLink =
        "ed2k://|file|Win11.iso|1000|0123456789ABCDEF0123456789ABCDEF|/";
    private const string MagnetLink =
        "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Win11.iso&xl=1000";

    [Fact]
    public void BatchParser_Merges_Same_Identity_Ed2k_And_Magnet()
    {
        var result = ImageSourceBatchParser.Parse($"{Ed2kLink}\n{MagnetLink}", ImageSourceKind.Ed2k);

        result.Succeeded.Should().BeTrue();
        result.Candidates.Should().HaveCount(2);
        result.Candidates[0].Kind.Should().Be(ImageSourceKind.Ed2k);
        result.Candidates[0].ProtocolHash.Should().Be("0123456789abcdef0123456789abcdef");
        result.Candidates[0].SizeBytes.Should().Be(1000);
        result.Candidates[1].Kind.Should().Be(ImageSourceKind.BitTorrent);
        result.Candidates[1].ProtocolHash.Should().Be("0123456789abcdef0123456789abcdef01234567");
    }

    [Fact]
    public void BatchParser_Rejects_Mismatched_Size_Identity()
    {
        var other = "magnet:?xt=urn:btih:ffffffffffffffffffffffffffffffffffffffff&dn=Win11.iso&xl=2000";

        var result = ImageSourceBatchParser.Parse($"{Ed2kLink}\n{other}", ImageSourceKind.Ed2k);

        result.Succeeded.Should().BeFalse();
        result.Errors.Should().Contain(error => error.Contains("大小不一致", StringComparison.Ordinal));
    }

    [Fact]
    public void BatchParser_Detects_Multiple_Protocols_And_Deduplicates()
    {
        var text = """
            https://mirror.example.invalid/Win11.iso
            ed2k://|file|Win11.iso|1000|0123456789ABCDEF0123456789ABCDEF|/
            ed2k://|file|Win11.iso|1000|0123456789ABCDEF0123456789ABCDEF|/
            """;

        var result = ImageSourceBatchParser.Parse(text, ImageSourceKind.LocalFile);

        result.Succeeded.Should().BeTrue();
        result.Candidates.Should().HaveCount(2);
        result.Candidates[0].Kind.Should().Be(ImageSourceKind.Http);
        result.Candidates[1].Kind.Should().Be(ImageSourceKind.Ed2k);
    }

    [Fact]
    public void BatchParser_Reports_Invalid_Line()
    {
        var result = ImageSourceBatchParser.Parse($"{Ed2kLink}\nnot-a-valid-link", ImageSourceKind.Ed2k);

        result.Succeeded.Should().BeFalse();
        result.Errors.Should().Contain(error => error.Contains("第 2 行", StringComparison.Ordinal));
    }

    [Fact]
    public void Router_Puts_Available_Source_Before_Zero_Source_Despite_Priority()
    {
        var bt = Candidate("bt", ImageSourceKind.BitTorrent, 0);
        var ed2k = Candidate("ed2k", ImageSourceKind.Ed2k, 1);
        var probes = new Dictionary<string, SourceRouteProbe>(StringComparer.Ordinal)
        {
            ["bt"] = new(false, 0, 1000, "探测窗口内未取得元数据"),
            ["ed2k"] = new(true, 4, 800, "4 源")
        };

        var ranked = SourceRouter.Rank(
            [bt, ed2k],
            probes,
            new Dictionary<string, SourceRouteMetrics>(),
            SourceRoutingPolicy.Default,
            DateTimeOffset.UtcNow);

        ranked[0].Candidate.Id.Should().Be("ed2k");
        ranked[1].Candidate.Id.Should().Be("bt");
    }

    [Fact]
    public void Router_Prefers_Higher_Protocol_Priority_When_Both_Available()
    {
        var ed2k = Candidate("ed2k", ImageSourceKind.Ed2k, 0);
        var bt = Candidate("bt", ImageSourceKind.BitTorrent, 1);
        var probes = new Dictionary<string, SourceRouteProbe>(StringComparer.Ordinal)
        {
            ["ed2k"] = new(true, 10, 100, "10 源"),
            ["bt"] = new(true, 2, 800, "2 节点")
        };

        var ranked = SourceRouter.Rank(
            [ed2k, bt],
            probes,
            new Dictionary<string, SourceRouteMetrics>(),
            SourceRoutingPolicy.Default,
            DateTimeOffset.UtcNow);

        ranked[0].Candidate.Id.Should().Be("bt");
    }

    [Fact]
    public void Router_Demotes_Cooling_Candidate()
    {
        var first = Candidate("a", ImageSourceKind.Ed2k, 0);
        var second = Candidate("b", ImageSourceKind.Ed2k, 1);
        var probes = new Dictionary<string, SourceRouteProbe>(StringComparer.Ordinal)
        {
            ["a"] = new(true, 5, 100),
            ["b"] = new(true, 1, 200)
        };
        var history = new Dictionary<string, SourceRouteMetrics>(StringComparer.Ordinal)
        {
            ["a"] = new("a", ImageSourceKind.Ed2k, 0, 0, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5), DateTimeOffset.UtcNow)
        };

        var ranked = SourceRouter.Rank(
            [first, second],
            probes,
            history,
            SourceRoutingPolicy.Default,
            DateTimeOffset.UtcNow);

        ranked[0].Candidate.Id.Should().Be("b");
    }

    [Fact]
    public void PolicyLoader_Parses_Manifest_Values()
    {
        const string yaml = """
            schemaVersion: 1
            kind: image.source-routing
            protocolPriority:
              BitTorrent: 70
              Ed2k: 40
            probeTimeoutSeconds: 12
            noProgressSwitchSeconds: 30
            cooldownMinutes: 5
            """;

        var policy = SourceRoutingPolicyLoader.Parse(yaml);

        policy.ProtocolPriority[ImageSourceKind.BitTorrent].Should().Be(70);
        policy.ProtocolPriority[ImageSourceKind.Ed2k].Should().Be(40);
        policy.ProbeTimeout.Should().Be(TimeSpan.FromSeconds(12));
        policy.NoProgressSwitchTimeout.Should().Be(TimeSpan.FromSeconds(30));
        policy.Cooldown.Should().Be(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void MetricsStore_Updates_Ewma_And_Cooldown()
    {
        using var workspace = new TempDirectory();
        var store = new SourceMetricsStore(Path.Combine(workspace.Path, "routing.json"));
        var candidate = Candidate("id-1", ImageSourceKind.Ed2k, 0);
        var now = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

        store.RecordSuccess(candidate, 1000, now);
        store.RecordSuccess(candidate, 3000, now.AddSeconds(1));
        var metrics = store.Load()[candidate.Id];
        metrics.ThroughputBytesPerSecond.Should().BeApproximately(1600, 0.01);
        metrics.SuccessCount.Should().Be(2);

        store.RecordFailure(candidate, TimeSpan.FromMinutes(10), now.AddSeconds(2));
        var reloaded = new SourceMetricsStore(Path.Combine(workspace.Path, "routing.json")).Load()[candidate.Id];
        reloaded.FailureCount.Should().Be(1);
        reloaded.CooldownUntilUtc.Should().Be(now.AddSeconds(2).AddMinutes(10));
    }

    [Fact]
    public async Task RoutedService_Switches_On_Exception_And_Records_Metrics()
    {
        using var workspace = new TempDirectory();
        var inner = new ScriptedAcquisitionService(workspace.Path)
        {
            Handler = (source, _, _) =>
            {
                if (source.Kind == ImageSourceKind.BitTorrent)
                {
                    throw new ImageAcquisitionException("BT 元数据超时");
                }

                return Task.FromResult(Result(source, 1000));
            }
        };
        var probe = new FakeProbeService(new Dictionary<string, SourceRouteProbe>(StringComparer.Ordinal)
        {
            ["bt"] = new(true, 2, 100),
            ["ed2k"] = new(true, 5, 800)
        });
        var store = new SourceMetricsStore(Path.Combine(workspace.Path, "routing.json"));
        var service = new RoutedImageAcquisitionService(inner, probe, store, FastPolicy());
        var batch = new ImageSourceBatch([Candidate("bt", ImageSourceKind.BitTorrent, 0), Candidate("ed2k", ImageSourceKind.Ed2k, 1)]);
        var progress = new ListProgress();

        var result = await service.AcquireAsync(batch, progress, CancellationToken.None);

        result.SizeBytes.Should().Be(1000);
        inner.Attempts.Should().Equal(ImageSourceKind.BitTorrent, ImageSourceKind.Ed2k);
        store.Load()["bt"].FailureCount.Should().BeGreaterThanOrEqualTo(1);
        store.Load()["ed2k"].SuccessCount.Should().Be(1);
        progress.Messages.Should().Contain(message => message.Contains("自动切换", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RoutedService_Switches_When_Candidate_Stalls()
    {
        using var workspace = new TempDirectory();
        var inner = new ScriptedAcquisitionService(workspace.Path)
        {
            Handler = async (source, progress, cancellationToken) =>
            {
                if (source.Kind == ImageSourceKind.BitTorrent)
                {
                    progress?.Report(new ImageTransferProgress("下载", 0, 1000, "等待元数据"));
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }

                return Result(source, 1000);
            }
        };
        var probe = new FakeProbeService(new Dictionary<string, SourceRouteProbe>(StringComparer.Ordinal)
        {
            ["bt"] = new(true, 2, 100),
            ["ed2k"] = new(true, 5, 800)
        });
        var service = new RoutedImageAcquisitionService(
            inner,
            probe,
            new SourceMetricsStore(Path.Combine(workspace.Path, "routing.json")),
            FastPolicy());
        var batch = new ImageSourceBatch([Candidate("bt", ImageSourceKind.BitTorrent, 0), Candidate("ed2k", ImageSourceKind.Ed2k, 1)]);

        var result = await service.AcquireAsync(batch, null, CancellationToken.None);

        result.SizeBytes.Should().Be(1000);
        inner.Attempts.Should().Equal(ImageSourceKind.BitTorrent, ImageSourceKind.Ed2k);
    }

    [Fact]
    public async Task RoutedService_Rejects_Wrong_Size_Candidate_And_Tries_Next()
    {
        using var workspace = new TempDirectory();
        var inner = new ScriptedAcquisitionService(workspace.Path)
        {
            Handler = (source, _, _) => Task.FromResult(
                Result(source, source.Kind == ImageSourceKind.BitTorrent ? 999 : 1000))
        };
        var probe = new FakeProbeService(new Dictionary<string, SourceRouteProbe>(StringComparer.Ordinal)
        {
            ["bt"] = new(true, 2, 100),
            ["ed2k"] = new(true, 5, 800)
        });
        var service = new RoutedImageAcquisitionService(
            inner,
            probe,
            new SourceMetricsStore(Path.Combine(workspace.Path, "routing.json")),
            FastPolicy());
        var batch = new ImageSourceBatch([Candidate("bt", ImageSourceKind.BitTorrent, 0), Candidate("ed2k", ImageSourceKind.Ed2k, 1)]);

        var result = await service.AcquireAsync(batch, null, CancellationToken.None);

        result.SizeBytes.Should().Be(1000);
        inner.Attempts.Should().Equal(ImageSourceKind.BitTorrent, ImageSourceKind.Ed2k);
    }

    [Fact]
    public async Task RoutedService_Single_Candidate_Delegates_Without_Probing()
    {
        using var workspace = new TempDirectory();
        var inner = new ScriptedAcquisitionService(workspace.Path)
        {
            Handler = (source, _, _) => Task.FromResult(Result(source, 1000))
        };
        var probe = new FakeProbeService(new Dictionary<string, SourceRouteProbe>());
        var service = new RoutedImageAcquisitionService(
            inner,
            probe,
            new SourceMetricsStore(Path.Combine(workspace.Path, "routing.json")),
            FastPolicy());
        var batch = new ImageSourceBatch([Candidate("ed2k", ImageSourceKind.Ed2k, 0)]);

        var result = await service.AcquireAsync(batch, null, CancellationToken.None);

        result.SizeBytes.Should().Be(1000);
        probe.Calls.Should().Be(0);
        inner.Attempts.Should().Equal(ImageSourceKind.Ed2k);
    }

    [Fact]
    public async Task ProbeService_Probes_Local_File_And_Http_Head()
    {
        using var workspace = new TempDirectory();
        var file = Path.Combine(workspace.Path, "image.iso");
        await File.WriteAllBytesAsync(file, new byte[32]);
        var handler = new FakeHttpHandler();
        using var httpClient = new HttpClient(handler);
        var probe = new SourceProbeService(httpClient, string.Empty);
        var local = new ImageSourceCandidate("local", ImageSourceKind.LocalFile, file, "image.iso", 32, null, 0);
        var http = new ImageSourceCandidate("http", ImageSourceKind.Http, "https://mirror.example.invalid/image.iso", "image.iso", null, null, 1);

        var results = await probe.ProbeAsync(
            [local, http],
            new SourceRoutingPolicy(SourceRoutingPolicy.Default.ProtocolPriority, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(1)),
            CancellationToken.None);

        results["local"].Reachable.Should().BeTrue();
        results["local"].SourceCount.Should().Be(-1);
        results["http"].Reachable.Should().BeTrue();
        results["http"].SourceCount.Should().Be(-1);
        handler.Methods.Should().Contain(HttpMethod.Head);
    }

    [Fact]
    public async Task ProbeService_Uses_Tracker_Scrape_For_BT_Peer_Count()
    {
        using var workspace = new TempDirectory();
        var manifest = Path.Combine(workspace.Path, "trackers.yaml");
        await File.WriteAllTextAsync(
            manifest,
            "schemaVersion: 1\nkind: bt.trackers\ntrackers:\n  - http://tracker.example.invalid:1337/announce\n");
        using var httpClient = new HttpClient(new ScrapeHttpHandler());
        var probe = new SourceProbeService(httpClient, string.Empty, manifest);
        var bt = new ImageSourceCandidate(
            "bt",
            ImageSourceKind.BitTorrent,
            "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Win10.iso&xl=6985566208",
            "Win10.iso",
            6985566208,
            "0123456789abcdef0123456789abcdef01234567",
            0);

        var results = await probe.ProbeAsync([bt], FastPolicy(), CancellationToken.None);

        results["bt"].Reachable.Should().BeTrue();
        results["bt"].SourceCount.Should().Be(204);
    }

    private static ImageSourceCandidate Candidate(string id, ImageSourceKind kind, int order)
        => new(id, kind, $"{kind}://{id}", "Win11.iso", 1000, null, order);

    private static SourceRoutingPolicy FastPolicy() => new(
        SourceRoutingPolicy.Default.ProtocolPriority,
        TimeSpan.FromSeconds(1),
        TimeSpan.FromMilliseconds(200),
        TimeSpan.FromMinutes(1));

    private static CachedImage Result(ImageSourceDescriptor source, long size)
        => new(
            Path.Combine(Path.GetTempPath(), source.Kind + "-image.bin"),
            "Win11.iso",
            size,
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
            source.Kind,
            source.Location,
            Deduplicated: false);

    private sealed class ScriptedAcquisitionService(string cacheRoot) : IImageAcquisitionService
    {
        public Func<ImageSourceDescriptor, IProgress<ImageTransferProgress>?, CancellationToken, Task<CachedImage>> Handler { get; set; }
            = (_, _, _) => throw new InvalidOperationException("未设置处理器。");

        public List<ImageSourceKind> Attempts { get; } = [];

        public string CacheRoot { get; } = cacheRoot;

        public Task<CachedImage> AcquireAsync(
            ImageSourceDescriptor source,
            IProgress<ImageTransferProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Attempts.Add(source.Kind);
            return Handler(source, progress, cancellationToken);
        }
    }

    private sealed class FakeProbeService(IReadOnlyDictionary<string, SourceRouteProbe> results) : ISourceProbeService
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyDictionary<string, SourceRouteProbe>> ProbeAsync(
            IReadOnlyList<ImageSourceCandidate> candidates,
            SourceRoutingPolicy policy,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(results);
        }
    }

    private sealed class ListProgress : IProgress<ImageTransferProgress>
    {
        public List<string> Messages { get; } = [];

        public void Report(ImageTransferProgress value)
        {
            if (!string.IsNullOrWhiteSpace(value.Message))
            {
                Messages.Add(value.Message);
            }
        }
    }

    private sealed class FakeHttpHandler : HttpMessageHandler
    {
        public List<HttpMethod> Methods { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Methods.Add(request.Method);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Array.Empty<byte>())
            });
        }
    }

    private sealed class ScrapeHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = "d5:filesd20:0123456789abcdef0123d8:completei59e10:downloadedi1416e10:incompletei145eeee";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.Latin1.GetBytes(body))
            });
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "desktopops-routing-" + Guid.NewGuid().ToString("N"));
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
            }
        }
    }
}
