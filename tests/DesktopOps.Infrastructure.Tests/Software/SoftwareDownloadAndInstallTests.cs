using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using DesktopOps.Core.Software;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Software;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Software;

public sealed class SoftwareDownloadAndInstallTests
{
    [Fact]
    public async Task RouteSelector_Prefers_Low_Latency_Weighted_Winner()
    {
        var candidates = new[]
        {
            new DownloadCandidate("a", new Uri("https://a.example/file.exe"), false),
            new DownloadCandidate("b", new Uri("https://b.example/file.exe"), false)
        };
        var probe = new FakeProbe(candidate => candidate.Id == "a"
            ? new DownloadRouteProbeResult("a", candidate.Uri, true, TimeSpan.FromMilliseconds(20), 10_000_000, null)
            : new DownloadRouteProbeResult("b", candidate.Uri, true, TimeSpan.FromMilliseconds(100), 100_000_000, null));
        var selector = new DownloadRouteSelector(probe);

        var choice = await selector.SelectAsync(
            candidates,
            new RoutePolicySection
            {
                LatencyWeight = 0.6,
                ThroughputWeight = 0.4,
                CacheMinutes = 30
            });

        choice.RankedCandidates[0].Id.Should().Be("a");
        choice.Reason.Should().Contain("a");
        probe.CallCount.Should().Be(2);

        await selector.SelectAsync(
            candidates,
            new RoutePolicySection { LatencyWeight = 0.6, ThroughputWeight = 0.4, CacheMinutes = 30 });
        probe.CallCount.Should().Be(2, "短期结果应命中缓存");
    }

    [Fact]
    public async Task RouteSelector_Falls_Back_To_Manifest_Order_When_All_Fail()
    {
        var candidates = new[]
        {
            new DownloadCandidate("first", new Uri("https://first.example/a.exe"), false),
            new DownloadCandidate("second", new Uri("https://second.example/a.exe"), true)
        };
        var probe = new FakeProbe(candidate => new DownloadRouteProbeResult(
            candidate.Id, candidate.Uri, false, TimeSpan.Zero, 0, "timeout"));
        var selector = new DownloadRouteSelector(probe);

        var choice = await selector.SelectAsync(candidates, new RoutePolicySection { CacheMinutes = 0 });

        choice.RankedCandidates.Select(candidate => candidate.Id).Should().Equal("first", "second");
        choice.Reason.Should().Contain("回退");
    }

