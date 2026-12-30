using DesktopOps.Infrastructure.Imaging;
using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Imaging;

public sealed class IsoAwareAppxImageProbeTests
{
    [Fact]
    public async Task Probe_Direct_Wim_Delegates_Without_Mounting()
    {
        using var workspace = new TestWorkspace();
        var wimPath = workspace.CreateFile("install.wim", "test");
        var inner = new Mock<IAppxImageProbe>(MockBehavior.Strict);
        var expected = AppxProbeResult.Failed("inner-result");
        inner.Setup(item => item.ProbeAsync(wimPath, 2, "sha", It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var isoMedia = new IsoMediaMounter(runner.Object, readOsVersion: _ => null);
        var probe = new IsoAwareAppxImageProbe(inner.Object, isoMedia);

        var result = await probe.ProbeAsync(wimPath, 2, "sha");

        result.Should().BeSameAs(expected);
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Probe_Iso_Mounts_Delegates_And_Dismounts()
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
        var inner = new Mock<IAppxImageProbe>(MockBehavior.Strict);
        var expected = AppxProbeResult.Failed("inner-result");
        inner.Setup(item => item.ProbeAsync(mountedImagePath, 3, "sha", It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);
        var probe = new IsoAwareAppxImageProbe(inner.Object, isoMedia);

        var result = await probe.ProbeAsync(isoPath, 3, "sha");

        result.Should().BeSameAs(expected);
        requests.Should().HaveCount(2);
        inner.Verify(item => item.ProbeAsync(
            mountedImagePath,
            3,
            "sha",
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Probe_Iso_Returns_Failed_When_Mount_Fails()
    {
        using var workspace = new TestWorkspace();
        var isoPath = workspace.CreateFile("install.iso", "test");
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(5, string.Empty, "access denied", TimeSpan.FromSeconds(1)));
        var isoMedia = new IsoMediaMounter(runner.Object, _ => @"E:\sources\install.wim", readOsVersion: _ => null);
        var inner = new Mock<IAppxImageProbe>(MockBehavior.Strict);
        var probe = new IsoAwareAppxImageProbe(inner.Object, isoMedia);

        var result = await probe.ProbeAsync(isoPath, 1, "sha");

        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Contain("ISO 挂载失败");
        inner.VerifyNoOtherCalls();
    }
}
