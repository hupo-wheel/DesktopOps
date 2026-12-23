using System.Text;
using DesktopOps.Core.Images;
using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Imaging;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Imaging;

public sealed class IsoMounterTests
{
    [Fact]
    public async Task Mount_Uses_Encoded_PowerShell_And_Returns_Drive_Letter()
    {
        using var workspace = new TestWorkspace();
        var isoPath = workspace.CreateFile("image.iso", "iso");
        var scripts = new List<string>();
        var results = new Queue<ProcessResult>(new[]
        {
            new ProcessResult(0, "ISO_DRIVE=D", string.Empty, TimeSpan.FromMilliseconds(5)),
            new ProcessResult(0, "ISO_ATTACHED=False", string.Empty, TimeSpan.FromMilliseconds(5))
        });
        ProcessRequest? captured = null;
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ProcessRequest, CancellationToken>((request, _) =>
            {
                captured = request;
                scripts.Add(Decode(request));
            })
            .ReturnsAsync(() => results.Dequeue());
        var mounter = new PowerShellIsoMounter(runner.Object);

        var session = await mounter.MountAsync(isoPath);

        session.DriveLetter.Should().Be("D:");
        session.IsMounted.Should().BeTrue();
        captured.Should().NotBeNull();
        captured!.FileName.Should().Be("powershell.exe");
        captured.Arguments.Should().Contain("-EncodedCommand");
        scripts[0].Should().Contain("Mount-DiskImage").And.Contain("-StorageType ISO");

        await session.DismountAsync();
        session.IsMounted.Should().BeFalse();
        scripts[1].Should().Contain("Dismount-DiskImage");

        await session.DisposeAsync();
        runner.Verify(
            item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [Fact]
    public async Task Dismount_That_Leaves_Iso_Attached_Throws()
    {
        using var workspace = new TestWorkspace();
        var isoPath = workspace.CreateFile("image.iso", "iso");
        var results = new Queue<ProcessResult>(new[]
        {
            new ProcessResult(0, "ISO_DRIVE=E", string.Empty, TimeSpan.FromMilliseconds(5)),
            new ProcessResult(0, "ISO_ATTACHED=True", string.Empty, TimeSpan.FromMilliseconds(5))
        });
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => results.Dequeue());
        var mounter = new PowerShellIsoMounter(runner.Object);
        var session = await mounter.MountAsync(isoPath);

        var act = () => session.DismountAsync();

        await act.Should().ThrowAsync<ImageAcquisitionException>().WithMessage("*禁止残留*");
    }

    [Fact]
    public async Task Mount_Failure_Throws_ImageAcquisitionException()
    {
        using var workspace = new TestWorkspace();
        var isoPath = workspace.CreateFile("image.iso", "iso");
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(1, string.Empty, "access denied", TimeSpan.FromMilliseconds(5)));
        var mounter = new PowerShellIsoMounter(runner.Object);

        var act = () => mounter.MountAsync(isoPath);

        await act.Should().ThrowAsync<ImageAcquisitionException>().WithMessage("*access denied*");
    }

    [Fact]
    public async Task Mount_Corrupted_Image_Throws_Friendly_Message()
    {
        using var workspace = new TestWorkspace();
        var isoPath = workspace.CreateFile("image.iso", "iso");
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(
                1,
                string.Empty,
                "#< CLIXML\r\n<Objs><S S=\"Error\">The file or directory is corrupted and unreadable._x000D__x000A_</S></Objs>\r\n",
                TimeSpan.FromMilliseconds(5)));
        var mounter = new PowerShellIsoMounter(runner.Object);

        var act = () => mounter.MountAsync(isoPath);

        await act.Should().ThrowAsync<ImageAcquisitionException>()
            .WithMessage(IsoMountFailureText.UnusableImageMessage);
    }

    [Fact]
    public async Task Non_Iso_Extension_Is_Rejected()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("image.txt", "x");
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var mounter = new PowerShellIsoMounter(runner.Object);

        var act = () => mounter.MountAsync(path);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    private static string Decode(ProcessRequest request)
        => Encoding.Unicode.GetString(Convert.FromBase64String(request.Arguments[^1]));
}