    [Fact]
    public async Task Downloader_Downloads_And_Caches_Direct_File()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("installer-bytes");
        var handler = new StubHttpHandler(request =>
        {
            request.RequestUri!.AbsoluteUri.Should().Be("https://example.test/setup.exe");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        });
        using var client = new HttpClient(handler);
        var selector = new FixedSelector();
        var downloader = new SoftwarePackageDownloader(client, selector, workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "demo",
            Name = "Demo",
            Download = new DownloadDefinition
            {
                Type = "direct",
                Url = "https://example.test/setup.exe",
                FileName = "setup.exe"
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var first = await downloader.DownloadAsync(item, null, null);
        var second = await downloader.DownloadAsync(item, null, null);

        first.FromCache.Should().BeFalse();
        first.FilePath.Should().EndWith("setup.exe");
        File.ReadAllBytes(first.FilePath).Should().Equal(payload);
        second.FromCache.Should().BeTrue();
        selector.Candidates.Should().ContainSingle(candidate => candidate.Id == "official");
    }

    [Fact]
    public async Task Downloader_Resolves_GitHub_Release_And_Uses_Selected_Mirror()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("github-release-bytes");
        var releaseJson = """
            [
              {
                "tag_name": "v1.2.3",
                "draft": false,
                "prerelease": false,
                "assets": [
                  { "name": "App-1.2.3-win-x64.exe", "browser_download_url": "https://github.com/acme/app/releases/download/v1.2.3/App-1.2.3-win-x64.exe", "digest": null }
                ]
              }
            ]
            """;
        var seenHosts = new List<string>();
        var handler = new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!;
            seenHosts.Add(uri.Host);
            if (uri.Host == "api.github.com")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                };
            }

            uri.Host.Should().Be("mirror.example");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        });
        using var client = new HttpClient(handler);
        var selector = new FixedSelector(preferMirror: true);
        var downloader = new SoftwarePackageDownloader(client, selector, workspace.Root);
        var policy = new RoutePolicySection
        {
            GithubMirrors =
            [
                new GitHubMirrorDefinition { Id = "direct", Prefix = string.Empty },
                new GitHubMirrorDefinition { Id = "ghproxy", Prefix = "https://mirror.example/" }
            ]
        };
        var item = new SoftwareItemDefinition
        {
            Id = "app",
            Name = "App",
            Download = new DownloadDefinition
            {
                Type = "githubRelease",
                Repo = "acme/app",
                AssetRegex = "App-.*win.*\\.exe$"
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var outcome = await downloader.DownloadAsync(item, policy, null);

        File.ReadAllBytes(outcome.FilePath).Should().Equal(payload);
        outcome.FilePath.Should().EndWith("App-1.2.3-win-x64.exe");
        selector.Candidates.Select(candidate => candidate.Id).Should().Contain(["github-direct", "mirror-ghproxy"]);
        selector.Candidates.Single(candidate => candidate.Id == "mirror-ghproxy").Uri.AbsoluteUri
            .Should().Be("https://mirror.example/https://github.com/acme/app/releases/download/v1.2.3/App-1.2.3-win-x64.exe");
        seenHosts.Should().Contain("mirror.example");
    }

    [Fact]
    public async Task Downloader_Falls_Back_To_Html_When_GitHub_Api_Is_Rate_Limited()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("fallback-bytes");
        var handler = new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri.StartsWith("https://api.github.com/", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }

            if (uri.EndsWith("/releases/latest", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://github.com/acme/app/releases/tag/v1.2.3")
                };
            }

            if (uri.Contains("/releases/expanded_assets/", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "<a href=\"/acme/app/releases/download/v1.2.3/App-1.2.3-win-x64.exe\">App</a>")
                };
            }

            if (uri == "https://github.com/acme/app/releases/download/v1.2.3/App-1.2.3-win-x64.exe")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload)
                };
            }

            throw new InvalidOperationException("unexpected url " + uri);
        });
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "app",
            Name = "App",
            Download = new DownloadDefinition
            {
                Type = "githubRelease",
                Repo = "acme/app",
                AssetRegex = "App-.*win.*\\.exe$"
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var outcome = await downloader.DownloadAsync(item, null, null);

        File.ReadAllBytes(outcome.FilePath).Should().Equal(payload);
        outcome.FilePath.Should().EndWith("App-1.2.3-win-x64.exe");
    }

    [Fact]
    public async Task InstallService_DryRun_Never_Downloads_Or_Runs()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["vscode"], DryRun: true));

        result.Succeeded.Should().BeTrue();
        result.DryRun.Should().BeTrue();
        result.Steps.Should().ContainSingle();
        downloader.Requests.Should().BeEmpty();
        runner.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallService_Runs_Exe_After_Download()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, "ok", string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["vscode"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        downloader.Requests.Should().ContainSingle(request => request.Id == "vscode");
        var call = runner.Requests.Should().ContainSingle().Subject;
        call.FileName.Should().EndWith("vscode.exe");
        call.Arguments.Should().Contain(argument => argument.Contains("/VERYSILENT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InstallService_Uses_Winget_And_Reports_Reboot()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(3010, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["7zip"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        result.RebootRequired.Should().BeTrue();
        result.Message.Should().Contain("不会自动重启");
        downloader.Requests.Should().BeEmpty();
        var call = runner.Requests.Last();
        call.FileName.Should().Be("winget");
        call.Arguments.Should().ContainInOrder("install", "--id", "7zip.7zip", "-e");
    }

    [Fact]
    public async Task InstallService_Skips_Manual_Items_Without_Running_Process()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["vmware-workstation"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        result.Steps.Should().ContainSingle(step => step.Skipped);
        runner.Requests.Should().BeEmpty();
        downloader.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallService_Downloads_Package_Then_Installs_On_Separate_Call()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, "ok", string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var download = await service.DownloadPackageAsync("vscode");

        download.Succeeded.Should().BeTrue();
        download.FilePath.Should().NotBeNullOrWhiteSpace();
        downloader.Requests.Should().ContainSingle(request => request.Id == "vscode");
        runner.Requests.Should().BeEmpty("仅下载时不应执行安装器");

        var install = await service.InstallPackageAsync("vscode", download.FilePath);

        install.Succeeded.Should().BeTrue();
        runner.Requests.Should().ContainSingle(request => request.FileName.EndsWith("vscode.exe", StringComparison.Ordinal));
        downloader.Requests.Should().ContainSingle("安装已下载包时不应重复下载");
    }

    [Fact]
    public async Task InstallService_Winget_Item_Is_Ready_Without_PreDownload_And_Installs_By_Button()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var ready = await service.DownloadPackageAsync("7zip");

        ready.Succeeded.Should().BeTrue();
        ready.Skipped.Should().BeTrue();
        ready.FilePath.Should().BeNull();
        downloader.Requests.Should().BeEmpty();
        runner.Requests.Should().BeEmpty();

        var install = await service.InstallPackageAsync("7zip");

        install.Succeeded.Should().BeTrue();
        runner.Requests.Should().ContainSingle(request => request.FileName == "winget" && request.Arguments.Contains("install"));
    }

    [Fact]
    public async Task InstallService_Installs_Ww_CliManager_After_Development_Phase()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(request => request.FileName == "uv"
            ? new ProcessResult(0, "installed", string.Empty, TimeSpan.FromSeconds(1))
            : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["haiyu"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        var calls = runner.Requests;
        var haiyuIndex = calls.FindIndex(request => request.FileName.EndsWith("haiyu.exe", StringComparison.OrdinalIgnoreCase));
        var uvIndex = calls.FindIndex(request => request.FileName == "uv");
        haiyuIndex.Should().BeGreaterThanOrEqualTo(0);
        uvIndex.Should().BeGreaterThan(haiyuIndex);
        calls[uvIndex].Arguments.Should().ContainInOrder("tool", "install", "ww-manager");
        result.Steps.Single(step => step.PackageId == "ww-climanager").Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task InstallService_Uses_User_Provided_EspNet_Path()
    {
        using var workspace = new TestWorkspace();
        var inbox = workspace.CreateDirectory("inbox");
        var installerPath = workspace.CreateFile(Path.Combine("my-downloads", "user-chosen-ensp-setup.exe"), "user-file");
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            inboxDirectory: inbox);
        var request = new SoftwareSelectionRequest(["ensp"], DryRun: false)
        {
            UserProvidedFiles = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ensp"] = installerPath
            }
        };

        var result = await service.InstallSelectionAsync(request);

        result.Succeeded.Should().BeTrue();
        downloader.Requests.Should().NotContain(request => request.Id == "ensp");
        runner.Requests.Should().Contain(request => request.FileName == Path.GetFullPath(installerPath));
    }

    [Fact]
    public async Task InstallService_Runs_EspNet_From_Local_Inbox_Without_Downloading()
    {
        using var workspace = new TestWorkspace();
        var inbox = workspace.CreateDirectory("inbox");
        var installerPath = workspace.CreateFile(
            Path.Combine("inbox", "eNSP V100R003C00SPC100 Setup.exe"),
            "user-provided-official-installer");
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            inboxDirectory: inbox);

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["ensp"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        downloader.Requests.Should().NotContain(request => request.Id == "ensp");
        runner.Requests.Should().Contain(request => request.FileName == installerPath);
    }

    [Fact]
    public async Task InstallService_Fails_EspNet_When_Local_Inbox_Missing_Package()
    {
        using var workspace = new TestWorkspace();
        var inbox = workspace.CreateDirectory("inbox");
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            inboxDirectory: inbox);

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["ensp"], DryRun: false));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("本地收件箱");
        downloader.Requests.Should().NotContain(request => request.Id == "ensp");
    }

    [Fact]
    public async Task InstallService_Stops_On_Failure_ExitCode()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(1, string.Empty, "boom", TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["vscode"], DryRun: false));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("退出码 1");
    }

    [Fact]
    public void DesktopShortcutRenamer_Renames_Matching_Shortcuts_And_Keeps_Others()
    {
        using var workspace = new TestWorkspace();
        var desktop = workspace.CreateDirectory("desktop");
        var simplified = workspace.CreateFile(Path.Combine("desktop", "异环.lnk"), "shortcut-1");
        var prefixed = workspace.CreateFile(Path.Combine("desktop", "异环官方启动器.lnk"), "shortcut-2");
        var other = workspace.CreateFile(Path.Combine("desktop", "其他软件.lnk"), "shortcut-3");

        var outcomes = DesktopShortcutRenamer.Apply(
            [new DesktopShortcutRenameDefinition { From = "异环", To = "異環" }],
            [desktop]);

        outcomes.Should().HaveCount(2).And.OnlyContain(outcome => outcome.Renamed);
        File.Exists(simplified).Should().BeFalse();
        File.Exists(prefixed).Should().BeFalse();
        File.ReadAllText(Path.Combine(desktop, "異環.lnk")).Should().Be("shortcut-1");
        File.ReadAllText(Path.Combine(desktop, "異環官方启动器.lnk")).Should().Be("shortcut-2");
        File.ReadAllText(other).Should().Be("shortcut-3");
    }

    [Fact]
    public async Task InstallService_Renames_Nte_Desktop_Shortcut_After_Install()
    {
        using var workspace = new TestWorkspace();
        var desktop = workspace.CreateDirectory("desktop");
        var simplified = workspace.CreateFile(Path.Combine("desktop", "异环.lnk"), "shortcut");
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, "ok", string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            desktopDirectories: [desktop]);

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["nte-official"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        File.Exists(simplified).Should().BeFalse();
        File.Exists(Path.Combine(desktop, "異環.lnk")).Should().BeTrue();
        result.Steps.Should().ContainSingle().Which.Message.Should().Contain("異環.lnk");
    }

    [Fact]
    public async Task InstallService_Uses_Winget_Metadata_And_Routed_Download_For_Winget_Item()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(request => request.FileName == "winget"
            ? new ProcessResult(0, """
                Found 7-Zip [7zip.7zip]
                Installer Url: https://example.test/7zip-setup.exe
                Installer Type: nullsoft
                Installer SHA256: abc
                """, string.Empty, TimeSpan.FromSeconds(1))
            : new ProcessResult(0, "ok", string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["7zip"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        result.Steps.Should().ContainSingle().Which.Message.Should().Contain("BGP 选路下载");
        downloader.Requests.Should().ContainSingle(request => request.Id == "7zip"
            && request.Download!.Url == "https://example.test/7zip-setup.exe");
        var installerCall = runner.Requests.Last();
        installerCall.FileName.Should().EndWith("7zip.exe");
        installerCall.Arguments.Should().Contain("/S");
    }

    [Fact]
    public async Task InstallService_ManualDownload_Downloads_And_Launches_Installer()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["huorong"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        downloader.Requests.Should().ContainSingle(request => request.Id == "huorong");
        result.Steps.Should().ContainSingle().Which.Message.Should().Contain("等待手动完成安装");
        runner.Requests.Should().ContainSingle(request => request.FileName.EndsWith("huorong.exe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task InstallService_Msix_Installs_With_AddAppxPackage_Without_Launching()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["powershell-7"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        downloader.Requests.Should().ContainSingle(request => request.Id == "powershell-7");
        var call = runner.Requests.Should().ContainSingle().Subject;
        call.FileName.Should().Be("powershell.exe");
        call.Arguments.Should().Contain("-NoProfile");
        call.Arguments.Should().Contain("-NonInteractive");
        call.Arguments.Should().Contain(argument => argument.Contains("Add-AppxPackage", StringComparison.Ordinal)
            && argument.Contains("powershell-7.msixbundle", StringComparison.OrdinalIgnoreCase)
            && argument.Contains("-ForceApplicationShutdown", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InstallService_PowerShellBundle_Runs_Scripts_In_Order()
    {
        using var workspace = new TestWorkspace();
        var desktop = workspace.CreateDirectory("desktop");
        var inbox = workspace.CreateDirectory("inbox");
        var enspInstaller = workspace.CreateFile(Path.Combine("inbox", "eNSP Setup.exe"), "installer");
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            inboxDirectory: inbox,
            desktopDirectories: [desktop]);
        var request = new SoftwareSelectionRequest(["ensp"], DryRun: false)
        {
            UserProvidedFiles = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ensp"] = enspInstaller
            }
        };

        var result = await service.InstallSelectionAsync(request);

        result.Succeeded.Should().BeTrue();
        var scriptCalls = runner.Requests
            .Where(call => call.FileName == "powershell.exe" && call.Arguments.Contains("-File"))
            .Select(call => call.Arguments.ToList()[call.Arguments.ToList().IndexOf("-File") + 1])
            .ToList();
        scriptCalls.Should().HaveCount(3);
        scriptCalls[0].EndsWith("install.ps1", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
        scriptCalls[1].EndsWith("register_vms.ps1", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
        scriptCalls[2].EndsWith("diag.ps1", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
        var diagCall = runner.Requests.Last(call => call.FileName == "powershell.exe" && call.Arguments.Any(arg => arg.EndsWith("diag.ps1", StringComparison.OrdinalIgnoreCase)));
        diagCall.Arguments.Should().ContainInOrder("-Fix", "all", "-Yes");
    }

    private sealed class FakeProbe : IDownloadRouteProbe
    {
        private readonly Func<DownloadCandidate, DownloadRouteProbeResult> _func;

        public FakeProbe(Func<DownloadCandidate, DownloadRouteProbeResult> func) => _func = func;

        public int CallCount { get; private set; }

        public Task<DownloadRouteProbeResult> ProbeAsync(
            DownloadCandidate candidate,
            RoutePolicySection policy,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(_func(candidate));
        }
    }

    private sealed class FixedSelector : IDownloadRouteSelector
    {
        private readonly bool _preferMirror;

        public FixedSelector(bool preferMirror = false) => _preferMirror = preferMirror;

        public List<DownloadCandidate> Candidates { get; } = [];

        public Task<DownloadRouteChoice> SelectAsync(
            IReadOnlyList<DownloadCandidate> candidates,
            RoutePolicySection? policy,
            CancellationToken cancellationToken = default)
        {
            Candidates.Clear();
            Candidates.AddRange(candidates);
            var ranked = candidates.ToList();
            if (_preferMirror)
            {
                ranked = ranked.OrderByDescending(candidate => candidate.IsMirror).ToList();
            }

            return Task.FromResult(new DownloadRouteChoice(ranked, [], "test"));
        }
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _func;

        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> func) => _func = func;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
            => Task.FromResult(_func(request));
    }

    private sealed class FakeDownloader : ISoftwarePackageDownloader
    {
        private readonly string _root;

        public FakeDownloader(string root) => _root = root;

        public List<SoftwareItemDefinition> Requests { get; } = [];

        public Task<SoftwareDownloadOutcome> DownloadAsync(
            SoftwareItemDefinition item,
            RoutePolicySection? policy,
            IProgress<SoftwareInstallProgress>? progress,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(item);
            var directory = Path.Combine(_root, "downloads");
            Directory.CreateDirectory(directory);
            if (string.Equals(item.Install?.Kind, "powershellBundle", StringComparison.OrdinalIgnoreCase))
            {
                var zipPath = Path.Combine(directory, item.Id + ".zip");
                using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    foreach (var name in new[] { "install.ps1", "register_vms.ps1", "diag.ps1" })
                    {
                        var entry = archive.CreateEntry(name);
                        using var writer = new StreamWriter(entry.Open());
                        writer.Write("Write-Output 'ok'");
                    }
                }

                return Task.FromResult(new SoftwareDownloadOutcome(item.Id!, zipPath, "fake", "test", false));
            }

            var extension = string.Equals(item.Install?.Kind, "msix", StringComparison.OrdinalIgnoreCase)
                ? ".msixbundle"
                : ".exe";
            var path = Path.Combine(directory, item.Id + extension);
            File.WriteAllText(path, "fake");
            return Task.FromResult(new SoftwareDownloadOutcome(item.Id!, path, "fake", "test", false));
        }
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
