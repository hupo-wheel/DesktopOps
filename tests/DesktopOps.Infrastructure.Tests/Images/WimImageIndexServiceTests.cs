using DesktopOps.Core.Images;
using DesktopOps.Infrastructure.Dism;
using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Processes;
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
    public async Task GetIndexes_Mounts_Iso_And_Dismounts_After_Dism()
    {
        using var workspace = new TestWorkspace();
        var isoPath = workspace.CreateFile("install.iso", "test");
        var mountedImagePath = workspace.CreateFile("sources/install.wim", "test");
        var requests = new List<ProcessRequest>();
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                return requests.Count == 1
                    ? new ProcessResult(0, "DESKTOPOPS_ISO=E\r\n", string.Empty, TimeSpan.FromSeconds(1))
                    : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
            });
        var isoMedia = new IsoMediaMounter(
            runner.Object,
            _ => mountedImagePath,
            readOsVersion: _ => null);
        var dism = new Mock<IDismService>(MockBehavior.Strict);
        dism.Setup(item => item.GetWimInfoAsync(
                mountedImagePath,
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WimInfo(mountedImagePath,
            [
                new WimImageInfo(1, "Windows 11 Pro", Description: "Pro", SizeBytes: 123)
            ]));
        var service = new WimImageIndexService(dism.Object, isoMedia: isoMedia);

        var indexes = await service.GetIndexesAsync(CreateCachedImage(isoPath, "install.iso"));

        indexes.Should().ContainSingle();
        indexes[0].Name.Should().Be("Windows 11 Pro");
        requests.Should().HaveCount(2);
        dism.Verify(item => item.GetWimInfoAsync(
            mountedImagePath,
            null,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetIndexes_Dismounts_Iso_When_Dism_Fails()
    {
        using var workspace = new TestWorkspace();
        var isoPath = workspace.CreateFile("install.iso", "test");
        var mountedImagePath = workspace.CreateFile("sources/install.wim", "test");
        var requests = new List<ProcessRequest>();
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                return requests.Count == 1
                    ? new ProcessResult(0, "DESKTOPOPS_ISO=E\r\n", string.Empty, TimeSpan.FromSeconds(1))
                    : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
            });
        var isoMedia = new IsoMediaMounter(
            runner.Object,
            _ => mountedImagePath,
            readOsVersion: _ => null);
        var dism = new Mock<IDismService>(MockBehavior.Strict);
        dism.Setup(item => item.GetWimInfoAsync(
                mountedImagePath,
                null,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DismException("DISM 失败", exitCode: 87));
        var service = new WimImageIndexService(dism.Object, isoMedia: isoMedia);

        Func<Task> action = () => service.GetIndexesAsync(CreateCachedImage(isoPath, "install.iso"));

        await action.Should().ThrowAsync<DismException>();
        requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task GetIndexes_Rejects_Iso_When_IsoMounter_Not_Configured()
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
