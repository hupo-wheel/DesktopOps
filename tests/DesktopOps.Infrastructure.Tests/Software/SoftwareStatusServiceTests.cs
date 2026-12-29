using DesktopOps.Core.Software;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Software;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Software;

public sealed class SoftwareStatusServiceTests
{
    [Fact]
    public async Task InspectAsync_Detects_Installed_Versions_And_Available_Updates()
    {
        var source = new FakeInstalledSource(
        [
            new InstalledSoftwareEntry("7-Zip 24.08 (x64)", "24.08", "Igor Pavlov", "\"C:\\Program Files\\7-Zip\\Uninstall.exe\"", null, "registry"),
            new InstalledSoftwareEntry("Microsoft.PowerShell", "7.7.0", null, null, "Microsoft.PowerShell_7.7.0.0_x64__8wekyb3d8bbwe", "appx"),
            new InstalledSoftwareEntry("微信", "3.9.12", "Tencent", "C:\\Tencent\\WeChat\\Uninstall.exe", null, "registry")
        ]);
        var latest = new FakeLatestResolver(id => id switch
        {
            "7zip" => "24.09",
            "powershell-7" => "7.7.1",
            "wechat-pc" => "3.9.12",
            _ => null
        });
        var service = new SoftwareStatusService(
            SoftwareCatalogTests.FindCatalogPath(),
            source,
            latest,
            new FakeProcessRunner());

        var result = await service.InspectAsync();

        result.Succeeded.Should().BeTrue();
        var sevenZip = result.Packages.Single(package => package.PackageId == "7zip");
        sevenZip.IsInstalled.Should().BeTrue();
        sevenZip.InstalledVersion.Should().Be("24.08");
        sevenZip.LatestVersion.Should().Be("24.09");
        sevenZip.InstalledDisplayName.Should().Be("7-Zip 24.08 (x64)");

        var powershell = result.Packages.Single(package => package.PackageId == "powershell-7");
        powershell.IsInstalled.Should().BeTrue();
        powershell.InstalledVersion.Should().Be("7.7.0");
        powershell.LatestVersion.Should().Be("7.7.1");

        var wechat = result.Packages.Single(package => package.PackageId == "wechat-pc");
        wechat.IsInstalled.Should().BeTrue();
        SoftwareVersionComparer.IsUpgradeAvailable(wechat.InstalledVersion, wechat.LatestVersion).Should().BeFalse();

        result.Packages.Single(package => package.PackageId == "obs-studio").IsInstalled.Should().BeFalse();
    }

