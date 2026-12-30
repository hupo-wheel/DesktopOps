using DesktopOps.Infrastructure.Software;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Software;

public sealed class SourceMirrorSelectorTests
{
    [Fact]
    public async Task Select_Ranks_Healthy_Mirrors_By_Latency_And_Throughput()
    {
        var policy = CreatePolicy();
        var probe = new FakeProbe(candidate => candidate.Id switch
        {
            "fast" => new DownloadRouteProbeResult(candidate.Id, candidate.Uri, true, TimeSpan.FromMilliseconds(20), 9_000_000, null),
            "slow" => new DownloadRouteProbeResult(candidate.Id, candidate.Uri, true, TimeSpan.FromMilliseconds(200), 100_000, null),
            _ => new DownloadRouteProbeResult(candidate.Id, candidate.Uri, true, TimeSpan.FromMilliseconds(500), 10_000, null)
        });
        var selector = new SourceMirrorSelector(policy, new DownloadRouteSelector(probe));

        var choice = await selector.SelectAsync("g1");

        choice.Best.Id.Should().Be("fast");
        choice.Status.Should().Be(MirrorSelectionStatus.MeasuredBest);
        choice.FellBackToOfficial.Should().BeFalse();
        choice.DegradedFallback.Should().BeFalse();
        choice.Ranked.Select(candidate => candidate.Id).Should().Equal("fast", "slow", "official");
    }

    [Fact]
    public async Task Select_Falls_Back_To_Official_When_All_Candidates_Unhealthy()
    {
        var policy = CreatePolicy();
        var probe = new FakeProbe(candidate => new DownloadRouteProbeResult(candidate.Id, candidate.Uri, false, TimeSpan.Zero, 0, "timeout"));
        var selector = new SourceMirrorSelector(policy, new DownloadRouteSelector(probe));

        var choice = await selector.SelectAsync("g1");

        choice.Best.Id.Should().Be("official");
        choice.Best.Official.Should().BeTrue();
        choice.Status.Should().Be(MirrorSelectionStatus.OfficialFallback);
        choice.FellBackToOfficial.Should().BeTrue();
        choice.DegradedFallback.Should().BeFalse();
        choice.Reason.Should().Contain("官方");
    }

    [Fact]
    public async Task Select_Probes_Zip_Url_When_Candidate_Has_One()
    {
        var policy = new RoutePolicySection
        {
            LatencyWeight = 0.6,
            ThroughputWeight = 0.4,
            CacheMinutes = 0,
            SourceMirrorGroups =
            [
                new SourceMirrorGroupDefinition
                {
                    Id = "g1",
                    Kind = "gitRepo",
                    Candidates =
                    [
                        new SourceMirrorCandidateDefinition
                        {
                            Id = "official",
                            Url = "https://github.com/acme/repo.git",
                            ZipUrl = "https://github.com/acme/repo/archive/master.zip",
                            Official = true
                        },
                        new SourceMirrorCandidateDefinition
                        {
                            Id = "gh-proxy",
                            Url = "https://gh-proxy.com/https://github.com/acme/repo.git",
                            ZipUrl = "https://gh-proxy.com/https://github.com/acme/repo/archive/master.zip"
                        }
                    ]
                }
            ]
        };
        var probedUris = new List<string>();
        var probe = new FakeProbe(candidate =>
        {
            probedUris.Add(candidate.Uri.AbsoluteUri);
            var healthy = candidate.Id == "gh-proxy";
            return new DownloadRouteProbeResult(candidate.Id, candidate.Uri, healthy, TimeSpan.FromMilliseconds(50), 1_000_000, healthy ? null : "timeout");
        });
        var selector = new SourceMirrorSelector(policy, new DownloadRouteSelector(probe));

        var choice = await selector.SelectAsync("g1");

        choice.Best.Id.Should().Be("gh-proxy");
        probedUris.Should().Contain("https://gh-proxy.com/https://github.com/acme/repo/archive/master.zip");
        probedUris.Should().Contain("https://github.com/acme/repo/archive/master.zip");
        probedUris.Should().NotContain("https://gh-proxy.com/https://github.com/acme/repo.git");
    }

