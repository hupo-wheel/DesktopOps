using System.Text;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class LocalDiskProbeTests
{
    private const string MinimalJson = """{"firmwareType":"UEFI","disks":[{"Number":0,"PartitionStyle":"GPT"}]}""";

    private static Mock<IProcessRunner> Runner(string stdout, ProcessResult? result = null)
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result ?? new ProcessResult(0, stdout, string.Empty, TimeSpan.FromSeconds(1)));
        return runner;
    }

    [Fact]
    public async Task Runs_PowerShell_With_Encoded_Layout_And_Parses_Snapshot()
    {
        ProcessRequest? captured = null;
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ProcessRequest, CancellationToken>((request, _) => captured = request)
            .ReturnsAsync(new ProcessResult(0, MinimalJson, string.Empty, TimeSpan.FromSeconds(1)));

        var snapshot = await new LocalDiskProbe(runner.Object).RunAsync();

        snapshot.FirmwareType.Should().Be("UEFI");
        snapshot.Disks.Should().ContainSingle();

        captured.Should().NotBeNull();
        captured!.FileName.Should().Be("powershell.exe");
        var arguments = captured.Arguments.ToList();
        arguments.Should().Contain("-NoProfile").And.Contain("-NonInteractive");
        var index = arguments.IndexOf("-EncodedCommand");
        index.Should().BeGreaterThanOrEqualTo(0);
        var script = Encoding.Unicode.GetString(Convert.FromBase64String(arguments[index + 1]));
        script.Should().Contain(EspProbeScripts.Layout);
        // Layout 输出原始对象，本机路径必须自行序列化为 JSON，否则会得到控制台格式化文本。
        script.Should().Contain("ConvertTo-Json -Depth 8 -Compress");
    }

    [Fact]
    public async Task Noisy_Output_Is_Tolerated()
    {
        var noisy = "WARNING: something happened\r\n" + MinimalJson + "\r\nDONE\r\n";

        var snapshot = await new LocalDiskProbe(Runner(noisy).Object).RunAsync();

        snapshot.FirmwareType.Should().Be("UEFI");
    }

    [Fact]
    public async Task TimedOut_Throws_EspProbeException()
    {
        var runner = Runner(
            string.Empty,
            new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromMinutes(2), TimedOut: true));

        var act = () => new LocalDiskProbe(runner.Object).RunAsync();

        await act.Should().ThrowAsync<EspProbeException>().WithMessage("*超时*");
    }

    [Fact]
    public async Task NonZero_Exit_Throws_With_Exit_Code_And_Stderr()
    {
        var runner = Runner(
            string.Empty,
            new ProcessResult(3, string.Empty, "access denied", TimeSpan.FromSeconds(1)));

        var act = () => new LocalDiskProbe(runner.Object).RunAsync();

        await act.Should().ThrowAsync<EspProbeException>()
            .WithMessage("*退出码 3*access denied*");
    }

    [Fact]
    public async Task Output_Without_Json_Throws_EspProbeException()
    {
        var act = () => new LocalDiskProbe(Runner("no json here").Object).RunAsync();

        await act.Should().ThrowAsync<EspProbeException>().WithMessage("*未找到 JSON*");
    }
}
