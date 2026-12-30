using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Software;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Software;

public sealed class SourceMirrorPostInstallerTests
{
    private const string MirrorUrl = "https://mirror.example/repo.git";
    private const string OldMirrorUrl = "https://old.example/repo.git";
    private const string OfficialUrl = "https://github.com/acme/repo.git";
    private static readonly string[] MirrorConfigWriteArgs = ["config", "SCOOP_REPO", MirrorUrl];
    private static readonly string[] OfficialConfigWriteArgs = ["config", "SCOOP_REPO", OfficialUrl];
    private static readonly string[] BucketRemoveArgs = ["bucket", "rm", "main"];
    private static readonly string[] BucketAddArgs = ["bucket", "add", "main", MirrorUrl];

    [Fact]
    public async Task Apply_Writes_Config_And_Bucket_When_Current_Differs()
    {
        using var workspace = new TestWorkspace();
        CreateBucketGitConfig(workspace.Root, OldMirrorUrl);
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
        outcomes.Should().OnlyContain(outcome => outcome.Status == MirrorSelectionStatus.MeasuredBest);
        outcomes.Should().OnlyContain(outcome => outcome.Message.Contains("实测胜出", StringComparison.Ordinal));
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
    public async Task Apply_Adds_Missing_Bucket_Without_Remove()
    {
        using var workspace = new TestWorkspace();
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var installer = new SourceMirrorPostInstaller(runner, CreateSelector(mirrorHealthy: true, officialHealthy: true), scoopRoot: workspace.Root);
        var entries = new List<SourceMirrorPostInstallDefinition>
        {
            new() { Group = "g1", Bucket = "main" }
        };

        var outcomes = await installer.ApplyAsync(entries);

        var outcome = outcomes.Should().ContainSingle().Subject;
        outcome.Message.Should().Contain("已将 main bucket 指向 mirror");
        outcome.Commands.Should().Equal($"scoop bucket add main {MirrorUrl}");
        runner.Requests.Should().NotContain(request => request.FileName == "scoop"
            && request.Arguments.Count >= 2 && request.Arguments[0] == "bucket" && request.Arguments[1] == "rm");
        runner.Requests.Should().Contain(request => request.FileName == "scoop"
            && request.Arguments.SequenceEqual(BucketAddArgs));
    }

    [Fact]
    public async Task Apply_Bucket_Aborts_When_Remove_Fails()
    {
        using var workspace = new TestWorkspace();
        CreateBucketGitConfig(workspace.Root, OldMirrorUrl);
        var runner = new FakeProcessRunner(request =>
            request.Arguments.Count >= 2 && request.Arguments[0] == "bucket" && request.Arguments[1] == "rm"
                ? new ProcessResult(3, string.Empty, "remove failed", TimeSpan.Zero)
                : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var installer = new SourceMirrorPostInstaller(runner, CreateSelector(mirrorHealthy: true, officialHealthy: true), scoopRoot: workspace.Root);
        var entries = new List<SourceMirrorPostInstallDefinition>
        {
            new() { Group = "g1", Bucket = "main" }
        };

        var outcomes = await installer.ApplyAsync(entries);

        var outcome = outcomes.Should().ContainSingle().Subject;
        outcome.Message.Should().Contain("退出码 3");
        outcome.Message.Should().Contain("保留现值");
        outcome.Commands.Should().BeEmpty();
        runner.Requests.Should().NotContain(request => request.Arguments.Count >= 2
            && request.Arguments[0] == "bucket" && request.Arguments[1] == "add");
    }

    [Fact]
    public async Task Apply_Bucket_Restores_Previous_Source_When_Add_Fails()
    {
        using var workspace = new TestWorkspace();
        CreateBucketGitConfig(workspace.Root, OldMirrorUrl);
        var addNewArgs = new[] { "bucket", "add", "main", MirrorUrl };
        var addOldArgs = new[] { "bucket", "add", "main", OldMirrorUrl };
        var runner = new FakeProcessRunner(request =>
        {
            if (request.Arguments.SequenceEqual(addNewArgs))
            {
                return new ProcessResult(1, string.Empty, "add failed", TimeSpan.Zero);
            }

            if (request.Arguments.SequenceEqual(addOldArgs))
            {
                return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
            }

            return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
        });
        var installer = new SourceMirrorPostInstaller(runner, CreateSelector(mirrorHealthy: true, officialHealthy: true), scoopRoot: workspace.Root);
        var entries = new List<SourceMirrorPostInstallDefinition>
        {
            new() { Group = "g1", Bucket = "main" }
        };

        var outcomes = await installer.ApplyAsync(entries);

        var outcome = outcomes.Should().ContainSingle().Subject;
        outcome.Message.Should().Contain("已恢复原源");
        outcome.Message.Should().NotContain("保留现值");
        outcome.Commands.Should().Contain("scoop bucket rm main");
        outcome.Commands.Should().Contain($"scoop bucket add main {OldMirrorUrl}");
        outcome.Commands.Should().NotContain($"scoop bucket add main {MirrorUrl}");
        var addNewIndex = runner.Requests.FindIndex(request => request.Arguments.SequenceEqual(addNewArgs));
        var addOldIndex = runner.Requests.FindIndex(request => request.Arguments.SequenceEqual(addOldArgs));
        addOldIndex.Should().BeGreaterThan(addNewIndex);
    }

    [Fact]
    public async Task Apply_Bucket_Reports_Manual_Recovery_When_Rollback_Fails()
    {
        using var workspace = new TestWorkspace();
        CreateBucketGitConfig(workspace.Root, OldMirrorUrl);
        var addNewArgs = new[] { "bucket", "add", "main", MirrorUrl };
        var addOldArgs = new[] { "bucket", "add", "main", OldMirrorUrl };
        var runner = new FakeProcessRunner(request =>
        {
            if (request.Arguments.SequenceEqual(addNewArgs))
            {
                return new ProcessResult(1, string.Empty, "add failed", TimeSpan.Zero);
            }

            if (request.Arguments.SequenceEqual(addOldArgs))
            {
                return new ProcessResult(2, string.Empty, "restore failed", TimeSpan.Zero);
            }

            return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
        });
        var installer = new SourceMirrorPostInstaller(runner, CreateSelector(mirrorHealthy: true, officialHealthy: true), scoopRoot: workspace.Root);
        var entries = new List<SourceMirrorPostInstallDefinition>
        {
            new() { Group = "g1", Bucket = "main" }
        };

        var outcomes = await installer.ApplyAsync(entries);

        var outcome = outcomes.Should().ContainSingle().Subject;
        outcome.Message.Should().Contain("原 bucket 可能缺失");
        outcome.Message.Should().Contain($"scoop bucket add main {OldMirrorUrl}");
        outcome.Commands.Should().NotContain($"scoop bucket add main {MirrorUrl}");
        outcome.Commands.Should().NotContain($"scoop bucket add main {OldMirrorUrl}");
    }

    [Fact]
    public async Task Apply_Does_Not_Record_Failed_Config_Command()
    {
        using var workspace = new TestWorkspace();
        var runner = new FakeProcessRunner(request =>
            request.Arguments.Count == 3 && request.Arguments[0] == "config"
                ? new ProcessResult(4, string.Empty, "set failed", TimeSpan.Zero)
                : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var installer = new SourceMirrorPostInstaller(runner, CreateSelector(mirrorHealthy: true, officialHealthy: true), scoopRoot: workspace.Root);
        var entries = new List<SourceMirrorPostInstallDefinition>
        {
            new() { Group = "g1", ConfigKey = "SCOOP_REPO" }
        };

        var outcomes = await installer.ApplyAsync(entries);

        var outcome = outcomes.Should().ContainSingle().Subject;
        outcome.Message.Should().Contain("退出码 4");
        outcome.Message.Should().Contain("保留现值");
        outcome.Commands.Should().BeEmpty();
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
        outcome.Status.Should().Be(MirrorSelectionStatus.OfficialFallback);
        outcome.FellBackToOfficial.Should().BeTrue();
        outcome.Message.Should().Contain("实测失败回退官方源");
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
    public async Task Apply_Pip_Config_Skips_When_Output_Is_Key_Quoted_Value()
    {
        using var workspace = new TestWorkspace();
        var python = workspace.CreateFile(Path.Combine("python", "python.exe"), "fake");
        var runner = new FakeProcessRunner(_ => new ProcessResult(
            0,
            $"global.index-url='{MirrorUrl}/'",
            string.Empty,
            TimeSpan.Zero));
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
    }

    [Fact]
    public async Task Apply_Pip_Config_Does_Not_Overwrite_When_Get_Fails_Unexpectedly()
    {
        using var workspace = new TestWorkspace();
        var python = workspace.CreateFile(Path.Combine("python", "python.exe"), "fake");
        var runner = new FakeProcessRunner(_ => new ProcessResult(2, string.Empty, "permission denied", TimeSpan.Zero));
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
        outcome.Message.Should().Contain("读取失败");
        outcome.Message.Should().Contain("保留现值");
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
        outcome.Status.Should().Be(MirrorSelectionStatus.OfficialFallback);
        outcome.FellBackToOfficial.Should().BeTrue();
        outcome.Message.Should().Contain("实测失败回退官方源");
        outcome.Commands.Should().Contain($"python -m pip config set global.index-url {OfficialUrl}");
        runner.Requests.Should().Contain(request => request.Arguments.SequenceEqual(new[] { "-m", "pip", "config", "set", "global.index-url", OfficialUrl }));
    }

    [Fact]
    public async Task Apply_Marks_Probeless_Degraded_Outcome_Distinct_From_Measured_Winner()
    {
        using var workspace = new TestWorkspace();
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var policy = new RoutePolicySection
        {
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
        var official = policy.SourceMirrorGroups[0].Candidates[0];
        var mirror = policy.SourceMirrorGroups[0].Candidates[1];
        var selector = new FakeMirrorSelector(MirrorGroupChoice.ProbelessDegraded(
            "g1",
            mirror,
            [mirror, official],
            "no probes（未执行实测探测，降级排序）"));
        var installer = new SourceMirrorPostInstaller(runner, selector, scoopRoot: workspace.Root);
        var entries = new List<SourceMirrorPostInstallDefinition> { new() { Group = "g1", ConfigKey = "SCOOP_REPO" } };

        var outcome = (await installer.ApplyAsync(entries)).Should().ContainSingle().Subject;

        outcome.Status.Should().Be(MirrorSelectionStatus.ProbelessDegraded);
        outcome.DegradedFallback.Should().BeTrue();
        outcome.FellBackToOfficial.Should().BeFalse();
        outcome.Message.Should().Contain("未实测降级排序").And.NotContain("实测胜出");
    }

    private sealed class FakeMirrorSelector(MirrorGroupChoice choice) : ISourceMirrorSelector
    {
        public Task<MirrorGroupChoice> SelectAsync(string groupId, CancellationToken cancellationToken = default)
            => Task.FromResult(choice);
    }

    private static void CreateBucketGitConfig(string scoopRoot, string remoteUrl)
    {
        var gitConfig = Path.Combine(scoopRoot, "buckets", "main", ".git", "config");
        Directory.CreateDirectory(Path.GetDirectoryName(gitConfig)!);
        File.WriteAllText(gitConfig, "[core]\n\trepositoryformatversion = 0\n[remote \"origin\"]\n\turl = " + remoteUrl + "\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n");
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
