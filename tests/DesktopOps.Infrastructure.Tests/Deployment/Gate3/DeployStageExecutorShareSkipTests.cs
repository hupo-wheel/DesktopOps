using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Deployment.Gate3;

public sealed class DeployStageExecutorShareSkipTests
{
    private sealed class FakeProbe : IEnvironmentProbe
    {
        public Task<bool> IsWinPeAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<bool> IsElevatedAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<DeployBootMode?> GetFirmwareBootModeAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<DeployBootMode?>(DeployBootMode.Uefi);
    }

    [Fact]
    public async Task DryRun_With_Empty_Share_Skips_NetUse()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var request = new DeployStageRequest
        {
            MediaRoot = string.Empty,
            ShareUnc = string.Empty,
            ShareLetter = string.Empty,
            DiskNumber = 0,
            WindowsPartitionNumber = 3,
            EspPartitionNumber = 1,
            WindowsCapacityGb = 63,
            Discriminator = "WINDOWS",
            InstallIndex = 2,
            TemplatesRoot = FindTemplatesRoot()
        };

        var report = await new DeployStageExecutor(runner.Object, new FakeProbe())
            .RunAsync(request, new StageExecutionOptions());

        var shareStep = report.Steps.Single(step => step.StepId == "D02.share");
        shareStep.Outcome.Should().Be(StageStepOutcome.Skipped);
        shareStep.Message.Should().Contain("未配置共享");
        runner.VerifyNoOtherCalls();
    }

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
}
