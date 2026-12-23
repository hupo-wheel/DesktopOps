using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class DeploymentPreflightEvaluatorTests
{
    private static DeploymentPreflightFacts ReadyFacts() => new()
    {
        IsElevated = true,
        OsBuildNumber = 26100,
        ImageAcquired = true,
        ImageSha256Valid = true,
        TargetReady = true,
        TargetMessage = "磁盘 0 / 分区 3",
        CarrierPathProvided = true,
        CarrierPathExists = true,
        StagingDirectoryProvided = true,
        StagingOnSystemDrive = true,
        StagingFreeBytes = 20L * 1024 * 1024 * 1024,
        RequiredStagingBytes = 8L * 1024 * 1024 * 1024
    };

    private static PreflightCheck Check(IReadOnlyList<PreflightCheck> checks, string id)
        => checks.Single(item => item.Id == id);

    [Fact]
    public void AllReady_AllPass()
    {
        var checks = DeploymentPreflightEvaluator.Evaluate(ReadyFacts());

        checks.Should().OnlyContain(item => item.Severity == PreflightSeverity.Pass);
        checks.Select(item => item.Id).Should().Equal(
            "admin", "os", "image", "target", "drivers", "carrier", "staging", "boot", "residual");
    }

    [Fact]
    public void VirtualMachine_Skips_Driver_Checks()
    {
        var check = Check(
            DeploymentPreflightEvaluator.Evaluate(ReadyFacts() with
            {
                IsVirtualMachine = true,
                VirtualMachinePlatform = "VMware",
                StorageDriverRequired = true,
                StorageDriverAvailable = false
            }),
            "drivers");

        check.Severity.Should().Be(PreflightSeverity.Pass);
        check.Message.Should().Contain("虚拟机");
    }

    [Fact]
    public void Missing_StorageDriver_Blocks()
    {
        var check = Check(
            DeploymentPreflightEvaluator.Evaluate(ReadyFacts() with
            {
                StorageDriverRequired = true,
                StorageDriverAvailable = false,
                StorageControllerName = "Intel VMD"
            }),
            "drivers");

        check.Severity.Should().Be(PreflightSeverity.Fail);
        check.FixHint.Should().Contain("VMD");
    }

    [Fact]
    public void NotElevated_Blocks()
    {
        var check = Check(DeploymentPreflightEvaluator.Evaluate(ReadyFacts() with { IsElevated = false }), "admin");

        check.Severity.Should().Be(PreflightSeverity.Fail);
        check.FixHint.Should().Contain("管理员");
    }

    [Fact]
    public void OldOsBuild_Blocks()
    {
        var check = Check(DeploymentPreflightEvaluator.Evaluate(ReadyFacts() with { OsBuildNumber = 10240 }), "os");

        check.Severity.Should().Be(PreflightSeverity.Fail);
    }

    [Fact]
    public void UnknownOsBuild_Warns()
    {
        var check = Check(DeploymentPreflightEvaluator.Evaluate(ReadyFacts() with { OsBuildNumber = 0 }), "os");

        check.Severity.Should().Be(PreflightSeverity.Warning);
    }

    [Fact]
    public void MissingImage_Blocks_WithWizardHint()
    {
        var check = Check(DeploymentPreflightEvaluator.Evaluate(ReadyFacts() with { ImageAcquired = false }), "image");

        check.Severity.Should().Be(PreflightSeverity.Fail);
        check.FixHint.Should().Contain("选系统");
    }

    [Fact]
    public void InvalidImageSha_Blocks()
    {
        var check = Check(DeploymentPreflightEvaluator.Evaluate(ReadyFacts() with { ImageSha256Valid = false }), "image");

        check.Severity.Should().Be(PreflightSeverity.Fail);
    }

    [Fact]
    public void TargetNotReady_Blocks_WithReason()
    {
        var check = Check(
            DeploymentPreflightEvaluator.Evaluate(ReadyFacts() with { TargetReady = false, TargetMessage = "尚未探测" }),
            "target");

        check.Severity.Should().Be(PreflightSeverity.Fail);
        check.Message.Should().Be("尚未探测");
        check.FixHint.Should().Contain("装到哪");
    }

    [Fact]
    public void CarrierMissingOrNotFound_Blocks()
    {
        var missing = Check(
            DeploymentPreflightEvaluator.Evaluate(ReadyFacts() with { CarrierPathProvided = false }),
            "carrier");
        missing.Severity.Should().Be(PreflightSeverity.Fail);

        var notFound = Check(
            DeploymentPreflightEvaluator.Evaluate(ReadyFacts() with { CarrierPathExists = false }),
            "carrier");
        notFound.Severity.Should().Be(PreflightSeverity.Fail);
        notFound.Message.Should().Contain("找不到");
    }

    [Fact]
    public void Staging_NotOnSystemDrive_Blocks()
    {
        var check = Check(
            DeploymentPreflightEvaluator.Evaluate(ReadyFacts() with { StagingOnSystemDrive = false }),
            "staging");

        check.Severity.Should().Be(PreflightSeverity.Fail);
        check.FixHint.Should().Contain("系统盘");
    }

    [Fact]
    public void Staging_InsufficientSpace_Blocks_WithGbNumbers()
    {
        var check = Check(
            DeploymentPreflightEvaluator.Evaluate(ReadyFacts() with
            {
                StagingFreeBytes = 2L * 1024 * 1024 * 1024,
                RequiredStagingBytes = 8L * 1024 * 1024 * 1024
            }),
            "staging");

        check.Severity.Should().Be(PreflightSeverity.Fail);
        check.Message.Should().Contain("2.0 GB").And.Contain("8.0 GB");
    }

    [Fact]
    public void BootConflict_Fails_PendingBootSequence_Warns()
    {
        var conflict = Check(DeploymentPreflightEvaluator.Evaluate(ReadyFacts() with { BootConflict = true }), "boot");
        conflict.Severity.Should().Be(PreflightSeverity.Fail);

        var pending = Check(DeploymentPreflightEvaluator.Evaluate(ReadyFacts() with { PendingBootSequence = true }), "boot");
        pending.Severity.Should().Be(PreflightSeverity.Warning);
    }

    [Fact]
    public void ExistingResultMarker_Warns()
    {
        var check = Check(
            DeploymentPreflightEvaluator.Evaluate(ReadyFacts() with { ExistingResultMarker = true }),
            "residual");

        check.Severity.Should().Be(PreflightSeverity.Warning);
    }
}
