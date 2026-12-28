using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Software;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Software;

public sealed class SourceMirrorPostInstallerTests
{
    private const string MirrorUrl = "https://mirror.example/repo.git";
    private const string OfficialUrl = "https://github.com/acme/repo.git";
    private static readonly string[] MirrorConfigWriteArgs = ["config", "SCOOP_REPO", MirrorUrl];
    private static readonly string[] OfficialConfigWriteArgs = ["config", "SCOOP_REPO", OfficialUrl];
    private static readonly string[] BucketRemoveArgs = ["bucket", "rm", "main"];
    private static readonly string[] BucketAddArgs = ["bucket", "add", "main", MirrorUrl];

    [Fact]
    public async Task Apply_Writes_Config_And_Bucket_When_Current_Differs()
    {
        using var workspace = new TestWorkspace();
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var installer = new SourceMirrorPostInstaller(runner, CreateSelector(mirrorHealthy: true, officialHealthy: true), scoopRoot: workspace.Root);
        var entries = new List<SourceMirrorPostInstallDefinition>
        {
            new() { Group = "g1", ConfigKey = "SCOOP_REPO" },
            new() { Group = "g1", Bucket = "main" }
        };

        var outcomes = await installer.ApplyAsync(entries);

        outcomes.Should().HaveCount(2);
        outcomes.Should().OnlyContain(outcome => !outcome.FellBackToOfficial);
        runner.Requests.Should().Contain(request => request.FileName == "scoop"
            && request.Arguments.SequenceEqual(MirrorConfigWriteArgs));
        runner.Requests.Should().Contain(request => request.FileName == "scoop"
            && request.Arguments.SequenceEqual(BucketRemoveArgs));
        runner.Requests.Should().Contain(request => request.FileName == "scoop"
            && request.Arguments.SequenceEqual(BucketAddArgs));
        var removeIndex = runner.Requests.FindIndex(request => request.Arguments.Count == 3 && request.Arguments[0] == "bucket" && request.Arguments[1] == "rm");
        var addIndex = runner.Requests.FindIndex(request => request.Arguments.Count == 4 && request.Arguments[0] == "bucket" && request.Arguments[1] == "add");
        removeIndex.Should().BeGreaterThanOrEqualTo(0);
        addIndex.Should().BeGreaterThan(removeIndex);
    }

    [Fact]
    public async Task Apply_Skips_Writes_When_Values_Already_Optimal()
    {
        using var workspace = new TestWorkspace();
        var gitConfig = Path.Combine(workspace.Root, "buckets", "main", ".git", "config");
        Directory.CreateDirectory(Path.GetDirectoryName(gitConfig)!);
        File.WriteAllText(gitConfig, "[core]\n\trepositoryformatversion = 0\n[remote \"origin\"]\n\turl = " + MirrorUrl + "\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n");
        var runner = new FakeProcessRunner(request =>
        {
            if (request.FileName == "scoop" && request.Arguments.Count == 2 && request.Arguments[0] == "config")
            {
                return new ProcessResult(0, MirrorUrl, string.Empty, TimeSpan.Zero);
            }

            return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
        });
        var installer = new SourceMirrorPostInstaller(runner, CreateSelector(mirrorHealthy: true, officialHealthy: true), scoopRoot: workspace.Root);
        var entries = new List<SourceMirrorPostInstallDefinition>
        {
            new() { Group = "g1", ConfigKey = "SCOOP_REPO" },
            new() { Group = "g1", Bucket = "main" }
        };

        var outcomes = await installer.ApplyAsync(entries);

        outcomes.Should().HaveCount(2);
        outcomes.Should().OnlyContain(outcome => outcome.Commands.Count == 0);
        outcomes[0].Message.Should().Contain("已是当前最优源");
        outcomes[1].Message.Should().Contain("已是当前最优源");
        runner.Requests.Should().NotContain(request => request.FileName == "scoop" && request.Arguments.Count == 3 && request.Arguments[0] == "config");
        runner.Requests.Should().NotContain(request => request.FileName == "scoop" && request.Arguments.Count >= 2 && request.Arguments[0] == "bucket");
        runner.Requests.Should().NotContain(request => request.FileName == "git");
    }

    [Fact]
    public async Task Apply_Keeps_Zip_Installed_Bucket_Without_Git()
    {
        using var workspace = new TestWorkspace();
        Directory.CreateDirectory(Path.Combine(workspace.Root, "buckets", "main", "bucket"));
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var installer = new SourceMirrorPostInstaller(runner, CreateSelector(mirrorHealthy: true, officialHealthy: true), scoopRoot: workspace.Root);
        var entries = new List<SourceMirrorPostInstallDefinition>
        {
            new() { Group = "g1", Bucket = "main" }
        };

        var outcomes = await installer.ApplyAsync(entries);

        var outcome = outcomes.Should().ContainSingle().Subject;
        outcome.Message.Should().Contain("zip 解压安装");
        outcome.Commands.Should().BeEmpty();
        runner.Requests.Should().NotContain(request => request.FileName == "scoop" && request.Arguments.Count >= 2 && request.Arguments[0] == "bucket");
        runner.Requests.Should().NotContain(request => request.FileName == "git");
    }

