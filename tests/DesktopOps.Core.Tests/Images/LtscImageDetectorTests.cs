using DesktopOps.Core.Images;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Images;

public sealed class LtscImageDetectorTests
{
    [Theory]
    [InlineData("Windows 10 Enterprise LTSC 2021")]
    [InlineData("Windows 10 Enterprise 2019 LTSC")]
    [InlineData("Windows 10 企业版 LTSC")]
    [InlineData("Windows 10 IoT 企业版 LTSC 2021")]
    [InlineData("Windows 11 Enterprise LTSC 2024")]
    [InlineData("Windows 10 Enterprise 2016 LTSB")]
    [InlineData("Windows 10 企业版 2016 长期服务版")]
    public void Ltsc_Names_Are_Detected(string name)
    {
        LtscImageDetector.IsLtscName(name).Should().BeTrue();
    }

    [Theory]
    [InlineData("EnterpriseS")]
    [InlineData("IoTEnterpriseS")]
    [InlineData("EnterpriseSN")]
    public void Ltsc_Edition_Ids_Are_Detected(string edition)
    {
        LtscImageDetector.IsLtscName("Windows 10 Enterprise", edition).Should().BeTrue();
    }

    [Theory]
    [InlineData("Windows 10 Pro")]
    [InlineData("Windows 10 Enterprise")]
    [InlineData("Windows 10 Home")]
    [InlineData("Windows 11 Pro")]
    [InlineData("Windows Server 2019 Standard")]
    [InlineData("Windows Server 2022 Datacenter (Desktop Experience)")]
    public void Non_Ltsc_Names_Are_Not_Detected(string name)
    {
        LtscImageDetector.IsLtscName(name).Should().BeFalse();
    }

    [Theory]
    [InlineData("Professional")]
    [InlineData("Enterprise")]
    [InlineData("EnterpriseN")]
    [InlineData("IoTEnterprise")]
    [InlineData("ServerStandard")]
    public void Non_Ltsc_Edition_Ids_Are_Not_Detected(string edition)
    {
        LtscImageDetector.IsLtscName("Windows 10 Enterprise", edition).Should().BeFalse();
    }

    [Fact]
    public void Index_With_Ltsc_Edition_Is_Detected()
    {
        var index = new ImageIndexInfo(1, "Windows 10 Enterprise", Edition: "EnterpriseS");

        LtscImageDetector.IsLtscIndex(index).Should().BeTrue();
    }

    [Fact]
    public void Index_With_Ltsc_Description_Is_Detected()
    {
        var index = new ImageIndexInfo(2, "Windows 10 Enterprise", Description: "LTSC 2021");

        LtscImageDetector.IsLtscIndex(index).Should().BeTrue();
    }

    [Fact]
    public void Regular_Index_Is_Not_Ltsc()
    {
        var index = new ImageIndexInfo(1, "Windows 10 Pro", Edition: "Professional");

        LtscImageDetector.IsLtscIndex(index).Should().BeFalse();
    }

    [Fact]
    public void Null_Index_Is_Not_Ltsc()
    {
        LtscImageDetector.IsLtscIndex(null).Should().BeFalse();
    }

    [Fact]
    public void Contains_Ltsc_Detects_Mixed_Indexes()
    {
        ImageIndexInfo[] indexes =
        [
            new(1, "Windows 10 Pro", Edition: "Professional"),
            new(2, "Windows 10 Enterprise LTSC", Edition: "EnterpriseS")
        ];

        LtscImageDetector.ContainsLtsc(indexes).Should().BeTrue();
        LtscImageDetector.ContainsLtsc([indexes[0]]).Should().BeFalse();
    }

    [Fact]
    public void Select_Preferred_Ltsc_Prefers_Enterprise_Over_Iot()
    {
        ImageIndexInfo[] indexes =
        [
            new(1, "Windows 10 IoT 企业版 LTSC", Edition: "IoTEnterpriseS"),
            new(2, "Windows 10 企业版 LTSC", Edition: "EnterpriseS")
        ];

        var selected = LtscImageDetector.SelectPreferredLtsc(indexes);

        selected.Should().NotBeNull();
        selected!.Index.Should().Be(2);
    }

    [Fact]
    public void Select_Preferred_Ltsc_Falls_Back_To_Iot_When_Only_Iot_Present()
    {
        ImageIndexInfo[] indexes =
        [
            new(1, "Windows 10 Pro", Edition: "Professional"),
            new(2, "Windows 10 IoT Enterprise LTSC", Edition: "IoTEnterpriseS")
        ];

        var selected = LtscImageDetector.SelectPreferredLtsc(indexes);

        selected.Should().NotBeNull();
        selected!.Index.Should().Be(2);
    }

    [Fact]
    public void Select_Preferred_Ltsc_Returns_Null_When_No_Ltsc()
    {
        ImageIndexInfo[] indexes =
        [
            new(1, "Windows 10 Pro", Edition: "Professional")
        ];

        LtscImageDetector.SelectPreferredLtsc(indexes).Should().BeNull();
    }
}