    [Fact]
    public async Task InspectAsync_Detects_Runtimes_Installed_Outside_Winget()
    {
        var source = new FakeInstalledSource(
        [
            new InstalledSoftwareEntry("Microsoft Visual C++ 2005 Redistributable", "8.0.61001", "Microsoft Corporation", "MsiExec.exe /X{1}", null, "registry"),
            new InstalledSoftwareEntry("Microsoft Visual C++ 2005 Redistributable (x64)", "8.0.61000", "Microsoft Corporation", "MsiExec.exe /X{2}", null, "registry"),
            new InstalledSoftwareEntry("Microsoft Visual C++ 2010  x86 Redistributable - 10.0.40219", "10.0.40219", "Microsoft Corporation", "MsiExec.exe /X{3}", null, "registry"),
            new InstalledSoftwareEntry("Microsoft Visual C++ v14 Redistributable (x64) - 14.52.37029", "14.52.37029.0", "Microsoft Corporation", "MsiExec.exe /X{4}", null, "registry"),
            new InstalledSoftwareEntry("Microsoft Windows Desktop Runtime - 10.0.16 (x64)", "80.64.63230", "Microsoft Corporation", null, null, "registry", IsSystemComponent: true),
            new InstalledSoftwareEntry("Microsoft Windows Desktop Runtime 10.0.16 (x64)", "10.0.16.50000", "Microsoft Corporation", "MsiExec.exe /X{5}", null, "registry"),
            new InstalledSoftwareEntry("Microsoft.WindowsAppRuntime.1.8", "8000.994.2142.0", null, null, "Microsoft.WindowsAppRuntime.1.8_8000.994.2142.0_x64__8wekyb3d8bbwe", "appx"),
            new InstalledSoftwareEntry("Microsoft XNA Framework Redistributable 4.0 Refresh", "4.0.30901.0", "Microsoft Corporation", "MsiExec.exe /X{6}", null, "registry"),
            new InstalledSoftwareEntry("OpenAL", null, "Creative Technology", null, null, "registry"),
            new InstalledSoftwareEntry("NVIDIA PhysX 系统软件 9.23.1019", "9.23.1019", "NVIDIA Corporation", null, null, "registry", IsSystemComponent: false),
            new InstalledSoftwareEntry("Microsoft DirectX 2010 Redistributable", "9.29.1974", "Microsoft Corporation", null, null, "registry")
        ]);
        var service = new SoftwareStatusService(
            SoftwareCatalogTests.FindCatalogPath(),
            source,
            new FakeLatestResolver(_ => null),
            new FakeProcessRunner());

        var result = await service.InspectAsync();

        result.Succeeded.Should().BeTrue();
        foreach (var id in new[]
        {
            "vcredist-2005-x86",
            "vcredist-2005-x64",
            "vcredist-2010-x86",
            "vcredist-2015-x64",
            "dotnet-desktop-runtime-10",
            "windows-app-runtime",
            "xna-framework",
            "openal-runtime",
            "physx-runtime",
            "directx-runtime"
        })
        {
            result.Packages.Single(package => package.PackageId == id).IsInstalled
                .Should().BeTrue($"{id} 应被识别为已安装");
        }

        var dotnet = result.Packages.Single(package => package.PackageId == "dotnet-desktop-runtime-10");
        dotnet.InstalledVersion.Should().Be("10.0.16.50000");
        var openal = result.Packages.Single(package => package.PackageId == "openal-runtime");
        openal.InstalledVersion.Should().BeNull();
    }

    [Fact]
    public async Task InspectAsync_Ignores_SystemComponent_Runtime_Fragments_Without_Explicit_Pattern()
    {
        var source = new FakeInstalledSource(
        [
            new InstalledSoftwareEntry("Microsoft Visual C++ 2022 X64 Additional Runtime - 14.52.37029", "14.52.37029", "Microsoft Corporation", null, null, "registry", IsSystemComponent: true)
        ]);
        var service = new SoftwareStatusService(
            SoftwareCatalogTests.FindCatalogPath(),
            source,
            new FakeLatestResolver(_ => null),
            new FakeProcessRunner());

        var result = await service.InspectAsync();

        result.Succeeded.Should().BeTrue();
        result.Packages.Single(package => package.PackageId == "vcredist-2015-x64").IsInstalled.Should().BeFalse();
    }

    [Fact]
    public void Matcher_Handles_Explicit_Appx_And_Registry_Detection()
    {
        var item = new SoftwareCatalogItem(
            "powershell-7",
            "PowerShell 7",
            "Microsoft",
            "latest",
            "开发",
            "",
            "")
        {
            DownloadKind = "githubRelease",
            InstallKind = "msix",
            DetectionAppxName = "Microsoft.PowerShell",
            DetectionDisplayNamePatterns = ["PowerShell 7"]
        };

        SoftwareInstallationMatcher.IsMatch(
            item,
            new InstalledSoftwareEntry("Microsoft.PowerShell", "7.7.1", null, null, "pkg", "appx"))
            .Should().BeTrue();
        SoftwareInstallationMatcher.IsMatch(
            item,
            new InstalledSoftwareEntry("PowerShell 7-x64", "7.6.11", "Microsoft Corporation", "msiexec /x {x}", null, "registry"))
            .Should().BeTrue();
        SoftwareInstallationMatcher.IsMatch(
            item,
            new InstalledSoftwareEntry("Not PowerShell", "1.0", "Other", null, null, "registry"))
            .Should().BeFalse();
    }

    [Fact]
    public void Matcher_Default_Heuristics_Ignore_Version_Suffixes_And_Parentheses()
    {
        var item = new SoftwareCatalogItem(
            "virtualbox",
            "VirtualBox 7.2.x",
            "Oracle",
            "7.2.x",
            "eNSP 前置依赖",
            "",
            "")
        {
            DownloadKind = "winget",
            InstallKind = "winget"
        };

        SoftwareInstallationMatcher.IsMatch(
            item,
            new InstalledSoftwareEntry("Oracle VM VirtualBox 7.2.4", "7.2.4", "Oracle Corporation", null, null, "registry"))
            .Should().BeTrue();
    }

