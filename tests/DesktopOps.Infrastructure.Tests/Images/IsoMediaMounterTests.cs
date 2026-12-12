using System.Text;
using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class IsoMediaMounterTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "desktopops-iso-" + Guid.NewGuid().ToString("N"));

    private readonly string _isoPath;

    public IsoMediaMounterTests()
    {
        Directory.CreateDirectory(_directory);
        _isoPath = Path.Combine(_directory, "win11.iso");
        File.WriteAllText(_isoPath, "stub");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static Mock<IProcessRunner> Runner()
        => new(MockBehavior.Strict);

    private static string DecodeScript(ProcessRequest request)
    {
        var arguments = request.Arguments.ToList();
        var index = arguments.IndexOf("-EncodedCommand");
        index.Should().BeGreaterThanOrEqualTo(0);
        return Encoding.Unicode.GetString(Convert.FromBase64String(arguments[index + 1]));
    }

    [Fact]
    public async Task Mount_And_Locate_Returns_Drive_And_Image()
    {
        ProcessRequest? captured = null;
        var runner = Runner();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ProcessRequest, CancellationToken>((request, _) => captured = request)
            .ReturnsAsync(new ProcessResult(0, "DESKTOPOPS_ISO=E\r\n", string.Empty, TimeSpan.FromSeconds(1)));

        var mounter = new IsoMediaMounter(runner.Object, root =>
        {
            root.Should().Be(@"E:\");
            return @"E:\sources\install.wim";
        }, readOsVersion: _ => null);

        var result = await mounter.MountAndLocateAsync(_isoPath);

        result.IsoPath.Should().Be(_isoPath);
        result.DriveRoot.Should().Be(@"E:\");
        result.InstallImagePath.Should().Be(@"E:\sources\install.wim");
        captured.Should().NotBeNull();
        captured!.FileName.Should().Be("powershell.exe");
        DecodeScript(captured).Should().Contain(_isoPath).And.Contain("Mount-DiskImage");
    }

    [Fact]
    public async Task Mount_Output_Without_Marker_Throws()
    {
        var runner = Runner();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "something else\r\n", string.Empty, TimeSpan.FromSeconds(1)));

        var act = () => new IsoMediaMounter(runner.Object, _ => @"E:\sources\install.wim")
            .MountAndLocateAsync(_isoPath);

        await act.Should().ThrowAsync<IsoMediaException>().WithMessage("*无法解析卷盘符*");
    }

    [Fact]
    public async Task Mount_Timeout_Throws()
    {
        var runner = Runner();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(
                0,
                string.Empty,
                string.Empty,
                TimeSpan.FromMinutes(2),
                TimedOut: true));

        var act = () => new IsoMediaMounter(runner.Object, _ => null).MountAndLocateAsync(_isoPath);

        await act.Should().ThrowAsync<IsoMediaException>().WithMessage("*挂载超时*");
    }

    [Fact]
    public async Task Mount_NonZero_Exit_Throws_With_Stderr()
    {
        var runner = Runner();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(5, string.Empty, "access denied", TimeSpan.FromSeconds(1)));

        var act = () => new IsoMediaMounter(runner.Object, _ => null).MountAndLocateAsync(_isoPath);

        await act.Should().ThrowAsync<IsoMediaException>()
            .WithMessage("*退出码 5*access denied*");
    }

    [Fact]
    public async Task Locate_Failure_Dismounts_Before_Throwing()
    {
        var requests = new List<ProcessRequest>();
        var runner = Runner();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                return requests.Count == 1
                    ? new ProcessResult(0, "DESKTOPOPS_ISO=F\r\n", string.Empty, TimeSpan.FromSeconds(1))
                    : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
            });

        var act = () => new IsoMediaMounter(runner.Object, _ => null, _ => null, _ => null, _ => null, _ => null)
            .MountAndLocateAsync(_isoPath);

        await act.Should().ThrowAsync<IsoMediaException>().WithMessage("*没有找到*");
        requests.Should().HaveCount(2);
        DecodeScript(requests[0]).Should().Contain("Mount-DiskImage");
        DecodeScript(requests[1]).Should().Contain("Dismount-DiskImage");
    }

    [Fact]
    public async Task Locate_Failure_On_Linux_Iso_Reports_Distribution()
    {
        var requests = new List<ProcessRequest>();
        var runner = Runner();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                return requests.Count == 1
                    ? new ProcessResult(0, "DESKTOPOPS_ISO=F\r\n", string.Empty, TimeSpan.FromSeconds(1))
                    : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
            });

        var act = () => new IsoMediaMounter(runner.Object, _ => null, _ => "Ubuntu 24.04.1 LTS", _ => null)
            .MountAndLocateAsync(_isoPath);

        await act.Should().ThrowAsync<IsoMediaException>()
            .WithMessage("*Linux*Ubuntu 24.04.1 LTS*不支持*");
        requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task Locate_Failure_On_OpenEuler_Iso_Reports_Distribution()
    {
        var requests = new List<ProcessRequest>();
        var runner = Runner();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                return requests.Count == 1
                    ? new ProcessResult(0, "DESKTOPOPS_ISO=F\r\n", string.Empty, TimeSpan.FromSeconds(1))
                    : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
            });

        var act = () => new IsoMediaMounter(
            runner.Object,
            _ => null,
            _ => "Linux（isolinux 引导）",
            describeEulerImage: _ => "openEuler 24.03-LTS-SP4（Server，x86_64）")
            .MountAndLocateAsync(_isoPath);

        await act.Should().ThrowAsync<IsoMediaException>()
            .WithMessage("*华为欧拉*openEuler 24.03-LTS-SP4（Server，x86_64）*不支持*");
        requests.Should().HaveCount(2);
        DecodeScript(requests[1]).Should().Contain("Dismount-DiskImage");
    }

    [Fact]
    public async Task Locate_Failure_On_Deepin_Iso_Reports_Distribution()
    {
        var requests = new List<ProcessRequest>();
        var runner = Runner();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                return requests.Count == 1
                    ? new ProcessResult(0, "DESKTOPOPS_ISO=F\r\n", string.Empty, TimeSpan.FromSeconds(1))
                    : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
            });

        var act = () => new IsoMediaMounter(
            runner.Object,
            _ => null,
            _ => "Linux（isolinux 引导）",
            describeDeepinImage: _ => "Deepin \"Apricot\"（amd64，2024-06-20 快照）")
            .MountAndLocateAsync(_isoPath);

        await act.Should().ThrowAsync<IsoMediaException>()
            .WithMessage("*深度操作系统*Deepin \"Apricot\"（amd64，2024-06-20 快照）*不支持*");
        requests.Should().HaveCount(2);
        DecodeScript(requests[1]).Should().Contain("Dismount-DiskImage");
    }

    [Fact]
    public async Task Locate_Failure_On_TencentOs_Iso_Reports_Distribution()
    {
        var requests = new List<ProcessRequest>();
        var runner = Runner();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                return requests.Count == 1
                    ? new ProcessResult(0, "DESKTOPOPS_ISO=F\r\n", string.Empty, TimeSpan.FromSeconds(1))
                    : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
            });

        var act = () => new IsoMediaMounter(
            runner.Object,
            _ => null,
            _ => "TencentOS-Server-3-3-x86_64",
            describeTencentOsImage: _ => "TencentOS Server 3.3（x86_64）")
            .MountAndLocateAsync(_isoPath);

        await act.Should().ThrowAsync<IsoMediaException>()
            .WithMessage("*腾讯 TencentOS*TencentOS Server 3.3（x86_64）*不支持*");
        requests.Should().HaveCount(2);
        DecodeScript(requests[1]).Should().Contain("Dismount-DiskImage");
    }

    [Fact]
    public async Task Locate_Failure_On_Pe_Iso_Asks_To_Reselect()
    {
        var requests = new List<ProcessRequest>();
        var runner = Runner();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                return requests.Count == 1
                    ? new ProcessResult(0, "DESKTOPOPS_ISO=F\r\n", string.Empty, TimeSpan.FromSeconds(1))
                    : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
            });

        var act = () => new IsoMediaMounter(runner.Object, _ => null, _ => null, _ => "EasyU 优启通", _ => null, _ => null)
            .MountAndLocateAsync(_isoPath);

        await act.Should().ThrowAsync<IsoMediaException>()
            .WithMessage("*PE 镜像*EasyU*请重新选择*");
        requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task Locate_Failure_On_Xp_Layout_Throws_Cannot_Install()
    {
        var requests = new List<ProcessRequest>();
        var runner = Runner();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                return requests.Count == 1
                    ? new ProcessResult(0, "DESKTOPOPS_ISO=F\r\n", string.Empty, TimeSpan.FromSeconds(1))
                    : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
            });

        var act = () => new IsoMediaMounter(
            runner.Object,
            _ => null,
            _ => null,
            _ => null,
            _ => "Windows 2000 / XP / Server 2003 旧版安装介质（I386 布局）",
            _ => null).MountAndLocateAsync(_isoPath);

        await act.Should().ThrowAsync<IsoMediaException>()
            .WithMessage("*Windows XP*不能安装*");
        requests.Should().HaveCount(2);
        DecodeScript(requests[1]).Should().Contain("Dismount-DiskImage");
    }

    [Fact]
    public async Task Locate_Succeeds_On_Windows7_Returns_Cpu_Warning()
    {
        var runner = Runner();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "DESKTOPOPS_ISO=F\r\n", string.Empty, TimeSpan.FromSeconds(1)));

        var mounter = new IsoMediaMounter(
            runner.Object,
            _ => @"F:\sources\install.wim",
            _ => null,
            _ => null,
            _ => null,
            _ => new ImageOsInfo(6, 1, 7601, "Windows 7 Professional"));

        var result = await mounter.MountAndLocateAsync(_isoPath);

        result.OsWarning.Should().NotBeNull();
        result.OsWarning.Should().Contain("Windows 7")
            .And.Contain("锐龙")
            .And.Contain("酷睿 8 代");
    }

    [Fact]
    public async Task Locate_Succeeds_On_Xp_Image_Throws_Cannot_Install_And_Dismounts()
    {
        var requests = new List<ProcessRequest>();
        var runner = Runner();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                return requests.Count == 1
                    ? new ProcessResult(0, "DESKTOPOPS_ISO=F\r\n", string.Empty, TimeSpan.FromSeconds(1))
                    : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
            });

        var mounter = new IsoMediaMounter(
            runner.Object,
            _ => @"F:\sources\install.wim",
            _ => null,
            _ => null,
            _ => null,
            _ => new ImageOsInfo(5, 1, 2600, "Windows XP Professional"));

        var act = () => mounter.MountAndLocateAsync(_isoPath);

        await act.Should().ThrowAsync<IsoMediaException>()
            .WithMessage("*Windows XP*不能安装*");
        requests.Should().HaveCount(2);
        DecodeScript(requests[1]).Should().Contain("Dismount-DiskImage");
    }

    [Fact]
    public async Task Locate_Succeeds_On_Windows11_Returns_No_Warning()
    {
        var runner = Runner();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "DESKTOPOPS_ISO=F\r\n", string.Empty, TimeSpan.FromSeconds(1)));

        var mounter = new IsoMediaMounter(
            runner.Object,
            _ => @"F:\sources\install.wim",
            _ => null,
            _ => null,
            _ => null,
            _ => new ImageOsInfo(10, 0, 22631, "Windows 11 Pro"));

        var result = await mounter.MountAndLocateAsync(_isoPath);

        result.OsWarning.Should().BeNull();
    }

    [Fact]
    public async Task Dismount_NonZero_Exit_Throws()
    {
        var runner = Runner();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(2, string.Empty, "busy", TimeSpan.FromSeconds(1)));

        var act = () => new IsoMediaMounter(runner.Object).DismountAsync(_isoPath);

        await act.Should().ThrowAsync<IsoMediaException>().WithMessage("*卸载失败*退出码 2*busy*");
    }

    [Fact]
    public async Task Missing_Iso_File_Throws_Without_Running_Process()
    {
        var act = () => new IsoMediaMounter(Runner().Object)
            .MountAndLocateAsync(Path.Combine(_directory, "missing.iso"));

        await act.Should().ThrowAsync<IsoMediaException>().WithMessage("*不存在*");
    }

    [Fact]
    public void Scripts_Quote_Single_Quotes_In_Path()
    {
        var script = IsoMountScripts.Mount(@"C:\Users\O'Brien\a.iso");

        script.Should().Contain(@"'C:\Users\O''Brien\a.iso'");
    }
}
