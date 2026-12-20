using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class DeploymentJobCoordinatorTests
{
    [Fact]
    public void BeginStaged_Creates_Staged_Job_And_Advances_To_BootRegistered()
    {
        using var workspace = new TestWorkspace();
        var coordinator = new DeploymentJobCoordinator(Path.Combine(workspace.Root, "jobs"));

        var staged = coordinator.BeginStaged("job-1", @"C:\staging\deploy-plan.json");

        staged.State.Should().Be(DeploymentJobState.Staged);
        staged.PlanPath.Should().Be(@"C:\staging\deploy-plan.json");

        var advanced = coordinator.TryAdvance("job-1", DeploymentJobState.BootRegistered, out var error);

        error.Should().BeNull();
        advanced!.State.Should().Be(DeploymentJobState.BootRegistered);
        coordinator.TryLoad("job-1", out _)!.State.Should().Be(DeploymentJobState.BootRegistered);
    }

    [Fact]
    public void TryAdvance_Rejects_Illegal_Transition()
    {
        using var workspace = new TestWorkspace();
        var coordinator = new DeploymentJobCoordinator(Path.Combine(workspace.Root, "jobs"));
        coordinator.BeginStaged("job-2");

        var result = coordinator.TryAdvance("job-2", DeploymentJobState.Cleaned, out var error);

        result.Should().BeNull();
        error.Should().Contain("非法状态迁移");
    }

    [Fact]
    public void FindLatest_Returns_Most_Recently_Updated_Job()
    {
        using var workspace = new TestWorkspace();
        var coordinator = new DeploymentJobCoordinator(Path.Combine(workspace.Root, "jobs"));
        coordinator.BeginStaged("job-old");
        Thread.Sleep(30);
        coordinator.BeginStaged("job-new");

        var latest = coordinator.FindLatest(out var error);

        error.Should().BeNull();
        latest!.JobId.Should().Be("job-new");
    }

    [Fact]
    public void FindLatest_Returns_Null_When_No_Jobs()
    {
        using var workspace = new TestWorkspace();
        var coordinator = new DeploymentJobCoordinator(Path.Combine(workspace.Root, "jobs"));

        coordinator.FindLatest(out var error).Should().BeNull();
        error.Should().BeNull();
    }
}
