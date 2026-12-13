using DesktopOps.Core.Deployment;
using DesktopOps.Core.Images;
using DesktopOps.Infrastructure.Dism;
using DesktopOps.Infrastructure.Imaging;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Imaging;

public sealed class ImageInspectorTests
{
    [Fact]
    public async Task Dism_Path_Is_Used_When_Elevated()
    {
        using var workspace = new TestWorkspace();
        SyntheticWim.Create(workspace);
        workspace.CreateDirectory("sources/sxs");
        var mounter = new FakeMounter(workspace.Root);
        var dism = new StubDism(() => Task.FromResult(new WimInfo(
            "wim",
            [
                new WimImageInfo(1, "Education"),
                new WimImageInfo(2, "Pro")
            ])));
        var inspector = new ImageInspector(dism, mounter);
        var isoPath = workspace.CreateFile("test.iso", "iso");

        var inspection = await inspector.InspectAsync(isoPath);

        inspection.InspectionSource.Should().Be("dism");
        inspection.Indexes.Should().HaveCount(2);
        inspection.Format.Should().Be(ImageFileFormat.Wim);
        inspection.HasSxs.Should().BeTrue();
        inspection.ImageFile.Should().EndWith("install.wim");
        inspection.Warnings.Should().BeEmpty();
        mounter.DismountCount.Should().Be(1);
    }

    [Fact]
    public async Task Dism_740_Falls_Back_To_Wim_Xml_And_Still_Dismounts()
    {
        using var workspace = new TestWorkspace();
        SyntheticWim.Create(workspace);
        var mounter = new FakeMounter(workspace.Root);
        var dism = new StubDism(
            () => Task.FromException<WimInfo>(new DismException("DISM 需要提升权限", exitCode: 740)));
        var inspector = new ImageInspector(dism, mounter);
        var isoPath = workspace.CreateFile("test.iso", "iso");

        var inspection = await inspector.InspectAsync(isoPath);

        inspection.InspectionSource.Should().Be("wim-xml-fallback");
        inspection.Indexes.Should().HaveCount(2);
        inspection.Indexes[0].Name.Should().Be("Windows 11 Education");
        inspection.Warnings.Should().ContainSingle().Which.Should().Contain("740");
        mounter.DismountCount.Should().Be(1);
    }

    [Fact]
    public async Task Non_Elevation_Dism_Error_Propagates_And_Still_Dismounts()
    {
        using var workspace = new TestWorkspace();
        SyntheticWim.Create(workspace);
        var mounter = new FakeMounter(workspace.Root);
        var dism = new StubDism(
            () => Task.FromException<WimInfo>(new DismException("映像损坏", exitCode: 87)));
        var inspector = new ImageInspector(dism, mounter);
        var isoPath = workspace.CreateFile("test.iso", "iso");

        var act = () => inspector.InspectAsync(isoPath);

        await act.Should().ThrowAsync<DismException>().Where(exception => exception.ExitCode == 87);
        mounter.DismountCount.Should().Be(1);
    }

    [Fact]
    public async Task Missing_Image_File_Throws_And_Still_Dismounts()
    {
        using var workspace = new TestWorkspace();
        var mounter = new FakeMounter(workspace.Root);
        var dism = new StubDism(() => throw new InvalidOperationException("不应被调用"));
        var inspector = new ImageInspector(dism, mounter);
        var isoPath = workspace.CreateFile("test.iso", "iso");

        var act = () => inspector.InspectAsync(isoPath);

        await act.Should().ThrowAsync<ImageAcquisitionException>().WithMessage("*install.wim*");
        mounter.DismountCount.Should().Be(1);
    }

    private sealed class FakeMounter(string driveRoot) : IIsoMounter
    {
        public int DismountCount { get; private set; }

        public Task<IsoMountSession> MountAsync(string isoPath, CancellationToken cancellationToken = default)
            => Task.FromResult(new IsoMountSession(isoPath, driveRoot, _ =>
            {
                DismountCount++;
                return Task.CompletedTask;
            }));
    }

    private sealed class StubDism(Func<Task<WimInfo>> getWimInfo) : IDismService
    {
        public Task<WimInfo> GetWimInfoAsync(
            string wimPath,
            int? imageIndex = null,
            CancellationToken cancellationToken = default)
            => getWimInfo();

        public Task<DismOperationResult> AddDriverAsync(
            string mountedImagePath,
            string driverPath,
            bool recurse,
            DismExecutionOptions options,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<DismOperationResult> AddPackageAsync(
            string mountedImagePath,
            string packagePath,
            DismExecutionOptions options,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<DismOperationResult> MountImageAsync(
            string wimPath,
            int imageIndex,
            string mountDirectory,
            DismExecutionOptions options,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<DismOperationResult> UnmountImageAsync(
            string mountDirectory,
            bool commit,
            DismExecutionOptions options,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}
