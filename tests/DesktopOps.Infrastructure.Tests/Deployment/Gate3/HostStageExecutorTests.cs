using System.Globalization;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Deployment.Gate3;

public sealed class HostStageExecutorTests
{
    private static readonly DateTimeOffset Clock =
        DateTimeOffset.Parse("2026-12-09T10:00:00+08:00", CultureInfo.InvariantCulture);

    private static StageExecutionOptions DryRunOptions() => new();

    private static StageExecutionOptions RealOptions() => new() { DryRun = false, AllowMutatingOperations = true };

    private static HostStageExecutor CreateExecutor(Mock<IProcessRunner> runner)
        => new(runner.Object, () => Clock);

    [Fact]
    public async Task DryRun_Plans_Six_Steps_Without_Starting_Any_Process()
    {
        using var workspace = new TestWorkspace();
        var vmx = workspace.CreateFile("vm.vmx", "bios.bootOrder = \"hdd\"\n");
        var iso = workspace.CreateFile("install.iso", "iso");
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var report = await CreateExecutor(runner)
            .RunAsync(new HostStageRequest(vmx, iso, "pre-deploy-fixed"), DryRunOptions());

        report.Stage.Should().Be("host");
        report.DryRun.Should().BeTrue();
        report.Blocked.Should().BeFalse();
        report.ExitCode.Should().Be(0);
        report.Steps.Select(step => step.StepId).Should().Equal(
            "H01.snapshot", "H02.verify-snapshot", "H03.stop", "H04.mount-iso", "H05.boot-order", "H06.start");
        report.Steps.Should().OnlyContain(step => step.Outcome == StageStepOutcome.Planned);
        report.Steps.Single(step => step.StepId == "H01.snapshot").CommandLine
            .Should().Contain("snapshot").And.Contain("pre-deploy-fixed");
        report.Steps.Single(step => step.StepId == "H04.mount-iso").CommandLine
            .Should().Contain("writeVariable").And.Contain("CD/DVD 1").And.Contain(iso);
        report.Steps.Single(step => step.StepId == "H06.start").CommandLine
            .Should().Contain("start").And.EndWith("gui");
        File.ReadAllText(vmx).Should().Be("bios.bootOrder = \"hdd\"\n");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Real_Run_Executes_Sequence_And_Writes_Boot_Order()
    {
        using var workspace = new TestWorkspace();
        var vmx = workspace.CreateFile("vm.vmx", "memsize = \"4096\"\n");
        var iso = workspace.CreateFile("install.iso", "iso");
        var vmxFull = Path.GetFullPath(vmx);
        var results = new Queue<ProcessResult>();
        results.Enqueue(Result(0, "Total snapshots: 0"));
        results.Enqueue(Result(0));
        results.Enqueue(Result(0, "Total snapshots: 1\npre-deploy-fixed"));
        results.Enqueue(Result(0, "Total running VMs: 1\n\"" + vmxFull + "\""));
        results.Enqueue(Result(0));
        results.Enqueue(Result(0));
        results.Enqueue(Result(0, "Total running VMs: 0"));
        results.Enqueue(Result(0));
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => results.Dequeue());

        var report = await CreateExecutor(runner)
            .RunAsync(new HostStageRequest(vmx, iso, "pre-deploy-fixed"), RealOptions());

        report.Blocked.Should().BeFalse();
        report.ExitCode.Should().Be(0);
        report.Steps.Select(step => step.Outcome)
            .Should().OnlyContain(outcome => outcome == StageStepOutcome.Executed);
        var vmxText = File.ReadAllText(vmx);
        vmxText.Should().Contain("bios.bootOrder = \"cdrom,hdd\"");
        vmxText.Split('\n').Count(line => line.TrimStart().StartsWith("bios.bootOrder", StringComparison.Ordinal))
            .Should().Be(1);
        report.Steps.Single(step => step.StepId == "H05.boot-order").Message
            .Should().Contain("（原无）").And.Contain("cdrom,hdd");
        runner.Verify(
            item => item.RunAsync(
                It.Is<ProcessRequest>(request => request.FileName.EndsWith("vmrun.exe", StringComparison.OrdinalIgnoreCase)),
                It.IsAny<CancellationToken>()),
            Times.Exactly(8));
    }

