using DesktopOps.Infrastructure.Pe.Bcd;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Pe;

public sealed class BcdServiceTests
{
    private const string LoaderGuid = "{aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}";

    private const string PresentEnumOutput = """
        Windows 启动加载器
        --------------------
        标识符                  {aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}
        device                  ramdisk=[C:]\DesktopOpsPE\DesktopOps-PE-11PEX64.WIM,{ramdiskoptions}
        path                    \windows\system32\boot\winload.efi
        winpe                   Yes
        """;

    [Fact]
    public async Task EnumAllRawAsync_Runs_Enum_All()
    {
        ProcessRequest? captured = null;
        var runner = CreateRunner(request => captured = request, new ProcessResult(
            0, PresentEnumOutput, string.Empty, TimeSpan.FromMilliseconds(5)));
        var service = new BcdService(runner.Object, null, "bcdedit.exe");

        var text = await service.EnumAllRawAsync(CancellationToken.None);

        captured.Should().NotBeNull();
        captured!.FileName.Should().Be("bcdedit.exe");
        captured.Arguments.Should().Equal("/enum", "all");
        text.Should().Contain("DesktopOps-PE-11PEX64.WIM");
    }

    [Fact]
    public async Task EnumAllRawAsync_Throws_BcdException_On_Failure()
    {
        var runner = CreateRunner(
            _ => { },
            new ProcessResult(1, string.Empty, "拒绝访问", TimeSpan.FromMilliseconds(5)));
        var service = new BcdService(runner.Object, null, "bcdedit.exe");

        var action = () => service.EnumAllRawAsync(CancellationToken.None);

        var exception = await action.Should().ThrowAsync<BcdException>();
        exception.Which.ExitCode.Should().Be(1);
        exception.Which.StandardError.Should().Contain("拒绝访问");
    }

    [Fact]
    public async Task TryEnumObjectAsync_Returns_Null_On_Missing_Object()
    {
        var runner = CreateRunner(
            _ => { },
            new ProcessResult(0, "没有匹配的对象或存储为空。", string.Empty, TimeSpan.FromMilliseconds(5)));
        var service = new BcdService(runner.Object, null, "bcdedit.exe");

        var snapshot = await service.TryEnumObjectAsync("{ramdiskoptions}", CancellationToken.None);

        snapshot.Should().BeNull();
    }

    [Fact]
    public async Task TryEnumObjectAsync_Parses_Elements()
    {
        var runner = CreateRunner(
            _ => { },
            new ProcessResult(0, PresentEnumOutput, string.Empty, TimeSpan.FromMilliseconds(5)));
        var service = new BcdService(runner.Object, null, "bcdedit.exe");

        var snapshot = await service.TryEnumObjectAsync(LoaderGuid, CancellationToken.None);

        snapshot.Should().NotBeNull();
        snapshot!.GetValue("winpe").Should().Be("Yes");
        snapshot.GetValue("path").Should().Be(@"\windows\system32\boot\winload.efi");
    }

    [Fact]
    public async Task CreateObjectAsync_Sends_Create_Arguments()
    {
        ProcessRequest? captured = null;
        var runner = CreateRunner(
            request => captured = request,
            new ProcessResult(0, "已成功创建。", string.Empty, TimeSpan.FromMilliseconds(5)));
        var service = new BcdService(runner.Object, null, "bcdedit.exe");

        await service.CreateObjectAsync("{ramdiskoptions}", "DesktopOps PE RAM disk options", CancellationToken.None);

        captured!.Arguments.Should().Equal(
            "/create", "{ramdiskoptions}", "/d", "DesktopOps PE RAM disk options");
    }

    [Fact]
    public async Task CopyCurrentEntryAsync_Returns_Parsed_Guid()
    {
        ProcessRequest? captured = null;
        var runner = CreateRunner(
            request => captured = request,
            new ProcessResult(
                0,
                "已将条目复制到 {aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}。",
                string.Empty,
                TimeSpan.FromMilliseconds(5)));
        var service = new BcdService(runner.Object, null, "bcdedit.exe");

        var guid = await service.CopyCurrentEntryAsync("DesktopOps PE", CancellationToken.None);

        captured!.Arguments.Should().Equal("/copy", "{current}", "/d", "DesktopOps PE");
        guid.Should().Be(LoaderGuid);
    }

