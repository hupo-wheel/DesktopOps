using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Pe.Guided;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Pe.Guided;

public sealed class PeGuidedPlanFactoryTests
{
    private const long OneGb = 1024L * 1024 * 1024;

    private static PeGuidedPlanInput BaseInput() => new()
    {
        Mode = PeGuidedMode.Manual,
        DiskNumber = 0,
        WindowsPartitionNumber = 3,
        EspPartitionNumber = 1,
        WindowsPartitionSizeBytes = (63 * OneGb) + (900L * 1024 * 1024),
        WindowsVolumeLabel = "Win 10!",
        InstallIndex = 2,
        BootMode = DeployBootMode.Uefi
    };

    [Fact]
    public void Manual_Build_Normalizes_Defaults_And_Validation_Passes()
    {
        var plan = PeGuidedPlanFactory.Build(BaseInput() with
        {
            Description = "  实验室机  ",
            MediaRoot = " ",
            ShareUnc = null,
            ShareLetter = "",
            DriverDirs = ["  C:\\drv\\a  ", "", "   "],
            DriverPackages = [" D:\\patch.msu "]
        });

        plan.Mode.Should().Be(PeGuidedMode.Manual);
        plan.Description.Should().Be("实验室机");
        plan.WindowsCapacityGb.Should().Be(63);
        plan.Discriminator.Should().Be("Win10");
        plan.MediaRoot.Should().BeEmpty();
        plan.ShareUnc.Should().BeEmpty();
        plan.ShareLetter.Should().BeEmpty();
        plan.WindowsLetter.Should().Be("W:");
        plan.EspLetter.Should().Be("S:");
        plan.WindowsLabel.Should().Be("WINDOWS");
        plan.DriverDirs.Should().Equal("C:\\drv\\a");
        plan.DriverPackages.Should().Equal("D:\\patch.msu");
        plan.ConfirmToken.Should().BeNull();
        plan.BcdToken.Should().BeNull();
        plan.RebootOnSuccess.Should().BeFalse();

        PeGuidedPlanValidator.Validate(plan).Should().BeEmpty();
        PeGuidedPlanValidator.TryBuildExpectedToken(plan).Should().Be("DEPLOY-R-0-3-Win10-63");
    }

    [Fact]
    public void Non_Auto_Modes_Strip_Tokens_And_Reboot_Flag()
    {
        var manual = PeGuidedPlanFactory.Build(BaseInput() with
        {
            ConfirmToken = "DEPLOY-R-0-3-Win10-63",
            BcdToken = "BCD-OVERWRITE-OK",
            RebootOnSuccess = true
        });
        manual.ConfirmToken.Should().BeNull();
        manual.BcdToken.Should().BeNull();
        manual.RebootOnSuccess.Should().BeFalse();
        PeGuidedPlanValidator.Validate(manual).Should().BeEmpty();

        var probe = PeGuidedPlanFactory.Build(BaseInput() with
        {
            Mode = PeGuidedMode.Probe,
            ConfirmToken = "x",
            RebootOnSuccess = true
        });
        probe.ConfirmToken.Should().BeNull();
        probe.RebootOnSuccess.Should().BeFalse();
        PeGuidedPlanValidator.Validate(probe).Should().BeEmpty();
    }