    [Fact]
    public async Task Snapshot_Verification_Miss_Stops_Chain()
    {
        using var workspace = new TestWorkspace();
        var vmx = workspace.CreateFile("vm.vmx", "");
        var iso = workspace.CreateFile("install.iso", "iso");
        var results = new Queue<ProcessResult>();
        results.Enqueue(Result(0, "Total snapshots: 0"));
        results.Enqueue(Result(0));
        results.Enqueue(Result(0, "Total snapshots: 0"));
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => results.Dequeue());

        var report = await CreateExecutor(runner)
            .RunAsync(new HostStageRequest(vmx, iso, "pre-deploy-fixed"), RealOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(1);
        report.Steps.Should().HaveCount(2);
        report.Steps[^1].Outcome.Should().Be(StageStepOutcome.Failed);
        report.Steps[^1].Message.Should().Contain("未命中");
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task Real_Retry_Is_Idempotent_After_MidChain_Failure()
    {
        using var workspace = new TestWorkspace();
        var iso = Path.GetFullPath(workspace.CreateFile("install.iso", "iso"));
        var vmx = workspace.CreateFile(
            "vm.vmx",
            "sata0:0.deviceType = \"cdrom-image\"\n"
            + "sata0:0.fileName = \"" + iso + "\"\n"
            + "sata0:0.present = \"TRUE\"\n");
        var vmxFull = Path.GetFullPath(vmx);
        var results = new Queue<ProcessResult>();
        results.Enqueue(Result(0, "Total snapshots: 1\npre-deploy-fixed"));
        results.Enqueue(Result(0, "Total snapshots: 1\npre-deploy-fixed"));
        results.Enqueue(Result(0, "Total running VMs: 0"));
        results.Enqueue(Result(0, "Total running VMs: 0"));
        results.Enqueue(Result(0));
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => results.Dequeue());

        var report = await CreateExecutor(runner)
            .RunAsync(new HostStageRequest(vmx, iso, "pre-deploy-fixed"), RealOptions());

        report.Blocked.Should().BeFalse();
        report.ExitCode.Should().Be(0);
        report.Steps.Single(step => step.StepId == "H01.snapshot").Outcome.Should().Be(StageStepOutcome.Skipped);
        report.Steps.Single(step => step.StepId == "H01.snapshot").Message.Should().Contain("沿用");
        report.Steps.Single(step => step.StepId == "H03.stop").Outcome.Should().Be(StageStepOutcome.Skipped);
        report.Steps.Single(step => step.StepId == "H04.mount-iso").Outcome.Should().Be(StageStepOutcome.Skipped);
        report.Steps.Single(step => step.StepId == "H05.boot-order").Outcome.Should().Be(StageStepOutcome.Executed);
        report.Steps.Single(step => step.StepId == "H06.start").Outcome.Should().Be(StageStepOutcome.Executed);
        results.Should().BeEmpty();
        runner.Verify(
            item => item.RunAsync(
                It.Is<ProcessRequest>(request => request.FileName.EndsWith("vmrun.exe", StringComparison.OrdinalIgnoreCase)),
                It.IsAny<CancellationToken>()),
            Times.Exactly(5));
    }

    [Fact]
    public async Task Missing_Vmx_Is_FileNotFound()
    {
        using var workspace = new TestWorkspace();
        var iso = workspace.CreateFile("install.iso", "iso");
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var act = () => CreateExecutor(runner)
            .RunAsync(new HostStageRequest(Path.Combine(workspace.Root, "missing.vmx"), iso), DryRunOptions());

        await act.Should().ThrowAsync<FileNotFoundException>();
    }

    private static ProcessResult Result(int exitCode, string standardOutput = "")
        => new(exitCode, standardOutput, "", TimeSpan.Zero);
}
