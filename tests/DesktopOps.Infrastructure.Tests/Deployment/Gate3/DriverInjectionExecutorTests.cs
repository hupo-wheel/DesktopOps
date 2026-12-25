using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Deployment.Gate3;

public sealed class DriverInjectionExecutorTests
{
    private static StageExecutionOptions DryRunOptions() => new();

    private static StageExecutionOptions RealOptions() => new() { DryRun = false, AllowMutatingOperations = true };

    [Fact]
    public async Task Empty_Lists_Are_Skipped_Without_Process()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var request = new DriverInjectionRequest(@"W:\", [], []);

        var drivers = await DriverInjectionExecutor.RunDriversAsync(runner.Object, request, RealOptions());
        var packages = await DriverInjectionExecutor.RunPackagesAsync(runner.Object, request, RealOptions());

        drivers.Outcome.Should().Be(StageStepOutcome.Skipped);
        drivers.Message.Should().Contain("跳过-未提供驱动目录");
        packages.Outcome.Should().Be(StageStepOutcome.Skipped);
        packages.Message.Should().Contain("跳过-未提供补丁包");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Win7_Skip_Message_Guides_To_Tutorial_Steps()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var request = new DriverInjectionRequest(@"W:\", [], [], Win7Detected: true);

        var drivers = await DriverInjectionExecutor.RunDriversAsync(runner.Object, request, RealOptions());
        var packages = await DriverInjectionExecutor.RunPackagesAsync(runner.Object, request, RealOptions());

        drivers.Message.Should().Contain("Windows 7").And.Contain("USB 3.0").And.Contain("--driver-dirs");
        packages.Message.Should().Contain("KB2990941").And.Contain("KB3087873");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DryRun_Renders_AddDriver_Commands_Without_Process()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var request = new DriverInjectionRequest(@"W:\", [@"Z:\drivers\usb3", @"Z:\drivers\nvme"], []);

        var step = await DriverInjectionExecutor.RunDriversAsync(runner.Object, request, DryRunOptions());

        step.Outcome.Should().Be(StageStepOutcome.Planned);
        step.CommandLine.Should().Contain("/Add-Driver").And.Contain(@"/Driver:Z:\drivers\usb3")
            .And.Contain("/Recurse").And.Contain(@"/Image:W:\");
        step.Detail.Should().Contain(@"Z:\drivers\nvme");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Real_Drivers_Are_Injected_Sequentially()
    {
        var requests = new List<ProcessRequest>();
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                return new ProcessResult(0, "操作成功完成。", string.Empty, TimeSpan.Zero);
            });
        var root = Directory.CreateTempSubdirectory("dops-drv-").FullName;
        try
        {
            var usb = Path.Combine(root, "usb3");
            var ahci = Path.Combine(root, "ahci");
            Directory.CreateDirectory(usb);
            Directory.CreateDirectory(ahci);
            File.WriteAllText(Path.Combine(usb, "usb.inf"), "x");
            File.WriteAllText(Path.Combine(ahci, "ahci.inf"), "x");
            var step = await DriverInjectionExecutor.RunDriversAsync(
                runner.Object,
                new DriverInjectionRequest(@"W:\", [usb, ahci], []),
                RealOptions());

            step.Outcome.Should().Be(StageStepOutcome.Executed);
            step.Message.Should().Contain("2 项");
            requests.Should().HaveCount(2);
            requests.Select(request => request.FileName).Should().AllBe("dism.exe");
            requests[0].Arguments.Should().Contain("/Driver:" + usb);
            requests[1].Arguments.Should().Contain("/Driver:" + ahci);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Driver_Failure_Is_Failed_With_Directory_And_Output()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(1, "错误: 0x800f024b 该驱动程序包不受支持。", string.Empty, TimeSpan.Zero));

        var bad = Directory.CreateTempSubdirectory("dops-bad-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(bad, "bad.inf"), "x");
            var step = await DriverInjectionExecutor.RunDriversAsync(
                runner.Object,
                new DriverInjectionRequest(@"W:\", [bad], []),
                RealOptions());

            step.Outcome.Should().Be(StageStepOutcome.Failed);
            step.Message.Should().Contain("驱动目录 " + bad).And.Contain("0x800f024b");
        }
        finally
        {
            Directory.Delete(bad, recursive: true);
        }
    }

    [Fact]
    public async Task DryRun_Renders_AddPackage_Commands()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var request = new DriverInjectionRequest(
            @"W:\",
            [],
            [@"Z:\kb\windows6.1-kb2990941-v3-x64.msu", @"Z:\kb\windows6.1-kb3087873-v2-x64.msu"]);

        var step = await DriverInjectionExecutor.RunPackagesAsync(runner.Object, request, DryRunOptions());

        step.Outcome.Should().Be(StageStepOutcome.Planned);
        step.CommandLine.Should().Contain("/Add-Package").And.Contain("kb2990941").And.Contain("kb3087873")
            .And.Contain(@"/Image:W:\");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Package_Failure_Is_Failed_With_Package_Path()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(5, string.Empty, "The specified package is not applicable.", TimeSpan.Zero));

        var step = await DriverInjectionExecutor.RunPackagesAsync(
            runner.Object,
            new DriverInjectionRequest(@"W:\", [], [@"Z:\kb\bad.cab"]),
            RealOptions());

        step.Outcome.Should().Be(StageStepOutcome.Failed);
        step.Message.Should().Contain(@"补丁包 Z:\kb\bad.cab").And.Contain("not applicable");
    }
}
