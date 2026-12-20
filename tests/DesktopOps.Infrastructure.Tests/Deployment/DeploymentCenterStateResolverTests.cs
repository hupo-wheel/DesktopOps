using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class DeploymentCenterStateResolverTests
{
    private static DeploymentJob Job(DeploymentJobState state) => new() { JobId = "deploy-1", State = state };

    [Fact]
    public void NoJob_NoBoot_NoResult_IsDraft()
        => DeploymentCenterStateResolver.Resolve(new DeploymentCenterFacts(null, false, false, false))
            .Should().Be(DeploymentCenterState.Draft);

    [Fact]
    public void StagedJob_IsPrepared()
        => DeploymentCenterStateResolver.Resolve(new DeploymentCenterFacts(Job(DeploymentJobState.Staged), false, false, false))
            .Should().Be(DeploymentCenterState.Prepared);

    [Fact]
    public void CarrierReadyJob_IsPrepared()
        => DeploymentCenterStateResolver.Resolve(new DeploymentCenterFacts(Job(DeploymentJobState.CarrierReady), false, false, false))
            .Should().Be(DeploymentCenterState.Prepared);

    [Fact]
    public void BootRegisteredJob_IsBootRegistered()
        => DeploymentCenterStateResolver.Resolve(new DeploymentCenterFacts(Job(DeploymentJobState.BootRegistered), false, false, false))
            .Should().Be(DeploymentCenterState.BootRegistered);

    [Fact]
    public void InstallingJob_IsBootRegistered()
        => DeploymentCenterStateResolver.Resolve(new DeploymentCenterFacts(Job(DeploymentJobState.Installing), false, false, false))
            .Should().Be(DeploymentCenterState.BootRegistered);

    [Fact]
    public void PendingBootSequence_WithoutJob_IsBootRegistered()
        => DeploymentCenterStateResolver.Resolve(new DeploymentCenterFacts(null, true, false, false))
            .Should().Be(DeploymentCenterState.BootRegistered);

    [Fact]
    public void StagedResult_Success_Overrides_BootRegisteredJob_ToCompleted()
        => DeploymentCenterStateResolver.Resolve(new DeploymentCenterFacts(Job(DeploymentJobState.BootRegistered), true, true, true))
            .Should().Be(DeploymentCenterState.Completed);

    [Fact]
    public void StagedResult_Failure_IsFailed()
        => DeploymentCenterStateResolver.Resolve(new DeploymentCenterFacts(Job(DeploymentJobState.BootRegistered), false, true, false))
            .Should().Be(DeploymentCenterState.Failed);

    [Fact]
    public void FailedJob_IsFailed()
        => DeploymentCenterStateResolver.Resolve(new DeploymentCenterFacts(Job(DeploymentJobState.Failed), false, false, false))
            .Should().Be(DeploymentCenterState.Failed);

    [Fact]
    public void SucceededOrCleanedJob_IsCompleted()
    {
        DeploymentCenterStateResolver.Resolve(new DeploymentCenterFacts(Job(DeploymentJobState.Succeeded), false, false, false))
            .Should().Be(DeploymentCenterState.Completed);
        DeploymentCenterStateResolver.Resolve(new DeploymentCenterFacts(Job(DeploymentJobState.Cleaned), false, false, false))
            .Should().Be(DeploymentCenterState.Completed);
    }
}
