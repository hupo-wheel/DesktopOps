using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DesktopOps.Core.Drivers;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Drivers;
using DesktopOps.Infrastructure.Optimization;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Drivers;

public sealed class DriverFeedAndBackupAtomicTests
{
    private const string AllowHost = "catalog.example.test";
    private static readonly string PayloadHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("CAB-PAYLOAD")));

    [Fact]
    public void Catalog_Html_Parsers_Extract_Verified_Row_And_Cab_Url()
    {
        const string guid = "b89cf1c0-7805-4493-8acb-d3781edeacac";
        var html = "<table id=\"ctl00_catalogBody_updateMatches\"><tr id=\"" + guid + "_R0\" style=\"border-width:0px;\">"
            + "<td id=\"" + guid + "_C0_R0\"> </td>"
            + "<td id=\"" + guid + "_C1_R0\"><a>NVIDIA Display Driver Update (32.0.16.1091)</a></td>"
            + "<td id=\"" + guid + "_C2_R0\">Windows 11</td>"
            + "<td id=\"" + guid + "_C3_R0\">Drivers (Video)</td>"
            + "<td id=\"" + guid + "_C4_R0\">7/28/2026</td>"
            + "<td id=\"" + guid + "_C5_R0\">32.0.16.1091</td>"
            + "<td id=\"" + guid + "_C6_R0\"><span class=\"noDisplay\" id=\"" + guid + "_originalSize\">1235856647</span></td>"
            + "<td id=\"" + guid + "_C7_R0\"><input type=\"button\" /></td></tr></table>";
        var rows = UpdateCatalogFeedProvider.ParseSearchHtml(html);
        rows.Should().ContainSingle();
        rows[0].UpdateId.Should().Be(guid);
        rows[0].Version.Should().Be("32.0.16.1091");
        rows[0].SizeBytes.Should().Be(1235856647);

        var dlHtml = "downloadInformation[0].files[0].url = 'https://catalog.s.download.windowsupdate.com/d/msdownload/update/driver/a.cab';";
        UpdateCatalogFeedProvider.ParseCabUrls(dlHtml).Should().ContainSingle(u => u.EndsWith("a.cab", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Downloader_Validates_Https_Host_Size_And_Sha256_And_Produces_Clean_Dir()
    {
        using var root = new TempDir();

        // 非 HTTPS 拒绝
        var dl = CreateDownloader(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));
        var notHttps = await dl.DownloadAsync(Entry("http://" + AllowHost + "/a.cab", PayloadHash), root.Sub("a"), Opts(), "HWID");
        notHttps.ErrorCode.Should().Be("HttpsRequired");

        // 非白名单域拒绝
        var notAllowed = await dl.DownloadAsync(Entry("https://evil.example.net/a.cab", PayloadHash), root.Sub("b"), Opts(), "HWID");
        notAllowed.ErrorCode.Should().Be("HostNotAllowed");

        // 无期望哈希拒绝（强制 sha256 门禁）
        var noHash = await dl.DownloadAsync(Entry("https://" + AllowHost + "/a.cab", null), root.Sub("c"), Opts(), "HWID");
        noHash.ErrorCode.Should().Be("MissingExpectedSha256");

        // sha256 不符
        var mismatch = await dl.DownloadAsync(Entry("https://" + AllowHost + "/a.cab", new string('0', 64)), root.Sub("d"), Opts(), "HWID");
        mismatch.Succeeded.Should().BeFalse();
        mismatch.ErrorCode.Should().Be("Sha256Mismatch");
        File.Exists(Path.Combine(root.Path, "d", "_download.json")).Should().BeTrue();

        // 404 不重试直接失败
        var calls404 = 0;
        var dl404 = CreateDownloader(new StubHandler(_ =>
        {
            calls404++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        var http404 = await dl404.DownloadAsync(Entry("https://" + AllowHost + "/missing.cab", PayloadHash), root.Sub("e"), Opts(), "HWID");
        http404.ErrorCode.Should().Be("Http404");
        calls404.Should().Be(1);

        // 成功路径：干净目录只含 inf 与同目录依赖，_download.json 在外层
        var dlWithPayload = CreateDownloader(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes("CAB-PAYLOAD"))
        }));
        var successDir = root.Sub("ok");
        var ok = await dlWithPayload.DownloadAsync(Entry("https://" + AllowHost + "/good.cab", PayloadHash), successDir, Opts(), "PCI\\VEN_X");
        ok.Succeeded.Should().BeTrue(ok.ErrorCode + ": " + ok.Message);
        File.Exists(Path.Combine(ok.CleanDirectory!, "test.inf")).Should().BeTrue();
        File.Exists(Path.Combine(ok.CleanDirectory!, "test.sys")).Should().BeTrue();
        File.Exists(Path.Combine(ok.CleanDirectory!, "_download.json")).Should().BeFalse();
        var meta = File.ReadAllText(Path.Combine(successDir, "_download.json"));
        meta.Should().Contain("\"Succeeded\": true").And.Contain(PayloadHash);
    }

    [Theory]
    [InlineData("OfflineOrNetworkError")]
    [InlineData("Http404")]
    [InlineData("Sha256Mismatch")]
    [InlineData("SourceUnreachable")]
    [InlineData("WimIndexNotFound")]
    public async Task Five_Fault_Scenarios_All_UseBackup_And_Plan_Builds(string scenario)
    {
        using var root = new TempDir();
        var exportDir = root.Sub("DesktopOpsDrivers\\oem1");
        Directory.CreateDirectory(exportDir);
        File.WriteAllText(Path.Combine(exportDir, "e1d.inf"), "x");
        var backup = new DriverBackupResult(
            root.Sub("DesktopOpsDrivers"),
            [new DriverPackageRecord("oem1.inf", "oem1.inf", "Intel", "Net", "1.0.0.0", "2024-01-01", ["PCI\\VEN_8086&DEV_15F3"], ["NIC"], exportDir)],
            [], [], false);

        var packageDir = root.Sub("pkg-downloaded");
        Directory.CreateDirectory(packageDir);
        File.WriteAllText(Path.Combine(packageDir, "new.inf"), "x");

        IDriverFeedProvider provider;
        var downloader = new Mock<IDriverDownloader>();
        if (scenario == "OfflineOrNetworkError")
        {
            provider = new ThrowingProvider(new HttpRequestException("network down"));
        }
        else if (scenario == "SourceUnreachable")
        {
            provider = new StaticProvider(DriverFeedResult.Fail(DriverFeedSource.UpdateCatalog, "cat", "SourceUnreachable", "unreachable"));
        }
        else
        {
            var entry = Entry("https://" + AllowHost + "/drv.cab", PayloadHash) with
            {
                Version = "2.0.0.0",
                DownloadUrl = "https://" + AllowHost + "/drv.cab"
            };
            provider = new StaticProvider(DriverFeedResult.Ok(DriverFeedSource.UpdateCatalog, "cat", [entry]));
            var errorCode = scenario == "Http404" ? "Http404" : "Sha256Mismatch";
            downloader.Setup(d => d.DownloadAsync(It.IsAny<DriverFeedEntry>(), It.IsAny<string>(), It.IsAny<DriverFeedOptions>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DriverDownloadResult(false, null, null, 0, DateTimeOffset.UtcNow, errorCode, "injected"));
        }

        var classifier = new AudioComponentClassifier(new AudioCompanionManifest(["MEDIA"], ["HDAUDIO"], [], "unknown"));
        var pipeline = new DriverFeedPipeline(classifier, [provider], downloader.Object, [AllowHost]);
        var result = await pipeline.RunAsync(new DriverFeedPipelineRequest(
            backup,
            root.Sub("DesktopOpsDriverUpdates"),
            new DriverFeedOptions { AllowVendorDriverDownload = true, AllowedHosts = [AllowHost], MaxRetries = 0 },
            null));

        result.Report.Items.Should().OnlyContain(i => i.Action == DriverDecisionAction.UseBackup);
        result.OfflineBackupDirectories.Should().Contain(exportDir);
        result.DownloadedDriverDirectories.Should().BeEmpty();

        // 部署计划仍然成功生成且通过结构/哈希校验（WIM 索引不存在场景：不回落索引 1，也不阻断计划）
        if (scenario == "WimIndexNotFound")
        {
            PeDriverInjector.SelectWimIndex("Index : 1\nName : SomethingElse\n", new PeWimIndexSelection(["11PEX64"], null))
                .Succeeded.Should().BeFalse();
        }

        var unsigned = DeploymentPlanFactory.Build(new DeploymentPlanInput
        {
            JobId = "job-fault",
            Base = DesktopOps.Infrastructure.Pe.Guided.PeGuidedPlanFactory.WithAutoConfirmToken(
                new DesktopOps.Infrastructure.Pe.Guided.PeGuidedPlanInput
                {
                    Mode = DesktopOps.Infrastructure.Pe.Guided.PeGuidedMode.Auto,
                    DiskNumber = 0,
                    WindowsPartitionNumber = 3,
                    WindowsPartitionSizeBytes = 64L * 1024 * 1024 * 1024,
                    InstallIndex = 1,
                    DriverDirs = result.OfflineBackupDirectories.ToList()
                })
        });
        using var key = new BcdApprovalTestKey();
        var plan = BcdApprovalTestFactory.SignedV2(unsigned, key);
        DeploymentPlanValidator.Validate(plan).Should().BeEmpty();
    }

    [Fact]
    public async Task Feed_Pipeline_Prefers_Vendor_On_Tie_And_Newer_Version_Overall()
    {
        using var root = new TempDir();
        var exportDir = root.Sub("drv");
        Directory.CreateDirectory(exportDir);
        var backup = new DriverBackupResult(root.Path, [new DriverPackageRecord("a.inf", "a.inf", "Intel", "Net", "1.0.0.0", "2024-01-01", ["HWID1"], [], exportDir)], [], [], false);
        var vendorEntry = Entry("https://" + AllowHost + "/v.cab", PayloadHash) with { Source = DriverFeedSource.Vendor, ProviderId = "vendor-x", Version = "2.0.0.0", DownloadUrl = "https://" + AllowHost + "/v.cab" };
        var catEntry = vendorEntry with { Source = DriverFeedSource.UpdateCatalog, ProviderId = "cat", DownloadUrl = "https://" + AllowHost + "/c.cab" };

        DriverFeedEntry? captured = null;
        var dl = new Mock<IDriverDownloader>();
        dl.Setup(d => d.DownloadAsync(It.IsAny<DriverFeedEntry>(), It.IsAny<string>(), It.IsAny<DriverFeedOptions>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<DriverFeedEntry, string, DriverFeedOptions, string, CancellationToken>((e, _, _, _, _) => captured = e)
            .ReturnsAsync(new DriverDownloadResult(true, root.Sub("clean"), PayloadHash, 100, DateTimeOffset.UtcNow, null, null));

        var pipeline = new DriverFeedPipeline(
            new AudioComponentClassifier(new AudioCompanionManifest(["MEDIA"], [], [], "u")),
            [
                new StaticProvider(DriverFeedResult.Ok(DriverFeedSource.UpdateCatalog, "cat", [catEntry])),
                new StaticProvider(DriverFeedResult.Ok(DriverFeedSource.Vendor, "vendor-x", [vendorEntry]))
            ],
            dl.Object,
            [AllowHost]);
        var res = await pipeline.RunAsync(new DriverFeedPipelineRequest(backup, root.Sub("updates"), new DriverFeedOptions { AllowVendorDriverDownload = true, AllowedHosts = [AllowHost] }, null));
        captured.Should().NotBeNull();
        captured!.Source.Should().Be(DriverFeedSource.Vendor, "同版本时厂商官方优先");
        res.Report.Items.Single().Action.Should().Be(DriverDecisionAction.UseDownloaded);
        res.Report.Items.Single().Sha256.Should().Be(PayloadHash);
    }

    [Fact]
    public async Task Backup_Atomic_Publish_Removes_Stale_Dirs_And_Writes_Partial_Manifest()
    {
        using var root = new TempDir();
        var destination = Path.Combine(root.Path, "backup");
        var failSecond = false;

        var runner = new Mock<IProcessRunner>();
        runner.Setup(r => r.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest req, CancellationToken _) =>
            {
                if (req.FileName == "powershell.exe")
                {
                    return new ProcessResult(0, DeviceJson(["oem1.inf", "oem2.inf"]), "", TimeSpan.Zero);
                }

                var inf = req.Arguments[1];
                var outDir = req.Arguments[2];
                Directory.CreateDirectory(outDir);
                File.WriteAllText(Path.Combine(outDir, "drv.inf"), "inf");
                if (failSecond && inf == "oem2.inf")
                {
                    return new ProcessResult(5, "", "export failed", TimeSpan.Zero);
                }

                return new ProcessResult(0, "ok", "", TimeSpan.Zero);
            });

        var service = new DriverBackupService(runner.Object, DriverExclusionPolicy.Empty);
        var first = await service.BackupAsync(new DriverBackupRequest(destination));
        first.Succeeded.Should().BeTrue();
        Directory.Exists(Path.Combine(destination, "oem2")).Should().BeTrue();

        failSecond = true;
        var second = await service.BackupAsync(new DriverBackupRequest(destination));
        second.Succeeded.Should().BeFalse();
        // oem2 这次失败，旧目录中的残留 oem2 子目录不保留，新目录与 manifest 同时原子替换
        Directory.Exists(Path.Combine(destination, "oem2")).Should().BeFalse();
        Directory.Exists(Path.Combine(destination, "oem1")).Should().BeTrue();
        var loaded = DriverBackupManifestStore.Load(destination);
        loaded.Should().NotBeNull();
        loaded!.Partial.Should().BeTrue();
        loaded.Errors.Should().NotBeNullOrEmpty();
        Directory.Exists(destination + ".new").Should().BeFalse();
    }

    [Fact]
    public async Task Backup_Creates_Export_Target_Dir_Before_Pnputil()
    {
        // 回归：真实 pnputil /export-driver 不会自建目标目录，缺失时以退出码 2 失败；
        // 备份服务必须在调用前创建每个驱动的 exportTarget 子目录，否则全部导出失败、备份为空、阵列/VMD 驱动匹配不到。
        using var root = new TempDir();
        var destination = Path.Combine(root.Path, "backup");
        var callsWithMissingDir = 0;

        var runner = new Mock<IProcessRunner>();
        runner.Setup(r => r.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest req, CancellationToken _) =>
            {
                if (req.FileName == "powershell.exe")
                {
                    return new ProcessResult(0, DeviceJson(["oem1.inf", "oem2.inf"]), "", TimeSpan.Zero);
                }

                var outDir = req.Arguments[2];
                if (!Directory.Exists(outDir))
                {
                    callsWithMissingDir++;
                    // 模拟 pnputil：正文写在 stdout，退出码 2，"目标目录缺失或无效"。
                    return new ProcessResult(2, "无法导出驱动程序: 目标目录缺失或无效。", "", TimeSpan.Zero);
                }

                File.WriteAllText(Path.Combine(outDir, "drv.inf"), "inf");
                return new ProcessResult(0, "已导出的驱动程序数: 1", "", TimeSpan.Zero);
            });

        var service = new DriverBackupService(runner.Object, DriverExclusionPolicy.Empty);
        var result = await service.BackupAsync(new DriverBackupRequest(destination));

        callsWithMissingDir.Should().Be(0, "服务应先在 pnputil 调用前创建 exportTarget 目录");
        result.Succeeded.Should().BeTrue();
        result.Packages.Should().HaveCount(2);
        File.Exists(Path.Combine(destination, "oem1", "drv.inf")).Should().BeTrue();
        File.Exists(Path.Combine(destination, "oem2", "drv.inf")).Should().BeTrue();
    }

    [Fact]
    public void Production_Driver_Manifests_Load_And_Whitelist_Blocks_Vendor_Disable()
    {
        var driversDir = FindRepoDirectory(Path.Combine("manifests", "drivers"));
        var audio = new AudioComponentClassifier(DriverManifestLoader.LoadAudioCompanionManifest(driversDir));
        audio.ClassifyPackage("hdxrt.inf", "Realtek", "MEDIA", ["HDAUDIO\\1"], ["hdxrt.inf", "rtk64.sys"]).Kind.Should().Be(AudioComponentKind.AudioFunction);
        audio.ClassifyPackage("dtsapo4ultraasusextensionpkg.inf", "DTS", "MEDIA", [], []).Kind.Should().Be(AudioComponentKind.AudioCompanion);
        audio.ClassifyPackage("a-volutenh3aposwc.inf", "A-Volute", "MEDIA", [], ["NahimicService.exe"]).Kind.Should().Be(AudioComponentKind.AudioCompanion);
        audio.ClassifyPackage("dax3swcaposvc.inf", "Dolby", "", [], ["DolbyDax3Apo.dll"]).Kind.Should().Be(AudioComponentKind.AudioCompanion);
        audio.ClassifyPackage("oem-rtk.inf", "Realtek", "MEDIA", ["HDAUDIO\\FUNC_01"], ["DolbyDAX2APOv211.dll"]).Kind.Should().Be(AudioComponentKind.AudioCompanion);

        var filters = DriverManifestLoader.LoadWindowsUpdateBlockRules(driversDir);
        filters.Should().Contain(r => r.Vendor == "amd").And.Contain(r => r.Vendor == "nvidia");
        filters.Where(r => r.Vendor is not null).Should().OnlyContain(r => r.RespectOptimizationSwitch && !r.AllowGlobalFallback);

        var feedConfig = DriverFeedConfigurationLoader.Load(driversDir);
        feedConfig.Providers.Where(p => p.Source == DriverFeedSource.Vendor).Should().OnlyContain(p => !p.Enabled);
        feedConfig.Providers.Single(p => p.Source == DriverFeedSource.UpdateCatalog).Enabled.Should().BeTrue();

        var whitelist = VendorKeepWhitelist.Load(driversDir);
        whitelist.VendorIds.Should().Contain(["amd", "nvidia"]);
        whitelist.IsBlocked(new OptimizeOperation { Kind = "serviceStart", Service = "NVDisplay.ContainerLocalSystem", StartType = 4 }).Should().BeTrue();
        whitelist.IsBlocked(new OptimizeOperation { Kind = "serviceStart", Service = "AUEPLauncher", StartType = 4 }).Should().BeTrue();
        whitelist.IsBlocked(new OptimizeOperation { Kind = "serviceStart", Service = "AMD Crash Defender Service", StartType = 4 }).Should().BeTrue();
        whitelist.IsBlocked(new OptimizeOperation { Kind = "serviceStart", Service = "PcaSvc", StartType = 4 }).Should().BeFalse();

        // 虚拟显示/虚拟网卡/虚拟机显卡等虚拟设备不列入备份与迁移
        var exclusions = DriverManifestLoader.LoadExclusionPolicy(driversDir);
        exclusions.GetExclusionReason("VMware", "VMware SVGA 3D", "Display", ["PCI\\VEN_15AD&DEV_0405"]).Should().NotBeNull();
        exclusions.GetExclusionReason("Microsoft", "Microsoft Basic Display Adapter", "Display", ["ROOT\\BASICDISPLAY"]).Should().NotBeNull();
        exclusions.GetExclusionReason("Oray", "OrayIddDriver Device", "Display", ["ROOT\\DISPLAY\\0001"]).Should().NotBeNull();
        exclusions.GetExclusionReason("Red Hat", "Red Hat VirtIO Ethernet Adapter", "Net", ["PCI\\VEN_1AF4&DEV_1041"]).Should().NotBeNull();
        exclusions.GetExclusionReason("Microsoft", "Hyper-V Virtual Ethernet Adapter", "Net", ["ROOT\\VMS_MP"]).Should().NotBeNull();
        exclusions.GetExclusionReason("", "Sonic Studio Virtual Mixer", "MEDIA", ["SWD\\MMDEVAPI\\{0.0.0.00000000}"]).Should().NotBeNull();
        exclusions.GetExclusionReason("Realtek", "Realtek PCIe GbE Family Controller", "Net", ["PCI\\VEN_10EC&DEV_8168"]).Should().BeNull();
        exclusions.GetExclusionReason("AMD", "AMD Radeon RX 6750 XT", "Display", ["PCI\\VEN_1002&DEV_73DF"]).Should().BeNull();
    }

    [Fact]
    public async Task VirtualMachine_Short_Circuit_Clears_Everything_And_Keeps_Plan_Free_Of_Drivers()
    {
        using var root = new TempDir();
        var manifestDir = root.Sub("manifests");
        File.WriteAllText(Path.Combine(manifestDir, "virtualization.yaml"), "schemaVersion: 1\nkind: drivers.virtualization\npatterns:\n  - platform: VMware\n    keywords: ['VMware']\n");
        var runner = new Mock<IProcessRunner>();
        runner.Setup(r => r.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, """{"manufacturer":"VMware, Inc.","model":"VMware Virtual Platform","biosVendor":"VMware","biosVersion":"6.0","hypervisorPresent":true}""", "", TimeSpan.Zero));

        var svc = new DriverPreparationService(
            new VirtualMachineDetector(runner.Object, manifestDir),
            new StorageControllerProbe(runner.Object, manifestDir),
            new DriverBackupService(runner.Object, DriverExclusionPolicy.Empty));
        var result = await svc.PrepareAsync(new DriverPreparationRequest(root.Sub("backup")));
        result.SkippedAllDrivers.Should().BeTrue();
        result.DeferredDriverDirectories.Should().BeEmpty();
        result.OfflineBackupDirectories.Should().BeEmpty();
        result.DownloadedDriverDirectories.Should().BeEmpty();
        result.GpuProtection!.SkippedReason.Should().Be(GpuProtectionGate.ReasonVmDetected);
        runner.Verify(r => r.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private static string DeviceJson(IReadOnlyList<string> infs)
        => "[" + string.Join(",", infs.Select(inf => "{\"deviceName\":\"" + inf + "\",\"deviceId\":\"PCI\\\\VEN_8086&DEV_15F3\",\"infName\":\"" + inf + "\",\"provider\":\"Intel\",\"className\":\"Net\",\"driverVersion\":\"1.0.0.0\",\"driverDate\":\"2024-01-01\",\"isSigned\":true}")) + "]";

    private static DriverDownloader CreateDownloader(HttpMessageHandler handler, IProcessRunner? runner = null)
        => new(new HttpClient(handler), runner ?? FakeTarRunner());

    private static IProcessRunner FakeTarRunner()
    {
        var mock = new Mock<IProcessRunner>();
        mock.Setup(r => r.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest req, CancellationToken _) =>
            {
                var cIndex = Array.IndexOf(req.Arguments.ToArray(), "-C");
                var dir = req.Arguments[cIndex + 1];
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, "test.inf"), Encoding.UTF8.GetBytes("inf"));
                File.WriteAllBytes(Path.Combine(dir, "test.sys"), Encoding.UTF8.GetBytes("sys"));
                return new ProcessResult(0, "", "", TimeSpan.Zero);
            });
        return mock.Object;
    }

    private static DriverFeedEntry Entry(string? url, string? sha)
        => new(DriverFeedSource.UpdateCatalog, "microsoft-update-catalog", "Title", "1.2.3.4", "2025-01-01", ["HWID1"], true, url, sha, 10, "entry1", "u1");

    private static DriverFeedOptions Opts()
        => new() { AllowedHosts = [AllowHost], MaxRetries = 2, RetryBackoff = TimeSpan.Zero, DownloadTimeout = TimeSpan.FromSeconds(5) };

    private static string FindRepoDirectory(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent!;
        }

        throw new DirectoryNotFoundException(relative);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    private sealed class StaticProvider(DriverFeedResult result) : IDriverFeedProvider
    {
        public DriverFeedSource Source => result.Source;
        public string Id => result.ProviderId;
        public bool Enabled => true;
        public Task<DriverFeedResult> QueryAsync(DriverFeedQuery query, DriverFeedOptions options, CancellationToken cancellationToken = default)
            => Task.FromResult(result);
    }

    private sealed class ThrowingProvider(Exception exception) : IDriverFeedProvider
    {
        public DriverFeedSource Source => DriverFeedSource.UpdateCatalog;
        public string Id => "throwing";
        public bool Enabled => true;
        public Task<DriverFeedResult> QueryAsync(DriverFeedQuery query, DriverFeedOptions options, CancellationToken cancellationToken = default)
            => throw exception;
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dops-t-" + Guid.NewGuid().ToString("N")[..8]);

        public TempDir() => Directory.CreateDirectory(Path);

        public string Sub(string name)
        {
            var p = System.IO.Path.Combine(Path, name);
            Directory.CreateDirectory(p);
            return p;
        }

        public void Dispose()
        {
            try { Directory.Delete(Path, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
