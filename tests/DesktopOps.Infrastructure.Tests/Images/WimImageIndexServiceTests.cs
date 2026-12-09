using DesktopOps.Core.Images;
using DesktopOps.Infrastructure.Dism;
using DesktopOps.Infrastructure.Images;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class WimImageIndexServiceTests
{
    [Fact]
    public async Task GetIndexes_Maps_Dism_Image_Fields()
    {
        using var workspace = new TestWorkspace();
        var wimPath = workspace.CreateFile("install.wim", "test");
        var dism = new Mock<IDismService>(MockBehavior.Strict);
        dism.Setup(item => item.GetWimInfoAsync(
                wimPath,
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WimInfo(wimPath,
            [
                new WimImageInfo(
                    Index: 1,
                    Name: "Windows 11 Pro",
                    Description: "Pro",
                    SizeBytes: 123,
                    Architecture: "x64",
                    Version: "10.0.22621",
                    Edition: "Professional",
                    IsBootable: true,
                    Languages: ["zh-CN", "en-US"])
            ]));
        var service = new WimImageIndexService(dism.Object);
        var image = CreateCachedImage(wimPath, "install.wim");

        var indexes = await service.GetIndexesAsync(image);

        indexes.Should().ContainSingle();
        indexes[0].Index.Should().Be(1);
        indexes[0].Name.Should().Be("Windows 11 Pro");
        indexes[0].ExpandedSizeBytes.Should().Be(123);
        indexes[0].Architecture.Should().Be("x64");
        indexes[0].Languages.Should().Equal("zh-CN", "en-US");
    }

    [Fact]
    public async Task GetIndexes_Accepts_Esd()
    {
        using var workspace = new TestWorkspace();
        var esdPath = workspace.CreateFile("install.esd", "test");
        var dism = new Mock<IDismService>();
        dism.Setup(item => item.GetWimInfoAsync(
                esdPath,
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WimInfo(esdPath, [new WimImageInfo(1, "Windows")]));
        var service = new WimImageIndexService(dism.Object);

        var indexes = await service.GetIndexesAsync(CreateCachedImage(esdPath, "install.esd"));

        indexes.Should().ContainSingle();
        dism.Verify(item => item.GetWimInfoAsync(
            esdPath,
            null,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetIndexes_Rejects_Iso_Without_Calling_Dism()
    {
        using var workspace = new TestWorkspace();
        var isoPath = workspace.CreateFile("install.iso", "test");
        var dism = new Mock<IDismService>(MockBehavior.Strict);
        var service = new WimImageIndexService(dism.Object);

        Func<Task> action = () => service.GetIndexesAsync(CreateCachedImage(isoPath, "install.iso"));

        await action.Should().ThrowAsync<NotSupportedException>()
            .WithMessage("*ISO*");
    }

    private static CachedImage CreateCachedImage(string path, string fileName)
        => new(
            path,
            fileName,
            new FileInfo(path).Length,
            new string('a', 64),
            ImageSourceKind.LocalFile,
            path,
            Deduplicated: false);
}