    [Fact]
    public async Task CopyCurrentEntryAsync_Throws_When_Guid_Missing()
    {
        var runner = CreateRunner(
            _ => { },
            new ProcessResult(0, "复制完成但没有标识符", string.Empty, TimeSpan.FromMilliseconds(5)));
        var service = new BcdService(runner.Object, null, "bcdedit.exe");

        var action = () => service.CopyCurrentEntryAsync("DesktopOps PE", CancellationToken.None);

        await action.Should().ThrowAsync<BcdException>();
    }

    [Fact]
    public async Task SetElementAsync_Sends_Set_Arguments()
    {
        ProcessRequest? captured = null;
        var runner = CreateRunner(
            request => captured = request,
            new ProcessResult(0, "操作成功完成。", string.Empty, TimeSpan.FromMilliseconds(5)));
        var service = new BcdService(runner.Object, null, "bcdedit.exe");

        await service.SetElementAsync(
            "{ramdiskoptions}", "ramdisksdipath", @"\DesktopOpsPE\BOOT.SDI", CancellationToken.None);

        captured!.Arguments.Should().Equal(
            "/set", "{ramdiskoptions}", "ramdisksdipath", @"\DesktopOpsPE\BOOT.SDI");
    }

    [Fact]
    public async Task SetElementAsync_Throws_On_Failure()
    {
        var runner = CreateRunner(
            _ => { },
            new ProcessResult(1, string.Empty, "元素不存在", TimeSpan.FromMilliseconds(5)));
        var service = new BcdService(runner.Object, null, "bcdedit.exe");

        var action = () => service.SetElementAsync("{bootmgr}", "bootsequence", LoaderGuid, CancellationToken.None);

        await action.Should().ThrowAsync<BcdException>();
    }

    [Fact]
    public async Task TryDeleteElementAsync_Returns_False_Without_Throwing()
    {
        ProcessRequest? captured = null;
        var runner = CreateRunner(
            request => captured = request,
            new ProcessResult(1, string.Empty, "元素不存在", TimeSpan.FromMilliseconds(5)));
        var service = new BcdService(runner.Object, null, "bcdedit.exe");

        var deleted = await service.TryDeleteElementAsync(LoaderGuid, "recoverysequence", CancellationToken.None);

        deleted.Should().BeFalse();
        captured!.Arguments.Should().Equal("/deletevalue", LoaderGuid, "recoverysequence");
    }

    [Fact]
    public async Task DeleteObjectAsync_Adds_Force_Flag()
    {
        ProcessRequest? captured = null;
        var runner = CreateRunner(
            request => captured = request,
            new ProcessResult(0, "操作成功完成。", string.Empty, TimeSpan.FromMilliseconds(5)));
        var service = new BcdService(runner.Object, null, "bcdedit.exe");

        await service.DeleteObjectAsync("{ramdiskoptions}", force: true, CancellationToken.None);

        captured!.Arguments.Should().Equal("/delete", "{ramdiskoptions}", "/f");
    }

    [Fact]
    public async Task SetBootSequenceAsync_Targets_BootManager()
    {
        ProcessRequest? captured = null;
        var runner = CreateRunner(
            request => captured = request,
            new ProcessResult(0, "操作成功完成。", string.Empty, TimeSpan.FromMilliseconds(5)));
        var service = new BcdService(runner.Object, null, "bcdedit.exe");

        await service.SetBootSequenceAsync(LoaderGuid, CancellationToken.None);

        captured!.Arguments.Should().Equal("/set", "{bootmgr}", "bootsequence", LoaderGuid);
    }

    private static Mock<IProcessRunner> CreateRunner(
        Action<ProcessRequest> capture,
        ProcessResult result)
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ProcessRequest, CancellationToken>((request, _) => capture(request))
            .ReturnsAsync(result);
        return runner;
    }
}
