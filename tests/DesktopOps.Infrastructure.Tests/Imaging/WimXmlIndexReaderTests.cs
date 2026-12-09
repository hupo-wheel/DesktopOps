using DesktopOps.Infrastructure.Imaging;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Imaging;

public sealed class WimXmlIndexReaderTests
{
    [Fact]
    public void Reads_Two_Images_Ordered_By_Index()
    {
        using var workspace = new TestWorkspace();
        var wimPath = SyntheticWim.Create(workspace);

        var images = WimXmlIndexReader.Read(wimPath);

        images.Should().HaveCount(2);
        images[0].Index.Should().Be(1);
        images[0].Name.Should().Be("Windows 11 Education");
        images[0].Edition.Should().Be("Education");
        images[1].Index.Should().Be(2);
        images[1].Name.Should().Be("Windows 11 Pro");
        images[1].Description.Should().Be("Pro");
        images[1].ExpandedSizeBytes.Should().Be(200);
        images[1].Version.Should().Be("10.0.22631");
        images[1].Languages.Should().ContainSingle().Which.Should().Be("zh-CN");
    }

    [Fact]
    public void Non_Wim_Header_Is_Rejected()
    {
        using var workspace = new TestWorkspace();
        var path = SyntheticWim.Create(workspace, validHeader: false);

        var act = () => WimXmlIndexReader.Read(path);

        act.Should().Throw<WimXmlIndexException>().WithMessage("*MSWIM*");
    }

    [Fact]
    public void Missing_Xml_Resource_Is_Rejected()
    {
        using var workspace = new TestWorkspace();
        var path = SyntheticWim.Create(workspace, includeXml: false);

        var act = () => WimXmlIndexReader.Read(path);

        act.Should().Throw<WimXmlIndexException>().WithMessage("*XML 资源*");
    }

    [Fact]
    public void Xml_Without_Closing_Tag_Is_Rejected()
    {
        using var workspace = new TestWorkspace();
        var path = SyntheticWim.Create(workspace, xml: "<WIM><IMAGE INDEX=\"1\"><NAME>X</NAME></IMAGE>");

        var act = () => WimXmlIndexReader.Read(path);

        act.Should().Throw<WimXmlIndexException>().WithMessage("*</WIM>*");
    }
}
