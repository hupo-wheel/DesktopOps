using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Security;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Deployment;

[Collection("StageExecutorSerial")]
public sealed class PostDeployExecutorTests
{
    private const string ExpectedToken = "DEPLOY-R-0-3-WINDOWS-63";

    private sealed class FakeProbe : IEnvironmentProbe
    {
        public Task<bool> IsWinPeAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<bool> IsElevatedAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<DeployBootMode?> GetFirmwareBootModeAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<DeployBootMode?>(DeployBootMode.Uefi);
    }

    private static StageExecutionOptions DryRunOptions() => new();

    private static StageExecutionOptions RealOptions() => new() { DryRun = false, AllowMutatingOperations = true };

    private static readonly Lazy<BcdApprovalTestKey> SharedBcdKey = new(() => new BcdApprovalTestKey());

    private static readonly Lazy<string> TrustRoot = new(() =>
    {
        var root = Path.Combine(Path.GetTempPath(), "DesktopOps.Tests", "postdeploy-trust-" + Guid.NewGuid().ToString("N"));
        SharedBcdKey.Value.WriteTrustFile(root);
        return root;
    });

    private static DeployStageRequest Request(string templatesRoot, string mediaRoot, string? unattendPath = null)
    {
        var context = new BcdApprovalContext(
            new string('b', 64),
            "postdeploy-test-job",
            0,
            3,
            1,
            BcdBootMode.Uefi);
        var ledgerDirectory = Path.Combine(Path.GetTempPath(), "DesktopOps.Tests", "ledgers");
        Directory.CreateDirectory(ledgerDirectory);
        return new DeployStageRequest
        {
            MediaRoot = mediaRoot,
            DiskNumber = 0,
            WindowsPartitionNumber = 3,
            EspPartitionNumber = 1,
            WindowsCapacityGb = 63,
            Discriminator = "WINDOWS",
            InstallIndex = 2,
            ConfirmToken = ExpectedToken,
            BcdToken = SharedBcdKey.Value.Sign(context, DateTimeOffset.Now),
            BcdApprovalContext = context,
            BcdTrustPublicKeyPath = BcdTrustAnchorStore.GetStagedTrustPath(TrustRoot.Value),
            BcdConsumptionLedgerPathOverride = Path.Combine(ledgerDirectory, Guid.NewGuid().ToString("N") + ".json"),
            TemplatesRoot = templatesRoot,
            UnattendPathOverride = unattendPath
        };
    }

    private static DeployStageExecutor CreateExecutor(Mock<IProcessRunner> runner)
        => new(runner.Object, new FakeProbe(), () => DateTimeOffset.Now, _ => false);

    private static string FindTemplatesRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "templates", "diskpart");
            if (File.Exists(Path.Combine(candidate, "assign-letters.tpl")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 templates/diskpart。");
    }

    [Fact]
    public async Task DryRun_With_Payload_Previews_PostDeploy_Task_And_Install()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateFile(@"media\sources\install.wim", "wim");
        workspace.CreateFile(@"media\DesktopOpsApp\DesktopOps.App.exe", "exe");
        workspace.CreateFile(@"media\DesktopOpsPostDeploy\post-deploy.json", "{\"selectedIds\":[]}");
        var mediaRoot = Path.Combine(workspace.Root, "media");
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var report = await CreateExecutor(runner)
            .RunAsync(Request(FindTemplatesRoot(), mediaRoot), DryRunOptions());

        report.Blocked.Should().BeFalse();
        var d12 = report.Steps.Single(step => step.StepId == "D12.unattend");
        d12.Outcome.Should().Be(StageStepOutcome.Planned);
        d12.Detail.Should().Contain(PostDeployConstants.LaunchTaskName);
        d12.Message.Should().Contain("dry-run");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DryRun_Without_Payload_Keeps_D12_Without_PostDeploy()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateFile(@"media\sources\install.wim", "wim");
        var mediaRoot = Path.Combine(workspace.Root, "media");
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var report = await CreateExecutor(runner)
            .RunAsync(Request(FindTemplatesRoot(), mediaRoot), DryRunOptions());

        var d12 = report.Steps.Single(step => step.StepId == "D12.unattend");
        d12.Detail.Should().NotContain(PostDeployConstants.LaunchTaskName);
        d12.Message.Should().BeNull();
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Real_Run_With_Incomplete_Payload_Fails_D12_And_Stops()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateFile(@"media\sources\install.wim", "wim");
        workspace.CreateDirectory(@"media\sources\sxs");
        workspace.CreateFile(@"media\DesktopOpsApp\DesktopOps.App.exe", "exe");
        var mediaRoot = Path.Combine(workspace.Root, "media");
        var unattendPath = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                if (request.FileName == "net.exe" && request.Arguments.Count == 2)
                {
                    return new ProcessResult(2, string.Empty, "not found", TimeSpan.Zero);
                }

                return new ProcessResult(
                    0,
                    request.FileName == "diskpart.exe"
                        ? "磁盘 0 现在是所选磁盘。\n分区 3 现在是所选分区。\n分区 1 现在是所选分区。\n"
                        : string.Empty,
                    string.Empty,
                    TimeSpan.Zero);
            });

        var report = await CreateExecutor(runner)
            .RunAsync(Request(FindTemplatesRoot(), mediaRoot, unattendPath), RealOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(StageExitCodes.Failure);
        report.Steps[^1].StepId.Should().Be("D12.unattend");
        report.Steps[^1].Outcome.Should().Be(StageStepOutcome.Failed);
        report.Steps[^1].Message.Should().Contain("快照");
        File.Exists(unattendPath).Should().BeFalse();
    }
}