    [Theory]
    [InlineData("https://download.z.weixin.qq.com/app/win/WeTypeSetup_3.0.4.27_26.exe", "3.0.4.27")]
    [InlineData("https://www.python.org/ftp/python/3.15.3/python-3.15.3-amd64.exe", "3.15.3")]
    [InlineData("https://nodejs.org/dist/v26.15.1/node-v26.15.1-x64.msi", "26.15.1")]
    [InlineData("https://update.leigod.com/soft/channel/LeiGodSetup_guanwang_hd2.exe", null)]
    public void TryExtractVersionFromUrl_Parses_Expected_Version(string url, string? expected)
    {
        SoftwareLatestVersionResolver.TryExtractVersionFromUrl(url).Should().Be(expected);
    }

    [Fact]
    public void ParseGitHubReleaseVersion_Skips_Prerelease_And_Requires_Matching_Asset()
    {
        const string json = """
        [
          { "tag_name": "v7.7.2-preview.1", "prerelease": true, "assets": [ { "name": "PowerShell-7.7.2.msixbundle" } ] },
          { "tag_name": "v7.7.1", "prerelease": false, "assets": [ { "name": "PowerShell-7.7.1-win-x64.zip" } ] },
          { "tag_name": "v7.6.11", "prerelease": false, "assets": [ { "name": "PowerShell-7.6.11.msixbundle" } ] }
        ]
        """;

        SoftwareLatestVersionResolver.ParseGitHubReleaseVersion(json, @"PowerShell-.*\.msixbundle$")
            .Should().Be("7.6.11");
    }

    [Fact]
    public async Task Resolver_Parses_Winget_Show_Output()
    {
        var runner = new FakeProcessRunner(_ => new ProcessResult(
            0,
            "Found 7-Zip [7zip.7zip]\nVersion: 24.09\nInstaller Url: https://example.test/7zip.exe",
            string.Empty,
            TimeSpan.FromSeconds(1)));
        var resolver = new SoftwareLatestVersionResolver(new HttpClient(), runner);
        var item = new SoftwareCatalogItem("7zip", "7-Zip", "Igor Pavlov", "latest", "开源", "", "")
        {
            DownloadKind = "winget",
            InstallKind = "winget",
            WingetPackageId = "7zip.7zip"
        };

        var version = await resolver.ResolveAsync(item, []);

        version.Should().Be("24.09");
    }

    [Fact]
    public async Task Uninstall_Uses_Registered_UninstallString_Via_ProcessRunner()
    {
        var source = new FakeInstalledSource(
        [
            new InstalledSoftwareEntry("7-Zip 24.08 (x64)", "24.08", "Igor Pavlov", "\"C:\\Program Files\\7-Zip\\Uninstall.exe\" /S", null, "registry")
        ]);
        var runner = new FakeProcessRunner();
        runner.OnRun = request =>
        {
            if (request.FileName.EndsWith("Uninstall.exe", StringComparison.OrdinalIgnoreCase))
            {
                source.Entries.Clear();
                return new ProcessResult(0, "uninstalled", string.Empty, TimeSpan.FromSeconds(1));
            }

            return new ProcessResult(1, string.Empty, "unexpected", TimeSpan.Zero);
        };
        var service = new SoftwareStatusService(
            SoftwareCatalogTests.FindCatalogPath(),
            source,
            new FakeLatestResolver(_ => null),
            runner);

        var result = await service.UninstallAsync("7zip");

        result.Succeeded.Should().BeTrue();
        result.Uninstalled.Should().BeTrue();
        result.Message.Should().Contain("程序和功能");
        runner.Requests.Should().ContainSingle();
        runner.Requests[0].FileName.Should().Be(@"C:\Program Files\7-Zip\Uninstall.exe");
        runner.Requests[0].Arguments.Should().Equal("/S");
    }