    [Fact]
    public async Task Apply_Falls_Back_To_Official_When_All_Mirrors_Fail()
    {
        using var workspace = new TestWorkspace();
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var installer = new SourceMirrorPostInstaller(runner, CreateSelector(mirrorHealthy: false, officialHealthy: false), scoopRoot: workspace.Root);
        var entries = new List<SourceMirrorPostInstallDefinition>
        {
            new() { Group = "g1", ConfigKey = "SCOOP_REPO" }
        };

        var outcomes = await installer.ApplyAsync(entries);

        var outcome = outcomes.Should().ContainSingle().Subject;
        outcome.FellBackToOfficial.Should().BeTrue();
        outcome.Commands.Should().Contain($"scoop config SCOOP_REPO {OfficialUrl}");
        runner.Requests.Should().Contain(request => request.FileName == "scoop"
            && request.Arguments.SequenceEqual(OfficialConfigWriteArgs));
    }

    [Fact]
    public async Task Apply_Writes_Pip_Config_When_Current_Differs()
    {
        using var workspace = new TestWorkspace();
        var python = workspace.CreateFile(Path.Combine("python", "python.exe"), "fake");
        var runner = new FakeProcessRunner(request =>
            request.Arguments.Contains("get")
                ? new ProcessResult(1, string.Empty, "No such key", TimeSpan.Zero)
                : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var installer = new SourceMirrorPostInstaller(
            runner,
            CreateSelector(mirrorHealthy: true, officialHealthy: true),
            scoopRoot: workspace.Root,
            pythonExecutable: python);
        var entries = new List<SourceMirrorPostInstallDefinition>
        {
            new() { Group = "g1", PipConfigKey = "global.index-url" }
        };

        var outcomes = await installer.ApplyAsync(entries);

        var outcome = outcomes.Should().ContainSingle().Subject;
        outcome.Message.Should().Contain("已配置 global.index-url");
        outcome.Commands.Should().Contain($"python -m pip config set global.index-url {MirrorUrl}");
        runner.Requests[0].FileName.Should().Be(Path.GetFullPath(python));
        runner.Requests[0].Arguments.Should().Equal("-m", "pip", "config", "get", "global.index-url");
        runner.Requests[1].Arguments.Should().Equal("-m", "pip", "config", "set", "global.index-url", MirrorUrl);
    }

    [Fact]
    public async Task Apply_Skips_Pip_Config_Write_When_Already_Optimal()
    {
        using var workspace = new TestWorkspace();
        var python = workspace.CreateFile(Path.Combine("python", "python.exe"), "fake");
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, MirrorUrl + "/", string.Empty, TimeSpan.Zero));
        var installer = new SourceMirrorPostInstaller(
            runner,
            CreateSelector(mirrorHealthy: true, officialHealthy: true),
            scoopRoot: workspace.Root,
            pythonExecutable: python);
        var entries = new List<SourceMirrorPostInstallDefinition>
        {
            new() { Group = "g1", PipConfigKey = "global.index-url" }
        };

        var outcomes = await installer.ApplyAsync(entries);

        var outcome = outcomes.Should().ContainSingle().Subject;
        outcome.Message.Should().Contain("已是当前最优源");
        outcome.Commands.Should().BeEmpty();
        runner.Requests.Should().ContainSingle();
        runner.Requests[0].Arguments.Should().Equal("-m", "pip", "config", "get", "global.index-url");
    }

    [Fact]
    public async Task Apply_Pip_Config_Falls_Back_To_Official_Url_When_All_Mirrors_Fail()
    {
        using var workspace = new TestWorkspace();
        var python = workspace.CreateFile(Path.Combine("python", "python.exe"), "fake");
        var runner = new FakeProcessRunner(request =>
            request.Arguments.Contains("get")
                ? new ProcessResult(1, string.Empty, "No such key", TimeSpan.Zero)
                : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var installer = new SourceMirrorPostInstaller(
            runner,
            CreateSelector(mirrorHealthy: false, officialHealthy: false),
            scoopRoot: workspace.Root,
            pythonExecutable: python);
        var entries = new List<SourceMirrorPostInstallDefinition>
        {
            new() { Group = "g1", PipConfigKey = "global.index-url" }
        };

        var outcomes = await installer.ApplyAsync(entries);

        var outcome = outcomes.Should().ContainSingle().Subject;
        outcome.FellBackToOfficial.Should().BeTrue();
        outcome.Commands.Should().Contain($"python -m pip config set global.index-url {OfficialUrl}");
        runner.Requests.Should().Contain(request => request.Arguments.SequenceEqual(new[] { "-m", "pip", "config", "set", "global.index-url", OfficialUrl }));
    }

    private static SourceMirrorSelector CreateSelector(bool mirrorHealthy, bool officialHealthy)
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
                        new SourceMirrorCandidateDefinition { Id = "official", Url = OfficialUrl, Official = true },
                        new SourceMirrorCandidateDefinition { Id = "mirror", Url = MirrorUrl }
                    ]
                }
            ]
        };
        var probe = new FakeProbe(candidate =>
        {
            var healthy = candidate.IsMirror ? mirrorHealthy : officialHealthy;
            return healthy
                ? new DownloadRouteProbeResult(candidate.Id, candidate.Uri, true, TimeSpan.FromMilliseconds(candidate.IsMirror ? 10 : 100), candidate.IsMirror ? 5_000_000 : 100_000, null)
                : new DownloadRouteProbeResult(candidate.Id, candidate.Uri, false, TimeSpan.Zero, 0, "timeout");
        });
        return new SourceMirrorSelector(policy, new DownloadRouteSelector(probe));
    }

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

    private sealed class FakeProcessRunner : IProcessRunner
    {
        private readonly Func<ProcessRequest, ProcessResult> _func;

        public FakeProcessRunner(Func<ProcessRequest, ProcessResult> func) => _func = func;

        public List<ProcessRequest> Requests { get; } = [];

        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(_func(request));
        }
    }
}
