using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class DeploymentPlanHasherTests
{
    private static DeploymentPlan SamplePlan() => new()
    {
        JobId = "job-hash",
        PlanId = "plan-hash",
        Mode = DeploymentPlanMode.Manual,
        DiskNumber = 0,
        WindowsPartitionNumber = 3,
        EspPartitionNumber = 1,
        WindowsCapacityGb = 63,
        Discriminator = "WINDOWS",
        InstallIndex = 2,
        BootMode = DeployBootMode.Uefi
    };

    [Fact]
    public void Compute_IsStable_And_ExcludesBindingFields()
    {
        var plan = SamplePlan();
        var hash = DeploymentPlanHasher.Compute(plan);

        hash.Should().HaveLength(64);
        hash.Should().Be(DeploymentPlanHasher.Compute(plan));
        DeploymentPlanHasher.Compute(plan with { PlanSha256 = new string('a', 64) }).Should().Be(hash);
        DeploymentPlanHasher.Compute(plan with { Progress = new DeploymentProgress("progress.json", ["stage"]) })
            .Should().Be(hash);
        DeploymentPlanHasher.Compute(plan with
        {
            Authorization = new DeploymentAuthorization(
                AuthorizationSource.ExpertFinal, DateTimeOffset.UtcNow, new string('b', 64), null, "nonce")
        }).Should().Be(hash);
        DeploymentPlanHasher.Compute(plan with
        {
            BcdApproval = new DeploymentBcdApproval("BCDSIG-v1.payload.signature")
        }).Should().Be(hash);
    }

    [Fact]
    public void Compute_Changes_When_Content_Changes()
    {
        var plan = SamplePlan();
        var hash = DeploymentPlanHasher.Compute(plan);

        DeploymentPlanHasher.Compute(plan with { DiskNumber = 1 }).Should().NotBe(hash);
        DeploymentPlanHasher.Compute(plan with { InstallIndex = 3 }).Should().NotBe(hash);
        DeploymentPlanHasher.Compute(plan with { EmitFirstBootEvidence = true }).Should().NotBe(hash);
        DeploymentPlanHasher.Compute(plan with { WindowsLabel = "OTHER" }).Should().NotBe(hash);
    }

    [Fact]
    public void WithComputedHash_FillsPlanSha256()
    {
        var plan = SamplePlan();
        var hashed = DeploymentPlanHasher.WithComputedHash(plan);

        hashed.PlanSha256.Should().Be(DeploymentPlanHasher.Compute(plan));
        DeploymentPlanHasher.Verify(hashed).Should().BeEmpty();
    }

    [Fact]
    public void Authorize_BindsAuthorization_ToContentHash()
    {
        var confirmedAt = new DateTimeOffset(2026, 12, 20, 5, 0, 0, TimeSpan.Zero);
        var plan = SamplePlan();
        var authorized = DeploymentPlanHasher.Authorize(plan, AuthorizationSource.NoviceStep3, confirmedAt);

        authorized.PlanSha256.Should().Be(DeploymentPlanHasher.Compute(plan));
        authorized.Authorization.Should().NotBeNull();
        authorized.Authorization!.Source.Should().Be(AuthorizationSource.NoviceStep3);
        authorized.Authorization.ConfirmedAtUtc.Should().Be(confirmedAt);
        authorized.Authorization.PlanSha256.Should().Be(authorized.PlanSha256);
        authorized.Authorization.SingleUseNonce.Should().HaveLength(32);
        DeploymentPlanHasher.Verify(authorized).Should().BeEmpty();
    }

    [Fact]
    public void Verify_Detects_Tampered_Content_After_Authorization()
    {
        var authorized = DeploymentPlanHasher.Authorize(
            SamplePlan(), AuthorizationSource.ExpertFinal, DateTimeOffset.UtcNow);

        var errors = DeploymentPlanHasher.Verify(authorized with { WindowsLabel = "HACKED" });

        errors.Should().Contain(error => error.Contains("计划哈希不匹配"));
        errors.Should().Contain(error => error.Contains("授权与计划哈希不匹配"));
    }

    [Fact]
    public void Verify_Passes_When_ContentUnchanged_AfterRoundTrip()
    {
        var authorized = DeploymentPlanHasher.Authorize(
            SamplePlan(), AuthorizationSource.ExpertFinal, DateTimeOffset.UtcNow);

        // 只改绑定字段（例如附带进度心跳位置）不影响内容哈希。
        var withProgress = authorized with { Progress = new DeploymentProgress("progress.json", ["deploy"]) };

        DeploymentPlanHasher.Verify(withProgress).Should().BeEmpty();
    }

    [Fact]
    public void Verify_Detects_Authorization_Without_PlanHash()
    {
        var template = SamplePlan();
        var computed = DeploymentPlanHasher.Compute(template);
        var plan = template with
        {
            Authorization = new DeploymentAuthorization(
                AuthorizationSource.ExpertFinal, DateTimeOffset.UtcNow, computed, null, "nonce")
        };

        DeploymentPlanHasher.Verify(plan)
            .Should().Contain(error => error.Contains("缺少 planSha256"));
    }

    [Fact]
    public void Validator_Rejects_Tampered_Plan()
    {
        var authorized = DeploymentPlanHasher.Authorize(
            SamplePlan(), AuthorizationSource.NoviceStep3, DateTimeOffset.UtcNow);

        DeploymentPlanValidator.Validate(authorized with { DiskNumber = 1 })
            .Should().Contain(error => error.Contains("哈希不匹配"));
    }
}