    [Fact]
    public async Task Uninstall_Appx_Uses_RemoveAppxPackage()
    {
        var source = new FakeInstalledSource(
        [
            new InstalledSoftwareEntry("Microsoft.PowerShell", "7.7.1", null, null, "Microsoft.PowerShell_7.7.1.0_x64__8wekyb3d8bbwe", "appx")
        ]);
        var runner = new FakeProcessRunner();
        runner.OnRun = request =>
        {
            if (request.FileName.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase))
            {
                source.Entries.Clear();
                return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
            }

            return new ProcessResult(1, string.Empty, "unexpected", TimeSpan.Zero);
        };
        var service = new SoftwareStatusService(
            SoftwareCatalogTests.FindCatalogPath(),
            source,
            new FakeLatestResolver(_ => null),
            runner);

        var result = await service.UninstallAsync("powershell-7");

        result.Succeeded.Should().BeTrue();
        result.Uninstalled.Should().BeTrue();
        runner.Requests.Should().ContainSingle();
        runner.Requests[0].Arguments.Should().Contain(argument => argument.Contains("Remove-AppxPackage", StringComparison.Ordinal)
            && argument.Contains("Microsoft.PowerShell_7.7.1.0_x64__8wekyb3d8bbwe", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Uninstall_Without_UninstallString_Opens_Programs_And_Features()
    {
        var source = new FakeInstalledSource(
        [
            new InstalledSoftwareEntry("微信", "3.9.12", "Tencent", null, null, "registry")
        ]);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareStatusService(
            SoftwareCatalogTests.FindCatalogPath(),
            source,
            new FakeLatestResolver(_ => null),
            runner);

        var result = await service.UninstallAsync("wechat-pc");

        result.Succeeded.Should().BeTrue();
        result.Uninstalled.Should().BeFalse();
        runner.Requests.Should().ContainSingle();
        runner.Requests[0].FileName.Should().Be("control.exe");
        runner.Requests[0].Arguments.Should().Equal("appwiz.cpl");
        result.Message.Should().Contain("程序和功能");
    }

    [Fact]
    public async Task Uninstall_Pip_Rule_Executes_Pip_Uninstall_And_Verifies_With_Pip_Show()
    {
        var filePresent = true;
        var runner = new FakeProcessRunner();
        runner.OnRun = request =>
        {
            var isVerify = request.Arguments.Contains("show");
            if (!isVerify)
            {
                filePresent = false;
            }

            return isVerify
                ? new ProcessResult(1, string.Empty, "WARNING: Package(s) not found: uv", TimeSpan.FromSeconds(1))
                : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
        };
        var service = new SoftwareStatusService(
            SoftwareCatalogTests.FindCatalogPath(),
            new FakeInstalledSource([]),
            new FakeLatestResolver(_ => null),
            runner,
            pythonExecutable: "python-test.exe",
            filePathMatcher: _ => filePresent);

        var result = await service.UninstallAsync("uv");

        result.Succeeded.Should().BeTrue();
        result.Uninstalled.Should().BeTrue();
        runner.Requests.Should().HaveCount(2);
        runner.Requests[0].FileName.Should().Be("python-test.exe");
        runner.Requests[0].Arguments.Should().Equal("-m", "pip", "uninstall", "-y", "uv");
        runner.Requests[1].Arguments.Should().Equal("-m", "pip", "show", "uv");
    }

    [Fact]
    public async Task Uninstall_UvTool_Rule_Uses_Tool_Package_Name_Not_Shim_Name()
    {
        var filePresent = true;
        var runner = new FakeProcessRunner();
        runner.OnRun = request =>
        {
            var isVerify = request.Arguments.Count >= 2 && request.Arguments[0] == "tool" && request.Arguments[1] == "list";
            if (!isVerify)
            {
                filePresent = false;
            }

            var output = isVerify ? "ww-manager-extra v1.0.0\n" : string.Empty;
            return new ProcessResult(0, output, string.Empty, TimeSpan.FromSeconds(1));
        };
        var service = new SoftwareStatusService(
            SoftwareCatalogTests.FindCatalogPath(),
            new FakeInstalledSource([]),
            new FakeLatestResolver(_ => null),
            runner,
            uvExecutable: "uv-test.exe",
            filePathMatcher: _ => filePresent);

        var result = await service.UninstallAsync("ww-climanager");

        result.Succeeded.Should().BeTrue();
        result.Uninstalled.Should().BeTrue("ww-manager-extra 不能被误判为仍在安装的 ww-manager");
        runner.Requests.Should().HaveCount(2);
        runner.Requests[0].FileName.Should().Be("uv-test.exe");
        runner.Requests[0].Arguments.Should().Equal("tool", "uninstall", "ww-manager");
        runner.Requests[1].Arguments.Should().Equal("tool", "list");
    }

    [Fact]
    public async Task Uninstall_Pip_Rule_Does_Not_Report_Completed_When_Verify_Still_Finds_Package()
    {
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, "Name: uv", string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareStatusService(
            SoftwareCatalogTests.FindCatalogPath(),
            new FakeInstalledSource([]),
            new FakeLatestResolver(_ => null),
            runner,
            pythonExecutable: "python-test.exe",
            filePathMatcher: _ => false);

        var result = await service.UninstallAsync("uv");

        result.Succeeded.Should().BeTrue();
        result.Uninstalled.Should().BeFalse();
        result.Message.Should().Contain("刷新状态");
    }

    [Fact]
    public async Task Uninstall_Pip_Rule_Does_Not_Claim_WinGet_File_Is_Gone_When_Pip_Show_Fails()
    {
        var runner = new FakeProcessRunner();
        runner.OnRun = request => request.Arguments.Contains("uninstall")
            ? new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1))
            : new ProcessResult(1, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
        var service = new SoftwareStatusService(
            SoftwareCatalogTests.FindCatalogPath(),
            new FakeInstalledSource([]),
            new FakeLatestResolver(_ => null),
            runner,
            pythonExecutable: "python-test.exe",
            filePathMatcher: _ => true);

        var result = await service.UninstallAsync("uv");

        result.Uninstalled.Should().BeFalse();
        result.Message.Should().Contain("其它渠道");
    }

    [Fact]
    public async Task Uninstall_Pip_Rule_Does_Not_Report_Completed_When_Verify_Command_Fails()
    {
        var runner = new FakeProcessRunner();
        runner.OnRun = request => request.Arguments.Contains("uninstall")
            ? new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1))
            : new ProcessResult(1, string.Empty, "python: No module named pip", TimeSpan.FromSeconds(1));
        var service = new SoftwareStatusService(
            SoftwareCatalogTests.FindCatalogPath(),
            new FakeInstalledSource([]),
            new FakeLatestResolver(_ => null),
            runner,
            pythonExecutable: "python-test.exe",
            filePathMatcher: _ => false);

