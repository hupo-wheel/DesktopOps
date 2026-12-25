using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Tools;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Tools;

public sealed class BeautifyToolHandlersTests
{
    [Fact]
    public async Task LinkHandler_DryRun_Does_Not_Launch()
    {
        var launcher = new FakeLauncher();
        var handler = new LinkToolHandler(launcher, new FakeProbe());

        var result = await handler.ExecuteAsync(LinkTool("https://zhutix.com/"), new ToolExecutionRequest("theme-download"), null, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.DryRun.Should().BeTrue();
        result.Message.Should().Contain("未实际打开");
        launcher.Opened.Should().BeEmpty();
    }

    [Fact]
    public async Task LinkHandler_Actual_Opens_Https_Url()
    {
        var launcher = new FakeLauncher();
        var handler = new LinkToolHandler(launcher, new FakeProbe());

        var result = await handler.ExecuteAsync(
            LinkTool("https://zhutix.com/"),
            new ToolExecutionRequest("theme-download", DryRun: false, Confirmed: true),
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        launcher.Opened.Should().ContainSingle().Which.Should().Be(new Uri("https://zhutix.com/"));
    }

    [Fact]
    public async Task LinkHandler_Rejects_Non_Https_Url()
    {
        var launcher = new FakeLauncher();
        var handler = new LinkToolHandler(launcher, new FakeProbe());

        var result = await handler.ExecuteAsync(
            LinkTool("http://example.com"),
            new ToolExecutionRequest("x", DryRun: false, Confirmed: true),
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        launcher.Opened.Should().BeEmpty();
    }

    [Fact]
    public async Task LinkHandler_Status_Reflects_OldNewExplorer_Probe()
    {
        var probe = new FakeProbe();
        var handler = new LinkToolHandler(new FakeLauncher(), probe);
        var tool = LinkTool("https://tihiy.net/files/OldNewExplorer.rar") with { Detect = "oldnewexplorer" };

        (await handler.GetStatusAsync(tool, CancellationToken.None)).Kind.Should().Be(ToolStatusKind.NotInstalled);

        probe.OldNewExplorerInstalled = true;
        (await handler.GetStatusAsync(tool, CancellationToken.None)).Kind.Should().Be(ToolStatusKind.Installed);
    }

    [Fact]
    public async Task DownloadInstall_DryRun_Does_Not_Download_Or_Run()
    {
        var probe = new FakeProbe();
        var downloader = new FakeDownloader();
        var runner = new FakeRunner(probe);
        var handler = new DownloadInstallToolHandler(downloader, runner, probe);

        var result = await handler.ExecuteAsync(DownloadInstallTool(), new ToolExecutionRequest("mactype"), null, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.DryRun.Should().BeTrue();
        result.Message.Should().Contain("SHA256");
        downloader.Requests.Should().BeEmpty();
        runner.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task DownloadInstall_Already_Installed_ShortCircuits()
    {
        var probe = new FakeProbe { MacTypeInstalled = true };
        var downloader = new FakeDownloader();
        var runner = new FakeRunner(probe);
        var handler = new DownloadInstallToolHandler(downloader, runner, probe);

        var result = await handler.ExecuteAsync(
            DownloadInstallTool(),
            new ToolExecutionRequest("mactype", DryRun: false, Confirmed: true),
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Contain("无需重复安装");
        downloader.Requests.Should().BeEmpty();
        runner.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task DownloadInstall_Downloads_Verified_File_Runs_Installer_And_Detects()
    {
        var probe = new FakeProbe();
        var downloader = new FakeDownloader();
        var runner = new FakeRunner(probe) { OnRun = _ => probe.MacTypeInstalled = true };
        var handler = new DownloadInstallToolHandler(downloader, runner, probe);

        var result = await handler.ExecuteAsync(
            DownloadInstallTool(),
            new ToolExecutionRequest("mactype", DryRun: false, Confirmed: true),
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Contain("已安装");
        var request = downloader.Requests.Should().ContainSingle().Subject;
        request.Sha256.Should().Be(new string('a', 64));
        request.FileName.Should().Be("MacTypeInstaller_2025.6.9.exe");
        var process = runner.Requests.Should().ContainSingle().Subject;
        process.FileName.Should().Be(downloader.ResultPath);
        process.Arguments.Should().BeEmpty();
    }

    [Fact]
    public async Task DownloadInstall_Fails_When_Post_Install_Probe_Not_Detected()
    {
        var probe = new FakeProbe();
        var downloader = new FakeDownloader();
        var runner = new FakeRunner(probe);
        var handler = new DownloadInstallToolHandler(downloader, runner, probe);

        var result = await handler.ExecuteAsync(
            DownloadInstallTool(),
            new ToolExecutionRequest("mactype", DryRun: false, Confirmed: true),
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("未探测到");
    }

    [Fact]
    public async Task DownloadInstall_UxTheme_Reports_Patched_And_Instructions()
    {
        var probe = new FakeProbe();
        var downloader = new FakeDownloader();
        var runner = new FakeRunner(probe)
        {
            OnRun = _ => probe.UxTheme = new UxThemePatchState(true, "uxtheme.dll: patched")
        };
        var handler = new DownloadInstallToolHandler(downloader, runner, probe);
        var tool = DownloadInstallTool() with
        {
            Id = "theme-unlock",
            Detect = "uxtheme-patched",
            FileName = "UltraUXThemePatcher_4.6.1.exe"
        };

        var result = await handler.ExecuteAsync(
            tool,
            new ToolExecutionRequest("theme-unlock", DryRun: false, Confirmed: true),
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Contain("patched");
        result.Message.Should().Contain("重启");
    }

    [Fact]
    public async Task DownloadInstall_NonZero_ExitCode_Fails()
    {
        var probe = new FakeProbe();
        var downloader = new FakeDownloader();
        var runner = new FakeRunner(probe) { Result = new ProcessResult(5, string.Empty, "denied", TimeSpan.Zero, false) };
        var handler = new DownloadInstallToolHandler(downloader, runner, probe);

        var result = await handler.ExecuteAsync(
            DownloadInstallTool(),
            new ToolExecutionRequest("mactype", DryRun: false, Confirmed: true),
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("退出码 5");
    }

    [Fact]
    public async Task DownloadInstall_Status_Maps_UxTheme_Patched()
    {
        var probe = new FakeProbe { UxTheme = new UxThemePatchState(true, "uxtheme.dll: patched") };
        var handler = new DownloadInstallToolHandler(new FakeDownloader(), new FakeRunner(probe), probe);
        var tool = DownloadInstallTool() with { Detect = "uxtheme-patched" };

        var status = await handler.GetStatusAsync(tool, CancellationToken.None);

        status.Kind.Should().Be(ToolStatusKind.Installed);
        status.Message.Should().Contain("patched");
    }

    [Fact]
    public async Task ProfileRelocation_DryRun_Returns_Guide_Without_Opening()
    {
        var runner = new FakeRunner(new FakeProbe());
        var handler = new ProfileRelocationToolHandler(runner);

        var result = await handler.ExecuteAsync(
            new ToolDescriptor("profile-relocation", "家目录", "说明", "profile-relocation", ToolRiskLevel.Medium, false, true, "重装后", "恢复"),
            new ToolExecutionRequest("profile-relocation"),
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.DryRun.Should().BeTrue();
        result.Message.Should().Contain("完全交由你操作");
        result.Message.Should().Contain("ProfileImagePath");
        runner.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ProfileRelocation_Actual_Opens_Users_Directory_Only()
    {
        var runner = new FakeRunner(new FakeProbe());
        var handler = new ProfileRelocationToolHandler(runner);

        var result = await handler.ExecuteAsync(
            new ToolDescriptor("profile-relocation", "家目录", "说明", "profile-relocation", ToolRiskLevel.Medium, false, true, "重装后", "恢复"),
            new ToolExecutionRequest("profile-relocation", DryRun: false, Confirmed: true),
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Contain("已打开用户目录");
        var request = runner.Requests.Should().ContainSingle().Subject;
        request.FileName.Should().Be("explorer.exe");
        request.Arguments.Should().ContainSingle().Which.Should().EndWith("Users");
    }

    [Fact]
    public async Task ToolService_GetStatus_Dispatches_To_Status_Handler()
    {
        var handler = new StatusHandler();
        var yaml = """
            schemaVersion: 1
            kind: 'tool.catalog'
            metadata:
              id: 'status-tools'
              displayName: '状态测试'
              description: '测试'
            tools:
              - id: 'status-tool'
                name: '状态工具'
                description: '说明'
                kind: 'status-kind'
                riskLevel: 'low'
                recovery: '恢复'
            """;
        var service = new ToolService(() => [ToolCatalogLoader.Parse(yaml, "status.yaml")], [handler]);

        var status = await service.GetStatusAsync("status-tool");
        var unknown = await service.GetStatusAsync("missing");

        status.Should().Be(new ToolStatus(ToolStatusKind.Installed, "已安装"));
        unknown.Kind.Should().Be(ToolStatusKind.Unknown);
    }

    private static ToolDescriptor LinkTool(string url)
        => new("theme-download", "主题下载", "说明", "link", ToolRiskLevel.Low, false, true, "美化", "恢复")
        {
            Url = url,
            Detect = "oldnewexplorer"
        };

    private static ToolDescriptor DownloadInstallTool()
        => new("mactype", "MacType", "说明", "download-install", ToolRiskLevel.Medium, true, true, "美化", "恢复")
        {
            DownloadUrl = "https://github.com/snowie2000/mactype/releases/download/v1.2025.6.9/MacTypeInstaller_2025.6.9.exe",
            FileName = "MacTypeInstaller_2025.6.9.exe",
            Sha256 = new string('a', 64),
            Detect = "mactype",
            TimeoutMinutes = 30
        };

    private sealed class FakeLauncher : IUrlLauncher
    {
        public List<Uri> Opened { get; } = [];

        public Task<bool> OpenAsync(Uri uri, CancellationToken cancellationToken = default)
        {
            Opened.Add(uri);
            return Task.FromResult(true);
        }
    }

    private sealed class FakeProbe : IToolSystemProbe
    {
        public bool MacTypeInstalled { get; set; }

        public bool OldNewExplorerInstalled { get; set; }

        public UxThemePatchState UxTheme { get; set; } = new(false, "未破解");

        public bool IsMacTypeInstalled() => MacTypeInstalled;

        public bool IsOldNewExplorerInstalled() => OldNewExplorerInstalled;

        public UxThemePatchState GetUxThemePatchState() => UxTheme;
    }

    private sealed class FakeDownloader : IToolArtifactDownloader
    {
        public List<ToolDownloadRequest> Requests { get; } = [];

        public string ResultPath { get; set; } = @"C:\cache\tool\installer.exe";

        public Task<ToolDownloadOutcome> DownloadAsync(
            ToolDownloadRequest request,
            IProgress<double>? progress,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            progress?.Report(100);
            return Task.FromResult(new ToolDownloadOutcome(ResultPath, "official", "only", false));
        }
    }

    private sealed class FakeRunner : IProcessRunner
    {
        private readonly FakeProbe _probe;

        public FakeRunner(FakeProbe probe) => _probe = probe;

        public List<ProcessRequest> Requests { get; } = [];

        public Action<ProcessRequest>? OnRun { get; init; }

        public ProcessResult Result { get; init; } = new(0, string.Empty, string.Empty, TimeSpan.Zero, false);

        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            OnRun?.Invoke(request);
            return Task.FromResult(Result);
        }
    }

    private sealed class StatusHandler : IToolHandler, IToolStatusHandler
    {
        public string Kind => "status-kind";

        public Task<ToolStatus> GetStatusAsync(ToolDescriptor tool, CancellationToken cancellationToken)
            => Task.FromResult(new ToolStatus(ToolStatusKind.Installed, "已安装"));

        public Task<ToolExecutionResult> ExecuteAsync(
            ToolDescriptor tool,
            ToolExecutionRequest request,
            IProgress<double>? progress,
            CancellationToken cancellationToken)
            => Task.FromResult(new ToolExecutionResult(true, request.DryRun, "ok"));
    }
}