    [Fact]
    public void Auto_Mode_Requires_Explicit_Matching_Tokens()
    {
        var input = BaseInput() with { Mode = PeGuidedMode.Auto };

        var missing = PeGuidedPlanFactory.Build(input);
        PeGuidedPlanValidator.Validate(missing)
            .Should().Contain(error => error.Contains("固化四要素主确认串"))
            .And.Contain(error => error.Contains("签名授权信封"));

        var expected = PeGuidedPlanFactory.TryBuildExpectedToken(input);
        expected.Should().Be("DEPLOY-R-0-3-Win10-63");

        var mismatched = PeGuidedPlanFactory.Build(input with
        {
            ConfirmToken = "DEPLOY-R-0-3-WINDOWS-63",
            BcdToken = "BCD-OVERWRITE-OK"
        });
        PeGuidedPlanValidator.Validate(mismatched)
            .Should().Contain(error => error.Contains("与计划参数不匹配"));

        var legacy = PeGuidedPlanFactory.Build(input with
        {
            ConfirmToken = expected,
            BcdToken = "BCD-OVERWRITE-OK",
            RebootOnSuccess = true
        });
        PeGuidedPlanValidator.Validate(legacy).Should().Contain(error => error.Contains("已废弃"));

        using var key = new BcdApprovalTestKey();
        var good = BcdApprovalTestFactory.SignedV1(
            PeGuidedPlanFactory.Build(input with { ConfirmToken = expected, RebootOnSuccess = true }),
            key);
        PeGuidedPlanValidator.Validate(good).Should().BeEmpty();
        good.ConfirmToken.Should().Be(expected);
        good.RebootOnSuccess.Should().BeTrue();
        good.BcdToken.Should().StartWith("BCDSIG-v1.");
    }

    [Fact]
    public void Sub_Gb_Partition_And_Missing_Uefi_Esp_Are_Rejected_By_Validator()
    {
        var small = PeGuidedPlanFactory.Build(BaseInput() with { WindowsPartitionSizeBytes = (OneGb / 2) });
        small.WindowsCapacityGb.Should().Be(0);
        PeGuidedPlanValidator.Validate(small).Should().Contain(error => error.Contains("不得小于 1 GB"));

        var noEsp = PeGuidedPlanFactory.Build(BaseInput() with { EspPartitionNumber = null });
        PeGuidedPlanValidator.Validate(noEsp).Should().Contain(error => error.Contains("UEFI"));
    }

    [Fact]
    public void Blank_Volume_Label_Falls_Back_To_WINDOWS()
    {
        var plan = PeGuidedPlanFactory.Build(BaseInput() with { WindowsVolumeLabel = "  *  " });
        plan.Discriminator.Should().Be("WINDOWS");
        PeGuidedPlanFactory.TryBuildExpectedToken(BaseInput() with { WindowsVolumeLabel = null })
            .Should().Be("DEPLOY-R-0-3-WINDOWS-63");
    }

    [Fact]
    public void EmitFirstBootEvidence_Is_Mapped_Into_Plan()
    {
        var plan = PeGuidedPlanFactory.Build(BaseInput() with { EmitFirstBootEvidence = true });

        plan.EmitFirstBootEvidence.Should().BeTrue();
        PeGuidedPlanValidator.Validate(plan).Should().BeEmpty();
    }

    [Fact]
    public void WithAutoConfirmToken_Fills_Only_ConfirmToken_Never_Bcd_Envelope()
    {
        var input = BaseInput() with { Mode = PeGuidedMode.Auto };
        var filled = PeGuidedPlanFactory.WithAutoConfirmToken(input);

        filled.ConfirmToken.Should().Be("DEPLOY-R-0-3-Win10-63");
        filled.BcdToken.Should().BeNull();
        PeGuidedPlanValidator.Validate(PeGuidedPlanFactory.Build(filled))
            .Should().Contain(error => error.Contains("签名授权信封"));
    }

    [Fact]
    public void WithAutoConfirmToken_Keeps_Explicit_Confirm_And_Skips_NonAuto()
    {
        var explicitInput = BaseInput() with
        {
            Mode = PeGuidedMode.Auto,
            ConfirmToken = "DEPLOY-R-0-3-Win10-63"
        };
        PeGuidedPlanFactory.WithAutoConfirmToken(explicitInput).ConfirmToken.Should().Be("DEPLOY-R-0-3-Win10-63");
        PeGuidedPlanFactory.WithAutoConfirmToken(explicitInput).BcdToken.Should().BeNull();

        // 工厂本身仍不自动填充（库级 fail-closed）。
        PeGuidedPlanFactory.Build(BaseInput() with { Mode = PeGuidedMode.Auto }).ConfirmToken.Should().BeNull();

        var manual = BaseInput();
        PeGuidedPlanFactory.WithAutoConfirmToken(manual).ConfirmToken.Should().BeNull();
        PeGuidedPlanFactory.WithAutoConfirmToken(manual).BcdToken.Should().BeNull();
    }
}
