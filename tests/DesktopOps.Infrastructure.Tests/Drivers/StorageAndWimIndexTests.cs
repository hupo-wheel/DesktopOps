using DesktopOps.Core.Drivers;
using DesktopOps.Infrastructure.Drivers;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Drivers;

public sealed class StorageAndWimIndexTests
{
    [Fact]
    public void Storage_Driver_Match_Does_Not_Pick_Intel_Audio_Nic_Bluetooth()
    {
        var storage = new StorageControllerInfo(
            StorageControllerKind.IntelVmd,
            "PCI\\VEN_8086&DEV_7A38&SUBSYS_86941043&REV_11\\3",
            "Intel(R) VMD Controller",
            RequiresDriverInjection: true)
        {
            MatchedInstanceIds = ["PCI\\VEN_8086&DEV_7A38&SUBSYS_86941043&REV_11\\3"]
        };
        var packages = new List<DriverPackageRecord>
        {
            Pkg("iaStorVD.inf", @"D:\drv\vmd", ["PCI\\VEN_8086&DEV_7A38&SUBSYS_86941043"]),
            Pkg("hdxrt.inf", @"D:\drv\audio", ["PCI\\VEN_8086&DEV_A0C8&SUBSYS_1"]),
            Pkg("e1d.inf", @"D:\drv\nic", ["PCI\\VEN_8086&DEV_15F3&SUBSYS_2"]),
            Pkg("ibtusb.inf", @"D:\drv\bt", ["USB\\VID_8087&PID_0026"]),
            Pkg("other-vmd-sub.sys", @"D:\drv\vmd2", ["PCI\\VEN_8086&DEV_7A38&SUBSYS_99999999"])
        };

        var matched = StorageDriverMatcher.FindMatchingDirectories(storage, packages);
        matched.Should().BeEquivalentTo([@"D:\drv\vmd", @"D:\drv\vmd2"]);
        matched.Should().NotContain(p => p.Contains("audio", StringComparison.OrdinalIgnoreCase));
        matched.Should().NotContain(p => p.Contains("nic", StringComparison.OrdinalIgnoreCase));
        matched.Should().NotContain(p => p.Contains("bt", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Storage_Driver_Match_Uses_ServiceName_When_Only_Best_Controller_Ids()
    {
        var storage = new StorageControllerInfo(StorageControllerKind.AmdRaid, "PCI\\VEN_1022&DEV_43BD", "AMD RAID", true);
        var packages = new List<DriverPackageRecord>
        {
            Pkg("rcraid.inf", @"D:\drv\raid", ["PCI\\VEN_1022&DEV_43BD&SUBSYS_1"]),
            Pkg("amdkmdap.inf", @"D:\drv\gpu", ["PCI\\VEN_1002&DEV_744C"])
        };
        StorageDriverMatcher.FindMatchingDirectories(storage, packages).Should().Equal([@"D:\drv\raid"]);
    }

    [Fact]
    public void Array_Mode_Packages_Are_Picked_For_Dual_Mode_Injection_Even_When_Not_In_Raid_Mode()
    {
        // 规则令牌来自 manifests/drivers/storage-controllers.yaml 的 packageContains。
        var rules = new List<StorageControllerRule>
        {
            new("intel-vmd", StorageControllerKind.IntelVmd, "VEN_8086", ["Intel(R) VMD"], ["iaStorVD"],
                ["iaStorVD", "iaStorAC", "iaStorAHCI", "iastor", "Intel(R) Rapid Storage"]),
            new("amd-raid", StorageControllerKind.AmdRaid, "VEN_1022", ["AMD RAID"], ["rcraid"],
                ["rcraid", "amdraid", "rcbottom"])
        };
        var packages = new List<DriverPackageRecord>
        {
            Pkg("iaStorVD.inf", @"D:\drv\vmd", []),
            Pkg("iaStorAC.inf", @"D:\drv\rst", []),
            Pkg("rcraid.inf", @"D:\drv\amdraid", []),
            Pkg("hdxrt.inf", @"D:\drv\audio", []),
            Pkg("e1d.inf", @"D:\drv\nic", [])
        };

        // 当前处于 AHCI/NVMe（无需注入）时，仍应识别出阵列驱动做双模式预注入。
        StorageDriverMatcher
            .FindArrayModeDriverDirectories(rules, packages)
            .Should()
            .BeEquivalentTo([@"D:\drv\amdraid", @"D:\drv\rst", @"D:\drv\vmd"]);

        // 无令牌规则（清单缺失）时不猜测、不注入。
        StorageDriverMatcher
            .FindArrayModeDriverDirectories([], packages)
            .Should()
            .BeEmpty();
    }

    [Fact]
    public void Wim_Index_Selection_Never_Falls_Back_To_1()
    {
        const string dismText = """
部署映像服务和管理工具
版本: 10.0.22621.0

详细信息: WIM

Index : 1
Name : Windows PE
Description : Windows PE image

Index : 2
Name : 11PEX64
Description : FirPE 11P Ex64
""";
        // 上面真实 DISM 输出为英文（Index : 1）——WimInfoParser 兼容 "Index : 1"
        var good = PeDriverInjector.SelectWimIndex(dismText, new PeWimIndexSelection(["11PEX64"], null));
        good.Succeeded.Should().BeTrue();
        good.Index.Should().Be(2);

        var explicitMissing = PeDriverInjector.SelectWimIndex(dismText, new PeWimIndexSelection([], 5));
        explicitMissing.Succeeded.Should().BeFalse();
        explicitMissing.Index.Should().BeNull();

        var noMatch = PeDriverInjector.SelectWimIndex(dismText, new PeWimIndexSelection(["NonExistentName"], null));
        noMatch.Succeeded.Should().BeFalse();
        noMatch.Index.Should().BeNull();

        var parseFailure = PeDriverInjector.SelectWimIndex("garbage output without index", PeWimIndexSelection.Default);
        parseFailure.Succeeded.Should().BeFalse();
        parseFailure.Index.Should().BeNull();
    }

    [Fact]
    public async Task ResolveWimIndexAsync_Returns_Failure_When_GetWimInfo_Fails_Or_Index_Missing()
    {
        using var tempFile = new TempWimFile();
        var runner = new Mock<IProcessRunner>();
        runner.Setup(r => r.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(1, "", "DISM error 5", TimeSpan.Zero));
        var injector = new PeDriverInjector(runner.Object);
        var result = await injector.ResolveWimIndexAsync(tempFile.Path, PeWimIndexSelection.Default);
        result.Succeeded.Should().BeFalse();
        result.Index.Should().BeNull();

        runner.Setup(r => r.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "Index : 1\r\nName : SomethingElse\r\n", "", TimeSpan.Zero));
        var noMatch = await injector.ResolveWimIndexAsync(tempFile.Path, new PeWimIndexSelection(["11PEX64"], null));
        noMatch.Succeeded.Should().BeFalse();
        noMatch.Index.Should().BeNull();
    }

    private static DriverPackageRecord Pkg(string inf, string dir, IReadOnlyList<string> hwids)
        => new(inf, inf, "Vendor", "Class", "1.0.0.0", "2024-01-01", hwids, [], dir);

    private sealed class TempWimFile : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dops-test-" + Guid.NewGuid().ToString("N")[..8] + ".wim");

        public TempWimFile() => File.WriteAllText(Path, "wim");

        public void Dispose() => File.Delete(Path);
    }
}
