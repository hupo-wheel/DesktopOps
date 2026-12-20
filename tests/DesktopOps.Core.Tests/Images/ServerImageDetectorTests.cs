using DesktopOps.Core.Images;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Images;

public sealed class ServerImageDetectorTests
{
    [Theory]
    [InlineData("Windows Server 2022 Datacenter (Desktop Experience)")]
    [InlineData("Windows Server 2019 Standard")]
    [InlineData("Windows Server 2012 R2 Datacenter (Server Core Installation)")]
    [InlineData("Windows Server 2008 R2 SERVERSTANDARD")]
    [InlineData("Windows Server 2025 数据中心版（桌面体验）")]
    public void Server_Names_Are_Detected(string name)
    {
        ServerImageDetector.IsServerName(name).Should().BeTrue();
    }

    [Theory]
    [InlineData("ServerDatacenter")]
    [InlineData("ServerStandard")]
    [InlineData("ServerStandardCore")]
    [InlineData("ServerSolution")]
    public void Server_Edition_Ids_Are_Detected(string edition)
    {
        ServerImageDetector.IsServerName(null, edition).Should().BeTrue();
    }

    [Theory]
    [InlineData("Windows 11 Pro")]
    [InlineData("Windows 10 Home")]
    [InlineData("Windows 10 Enterprise")]
    [InlineData("Windows 7 PROFESSIONAL")]
    public void Client_Names_Are_Not_Server(string name)
    {
        ServerImageDetector.IsServerName(name).Should().BeFalse();
    }

    [Theory]
    [InlineData("Core")]
    [InlineData("Professional")]
    [InlineData("Education")]
    [InlineData("Enterprise")]
    public void Client_Edition_Ids_Are_Not_Server(string edition)
    {
        ServerImageDetector.IsServerName("Windows 11 Pro", edition).Should().BeFalse();
    }

    [Fact]
    public void Index_With_Server_Edition_But_Neutral_Name_Is_Server()
    {
        var index = new ImageIndexInfo(1, "Microsoft Windows Operating System", Edition: "ServerDatacenter");

        ServerImageDetector.IsServerIndex(index).Should().BeTrue();
    }

    [Fact]
    public void Contains_Server_Image_Scans_All_Indexes()
    {
        var indexes = new[]
        {
            new ImageIndexInfo(1, "Windows 11 Home"),
            new ImageIndexInfo(2, "Windows 11 Pro"),
            new ImageIndexInfo(3, "Windows Server 2022 Standard")
        };

        ServerImageDetector.ContainsServerImage(indexes).Should().BeTrue();
    }

    [Fact]
    public void Select_Prefers_Datacenter_Desktop_Experience()
    {
        var indexes = new[]
        {
            new ImageIndexInfo(1, "Windows Server 2022 Standard"),
            new ImageIndexInfo(2, "Windows Server 2022 Standard (Desktop Experience)"),
            new ImageIndexInfo(3, "Windows Server 2022 Datacenter"),
            new ImageIndexInfo(4, "Windows Server 2022 Datacenter (Desktop Experience)")
        };

        var selected = ServerImageDetector.SelectDatacenterDesktop(indexes);

        selected.Should().NotBeNull();
        selected!.Index.Should().Be(4);
        selected.Name.Should().Contain("Desktop Experience");
    }

    [Fact]
    public void Select_Falls_Back_To_Gui_Default_When_No_Desktop_Experience_Label()
    {
        // 2012 R2 时代的 GUI 版本没有 “(Desktop Experience)” 后缀，Server Core 才有显式后缀。
        var indexes = new[]
        {
            new ImageIndexInfo(1, "Windows Server 2012 R2 Standard"),
            new ImageIndexInfo(2, "Windows Server 2012 R2 Standard (Server Core Installation)"),
            new ImageIndexInfo(3, "Windows Server 2012 R2 Datacenter"),
            new ImageIndexInfo(4, "Windows Server 2012 R2 Datacenter (Server Core Installation)")
        };

        var selected = ServerImageDetector.SelectDatacenterDesktop(indexes);

        selected.Should().NotBeNull();
        selected!.Index.Should().Be(3);
    }

    [Fact]
    public void Select_Returns_Null_Without_Datacenter_Edition()
    {
        var indexes = new[]
        {
            new ImageIndexInfo(1, "Windows Server 2022 Standard"),
            new ImageIndexInfo(2, "Windows Server 2022 Essentials")
        };

        ServerImageDetector.SelectDatacenterDesktop(indexes).Should().BeNull();
    }
}