        var result = await service.UninstallAsync("uv");

        result.Succeeded.Should().BeTrue();
        result.Uninstalled.Should().BeFalse("pip show 执行失败不等于包已移除");
        result.Message.Should().Contain("复核命令执行失败");
    }

    [Fact]
    public async Task Uninstall_UvTool_Rule_Does_Not_Report_Completed_When_Verify_Command_Fails()
    {
        var runner = new FakeProcessRunner();
        runner.OnRun = request => request.Arguments.Contains("uninstall")
            ? new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1))
            : new ProcessResult(1, string.Empty, "uv: failed to read tool directory", TimeSpan.FromSeconds(1));
        var service = new SoftwareStatusService(
            SoftwareCatalogTests.FindCatalogPath(),
            new FakeInstalledSource([]),
            new FakeLatestResolver(_ => null),
            runner,
            uvExecutable: "uv-test.exe",
            filePathMatcher: _ => false);

        var result = await service.UninstallAsync("ww-climanager");

        result.Succeeded.Should().BeTrue();
        result.Uninstalled.Should().BeFalse("uv tool list 执行失败不等于工具已移除");
        result.Message.Should().Contain("刷新状态");
    }

    [Fact]
    public async Task Uninstall_Scoop_Bootstrap_Is_Not_Automatically_Removed()
    {
        var runner = new FakeProcessRunner();
        var service = new SoftwareStatusService(
            SoftwareCatalogTests.FindCatalogPath(),
            new FakeInstalledSource([]),
            new FakeLatestResolver(_ => null),
            runner,
            filePathMatcher: _ => true);

        var result = await service.UninstallAsync("scoop");

        result.Succeeded.Should().BeFalse();
        result.Uninstalled.Should().BeFalse();
        result.Message.Should().Contain("手动卸载").And.Contain("卡片");
        runner.Requests.Should().BeEmpty("Scoop 本体自动卸载会连带删除全部 Scoop 应用，不能由卡片触发");
    }

    [Fact]
    public async Task Uninstall_FilePaths_Only_Entry_Reports_Not_Detected_When_Files_Are_Absent()
    {
        var runner = new FakeProcessRunner();
        var service = new SoftwareStatusService(
            SoftwareCatalogTests.FindCatalogPath(),
            new FakeInstalledSource([]),
            new FakeLatestResolver(_ => null),
            runner,
            filePathMatcher: _ => false);

        var result = await service.UninstallAsync("scoop");

        result.Succeeded.Should().BeFalse();
        result.Uninstalled.Should().BeFalse();
        result.Message.Should().Be("未在本机检测到该软件。");
        runner.Requests.Should().BeEmpty();
    }

    [Fact]
    public void Card_Uninstall_Support_Follows_Package_Rule_Or_FilePaths()
    {
        var scoopLike = new SoftwareCatalogItem("s", "Scoop", "p", "latest", "工具", "", "")
        {
            DetectionFilePaths = ["%USERPROFILE%\\scoop\\shims\\scoop.cmd"]
        };
        var uvLike = new SoftwareCatalogItem("uv", "uv", "p", "latest", "工具", "", "")
        {
            DetectionFilePaths = ["%USERPROFILE%\\uv.exe"],
            UninstallKind = "pip",
            UninstallPackageName = "uv"
        };
        var registryLike = new SoftwareCatalogItem("7z", "7-Zip", "p", "latest", "工具", "", "");

        scoopLike.SupportsCardUninstall.Should().BeFalse();
        uvLike.SupportsCardUninstall.Should().BeTrue();
        uvLike.UninstallCommandText.Should().Be("python -m pip uninstall -y uv");
        registryLike.SupportsCardUninstall.Should().BeTrue();
    }

    [Theory]
    [InlineData("7.2.4", "7.2.x", false)]
    [InlineData("7.1.9", "7.2.x", true)]
    [InlineData("7.7.1.0", "7.7.1", false)]
    [InlineData("7.6.11", "7.7.1", true)]
    [InlineData("7.7.1", "7.7.1", false)]
    [InlineData(null, "7.7.1", false)]
    [InlineData("7.7.1", null, false)]
    public void VersionComparer_Compares_Numeric_And_Wildcard_Versions(string? installed, string? latest, bool expected)
    {
        SoftwareVersionComparer.IsUpgradeAvailable(installed, latest).Should().Be(expected);
    }

    private sealed class FakeInstalledSource : IInstalledSoftwareSource
    {
        public FakeInstalledSource(IEnumerable<InstalledSoftwareEntry> entries)
        {
            Entries = entries.ToList();
        }

        public List<InstalledSoftwareEntry> Entries { get; }

        public Task<IReadOnlyList<InstalledSoftwareEntry>> ReadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<InstalledSoftwareEntry>>(Entries);
    }

    private sealed class FakeLatestResolver : ISoftwareLatestVersionResolver
    {
        private readonly Func<string, string?> _resolve;

        public FakeLatestResolver(Func<string, string?> resolve) => _resolve = resolve;

        public Task<string?> ResolveAsync(
            SoftwareCatalogItem item,
            IReadOnlyList<string> githubMirrorPrefixes,
            CancellationToken cancellationToken = default)
            => Task.FromResult(_resolve(item.Id));
    }

    private sealed class FakeProcessRunner : IProcessRunner
    {
        private readonly Func<ProcessRequest, ProcessResult>? _func;

        public FakeProcessRunner(Func<ProcessRequest, ProcessResult>? func = null) => _func = func;

        public Func<ProcessRequest, ProcessResult>? OnRun { get; set; }

        public List<ProcessRequest> Requests { get; } = [];

        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var result = (OnRun ?? _func)?.Invoke(request)
                ?? new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
            return Task.FromResult(result);
        }
    }
}