    [Fact]
    public async Task Select_Probes_Probe_Url_Over_Zip_Url_And_Url()
    {
        var policy = new RoutePolicySection
        {
            LatencyWeight = 0.6,
            ThroughputWeight = 0.4,
            CacheMinutes = 0,
            SourceMirrorGroups =
            [
                new SourceMirrorGroupDefinition
                {
                    Id = "pip-index",
                    Kind = "pypiIndex",
                    Candidates =
                    [
                        new SourceMirrorCandidateDefinition
                        {
                            Id = "official",
                            Url = "https://pypi.org/simple",
                            ProbeUrl = "https://pypi.org/simple/uv/",
                            Official = true
                        },
                        new SourceMirrorCandidateDefinition
                        {
                            Id = "tuna",
                            Url = "https://pypi.tuna.tsinghua.edu.cn/simple",
                            ProbeUrl = "https://pypi.tuna.tsinghua.edu.cn/simple/uv/"
                        }
                    ]
                }
            ]
        };
        var probedUris = new List<string>();
        var probe = new FakeProbe(candidate =>
        {
            probedUris.Add(candidate.Uri.AbsoluteUri);
            var healthy = candidate.Id == "tuna";
            return new DownloadRouteProbeResult(candidate.Id, candidate.Uri, healthy, TimeSpan.FromMilliseconds(50), 1_000_000, healthy ? null : "timeout");
        });
        var selector = new SourceMirrorSelector(policy, new DownloadRouteSelector(probe));

        var choice = await selector.SelectAsync("pip-index");

        choice.Best.Id.Should().Be("tuna");
        probedUris.Should().OnlyContain(uri => uri.EndsWith("/simple/uv/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Select_Prefers_Healthy_Non_Official_Even_When_Official_Is_Faster()
    {
        var policy = CreatePolicy();
        var probe = new FakeProbe(candidate => candidate.Id switch
        {
            "official" => new DownloadRouteProbeResult(candidate.Id, candidate.Uri, true, TimeSpan.FromMilliseconds(5), 20_000_000, null),
            "fast" => new DownloadRouteProbeResult(candidate.Id, candidate.Uri, true, TimeSpan.FromMilliseconds(80), 2_000_000, null),
            "slow" => new DownloadRouteProbeResult(candidate.Id, candidate.Uri, true, TimeSpan.FromMilliseconds(300), 100_000, null),
            _ => new DownloadRouteProbeResult(candidate.Id, candidate.Uri, false, TimeSpan.Zero, 0, "timeout")
        });
        var selector = new SourceMirrorSelector(policy, new DownloadRouteSelector(probe));

        var choice = await selector.SelectAsync("g1");

        choice.Best.Id.Should().Be("fast", "CN 镜像健康时即使官方更快也应走非官方镜像");
        choice.FellBackToOfficial.Should().BeFalse();
        choice.Ranked.Select(candidate => candidate.Id).Should().Equal("fast", "slow", "official");
    }

    [Fact]
    public async Task Select_Throws_For_Unknown_Group()
    {
        var selector = new SourceMirrorSelector(CreatePolicy(), new DownloadRouteSelector(new FakeProbe(_ => throw new InvalidOperationException())));

        var act = () => selector.SelectAsync("missing");

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*镜像组*");
    }

    [Fact]
    public void MatchFilePaths_Detects_Existing_File_And_Ignores_Missing()
    {
        using var workspace = new TestWorkspace();
        var existing = workspace.CreateFile(Path.Combine("scoop", "shims", "scoop.cmd"), "shim");
        var missing = Path.Combine(workspace.Root, "not-there", "scoop.cmd");

        SoftwareInstallationMatcher.MatchFilePaths([existing]).Should().BeTrue();
        SoftwareInstallationMatcher.MatchFilePaths([missing]).Should().BeFalse();
        SoftwareInstallationMatcher.MatchFilePaths([missing, existing]).Should().BeTrue();
        SoftwareInstallationMatcher.MatchFilePaths([]).Should().BeFalse();
        SoftwareInstallationMatcher.MatchFilePaths(["relative/path/scoop.cmd"]).Should().BeFalse();
    }

    [Fact]
    public async Task Select_Marks_Probeless_Degraded_Result_As_DegradedFallback()
    {
        var policy = CreatePolicy();
        var routeSelector = new Moq.Mock<IDownloadRouteSelector>();
        routeSelector.Setup(selector => selector.SelectAsync(
                Moq.It.IsAny<IReadOnlyList<DownloadCandidate>>(),
                Moq.It.IsAny<RoutePolicySection?>(),
                Moq.It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DownloadRouteChoice(
                policy.SourceMirrorGroups[0].Candidates.Select(candidate =>
                    new DownloadCandidate(candidate.Id!, new Uri(candidate.Url!), candidate.Official != true)).ToList(),
                [],
                "no probes"));

        var choice = await new SourceMirrorSelector(policy, routeSelector.Object).SelectAsync("g1");

        choice.Status.Should().Be(MirrorSelectionStatus.ProbelessDegraded);
        choice.DegradedFallback.Should().BeTrue();
        choice.FellBackToOfficial.Should().BeFalse();
        choice.Reason.Should().Contain("未执行实测探测");
    }

    [Fact]
    public void Constructor_Rejects_Duplicate_And_NonHttps_Candidates()
    {
        var duplicate = CreatePolicy();
        duplicate.SourceMirrorGroups[0].Candidates.Add(
            new SourceMirrorCandidateDefinition { Id = "fast", Url = "https://other.example/repo.git" });
        var duplicateAct = () => new SourceMirrorSelector(duplicate, new Moq.Mock<IDownloadRouteSelector>().Object);
        duplicateAct.Should().Throw<SoftwareCatalogException>().WithMessage("*重复*");

        var insecure = CreatePolicy();
        insecure.SourceMirrorGroups[0].Candidates[1].ProbeUrl = "http://fast.example/probe";
        var insecureAct = () => new SourceMirrorSelector(insecure, new Moq.Mock<IDownloadRouteSelector>().Object);
        insecureAct.Should().Throw<SoftwareCatalogException>().WithMessage("*HTTPS*");
    }

    private static RoutePolicySection CreatePolicy()
        => new()
        {
            LatencyWeight = 0.6,
            ThroughputWeight = 0.4,
            CacheMinutes = 0,
            SourceMirrorGroups =
            [
                new SourceMirrorGroupDefinition
                {
                    Id = "g1",
                    Kind = "gitRepo",
                    Candidates =
                    [
                        new SourceMirrorCandidateDefinition { Id = "official", Url = "https://github.com/acme/repo.git", Official = true },
                        new SourceMirrorCandidateDefinition { Id = "fast", Url = "https://fast.example/repo.git" },
                        new SourceMirrorCandidateDefinition { Id = "slow", Url = "https://slow.example/repo.git" }
                    ]
                }
            ]
        };

    private sealed class FakeProbe : IDownloadRouteProbe
    {
        private readonly Func<DownloadCandidate, DownloadRouteProbeResult> _func;

        public FakeProbe(Func<DownloadCandidate, DownloadRouteProbeResult> func) => _func = func;

        public Task<DownloadRouteProbeResult> ProbeAsync(
            DownloadCandidate candidate,
            RoutePolicySection policy,
            CancellationToken cancellationToken = default)
            => Task.FromResult(_func(candidate));
    }
}
