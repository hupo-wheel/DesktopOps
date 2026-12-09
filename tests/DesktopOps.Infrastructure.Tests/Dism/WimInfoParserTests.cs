using DesktopOps.Infrastructure.Dism;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Dism;

public sealed class WimInfoParserTests
{
    [Fact]
    public void Parses_Multiple_Images()
    {
        var images = WimInfoParser.Parse(SampleWimOutput.TwoImages);

        images.Should().HaveCount(2);
        images[0].Index.Should().Be(1);
        images[0].Name.Should().Be("Windows 11 Pro");
        images[0].SizeBytes.Should().Be(4_000_000_000);
        images[0].Architecture.Should().Be("x64");
        images[0].Edition.Should().Be("Professional");
        images[0].IsBootable.Should().BeFalse();
        images[1].Index.Should().Be(2);
        images[1].Name.Should().Be("Windows 11 Enterprise");
        images[1].Description.Should().Be("Windows 11 Enterprise : volume license");
        images[1].IsBootable.Should().BeTrue();
    }

    [Fact]
    public void Parses_Languages()
    {
        var images = WimInfoParser.Parse(SampleWimOutput.TwoImages);

        images[0].Languages.Should().NotBeNull();
        images[0].Languages!.Should().Equal("en-US (Default)", "zh-CN");
        images[1].Languages!.Should().Equal("en-US (Default)");
    }

    [Fact]
    public void Throws_When_Output_Has_No_Image_Index()
    {
        var action = () => WimInfoParser.Parse("Deployment Image Servicing and Management tool");

        action.Should().Throw<FormatException>();
    }
}
