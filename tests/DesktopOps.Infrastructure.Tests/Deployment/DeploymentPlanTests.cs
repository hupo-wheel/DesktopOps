using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Pe.Guided;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class DeploymentPlanTests
{
    private const long OneGb = 1024L * 1024 * 1024;

    private static DeploymentPlan ValidManualPlan() => new()
    {
        JobId = "job-001",
        PlanId = "plan-001",
        Mode = DeploymentPlanMode.Manual,
        DiskNumber = 0,
        WindowsPartitionNumber = 3,
        EspPartitionNumber = 1,
        WindowsCapacityGb = 63,
        Discriminator = "WINDOWS",
        InstallIndex = 2,
        BootMode = DeployBootMode.Uefi,
        WindowsLetter = "W:",
        EspLetter = "S:",
        WindowsLabel = "WINDOWS"
    };

    private static readonly BcdApprovalTestKey ApprovalKey = new();

    private static DeploymentPlan ValidAutoPlan()
    {
        var unsigned = ValidManualPlan() with
        {
            Mode = DeploymentPlanMode.Auto,
            ConfirmToken = "DEPLOY-R-0-3-WINDOWS-63",
            RebootOnSuccess = true
        };
        return BcdApprovalTestFactory.SignedV2(DeploymentPlanHasher.WithComputedHash(unsigned), ApprovalKey);
    }

    [Fact]
    public void Validate_ValidManualPlan_Passes()
    {
        DeploymentPlanValidator.Validate(ValidManualPlan()).Should().BeEmpty();
    }

    [Fact]
    public void Validate_WrongSchemaVersion_IsRejected()
    {
        var errors = DeploymentPlanValidator.Validate(ValidManualPlan() with { SchemaVersion = 1 });
        errors.Should().Contain(error => error.Contains("schemaVersion"));
    }

    [Fact]
    public void Validate_WrongKind_IsRejected()
    {
        var errors = DeploymentPlanValidator.Validate(ValidManualPlan() with { Kind = "desktopops.pe-guided-plan" });
        errors.Should().Contain(error => error.Contains("kind"));
    }

    [Fact]
    public void Validate_EmptyJobId_IsRejected()
    {
        var errors = DeploymentPlanValidator.Validate(ValidManualPlan() with { JobId = "  " });
        errors.Should().Contain(error => error.Contains("jobId"));
    }

    [Fact]
    public void Validate_AutoWithoutTokens_IsRejected()
    {
        var errors = DeploymentPlanValidator.Validate(ValidManualPlan() with { Mode = DeploymentPlanMode.Auto });
        errors.Should().Contain(error => error.Contains("四要素主确认串"));
    }

    [Fact]
    public void Validate_AutoWithTokens_Passes()
    {
        DeploymentPlanValidator.Validate(ValidAutoPlan()).Should().BeEmpty();
    }

    [Fact]
    public void Validate_Prepare_Allows_Auto_Without_BcdApproval_But_Final_Rejects()
    {
        var unsigned = ValidManualPlan() with
        {
            Mode = DeploymentPlanMode.Auto,
            ConfirmToken = "DEPLOY-R-0-3-WINDOWS-63"
        };

        DeploymentPlanValidator.Validate(unsigned, DeploymentPlanValidationMode.Prepare).Should().BeEmpty();
        DeploymentPlanValidator.Validate(unsigned)
            .Should().Contain(error => error.Contains("bcdApproval"));
    }

    [Fact]
    public void Validate_Legacy_BcdToken_Is_Rejected_With_Migration_Error()
    {
        var plan = ValidAutoPlan() with { BcdToken = "BCD-OVERWRITE-OK" };

        DeploymentPlanValidator.Validate(plan)
            .Should().Contain(error => error.Contains("bcdToken 已废弃"));
    }

    [Fact]
    public void Validate_Tampered_BcdApproval_Binding_Is_Rejected()
    {
        var plan = ValidAutoPlan() with { WindowsLabel = "HACKED" };

        DeploymentPlanValidator.Validate(plan)
            .Should().Contain(error => error.Contains("bcdApproval 绑定校验失败"));
    }

    [Fact]
    public void Validate_Manual_Plan_Must_Not_Persist_BcdApproval()
    {
        var plan = ValidManualPlan() with
        {
            BcdApproval = new DeploymentBcdApproval("BCDSIG-v1.abc.def")
        };

        DeploymentPlanValidator.Validate(plan)
            .Should().Contain(error => error.Contains("仅 auto 模式"));
    }

    [Fact]
    public void Validate_InvalidSha256_IsRejected()
    {
        var plan = ValidManualPlan() with
        {
            Image = new DeploymentImage(
                "win11.iso",
                ImageSourceFormat.Iso,
                "not-hex",
                5L * OneGb,
                "media",
                "sources\\install.wim",
                null)
        };

        DeploymentPlanValidator.Validate(plan)
            .Should().Contain(error => error.Contains("sha256"));
    }

    [Fact]
    public void FromPeGuidedPlan_PreservesV1Fields_AndLeavesV2NodesNull()
    {
        var v1 = BcdApprovalTestFactory.SignedV1(
            new PeGuidedPlan
            {
                Mode = PeGuidedMode.Auto,
                DiskNumber = 1,
                WindowsPartitionNumber = 4,
                EspPartitionNumber = 1,
                WindowsCapacityGb = 47,
                Discriminator = "SYS",
                InstallIndex = 3,
                BootMode = DeployBootMode.Uefi,
                ConfirmToken = "DEPLOY-R-1-4-SYS-47",
                RebootOnSuccess = true
            },
            ApprovalKey);

        var v2 = DeploymentPlan.FromPeGuidedPlan(v1, "job-002");

        v2.JobId.Should().Be("job-002");
        v2.Mode.Should().Be(DeploymentPlanMode.Auto);
        v2.DiskNumber.Should().Be(1);
        v2.WindowsPartitionNumber.Should().Be(4);
        v2.EspPartitionNumber.Should().Be(1);
        v2.WindowsCapacityGb.Should().Be(47);
        v2.Discriminator.Should().Be("SYS");
        v2.InstallIndex.Should().Be(3);
        v2.BootMode.Should().Be(DeployBootMode.Uefi);
        v2.ConfirmToken.Should().Be("DEPLOY-R-1-4-SYS-47");
        v2.BcdToken.Should().Be(v1.BcdToken);
        v2.BcdToken.Should().StartWith("BCDSIG-v1.");
        v2.RebootOnSuccess.Should().BeTrue();

        // v2 特有节点未迁移，置空。
        v2.Authorization.Should().BeNull();
        v2.BcdApproval.Should().BeNull();
        v2.Image.Should().BeNull();
        v2.Unattend.Should().BeNull();
        v2.PeCarrier.Should().BeNull();
        v2.Staging.Should().BeNull();
        v2.Boot.Should().BeNull();
        v2.Cleanup.Should().BeNull();
    }

    [Fact]
    public void ToPeGuidedPlan_Downgrades_AndValidatesUnderV1()
    {
        var downgraded = ValidAutoPlan().ToPeGuidedPlan();

        downgraded.SchemaVersion.Should().Be(1);
        downgraded.Mode.Should().Be(PeGuidedMode.Auto);
        downgraded.DiskNumber.Should().Be(0);
        downgraded.WindowsPartitionNumber.Should().Be(3);
        // v2 信封绑定 v2 计划哈希，降维后按 v1 哈希会不匹配；v1 兼容校验器应跳过 BCD 绑定检查由 v2 校验器负责。
        PeGuidedPlanValidator.Validate(downgraded, validateBcdApproval: false).Should().BeEmpty();
    }

    [Fact]
    public void EmitFirstBootEvidence_RoundTrips_Between_V1_And_V2()
    {
        var v1 = new PeGuidedPlan
        {
            Mode = PeGuidedMode.Manual,
            DiskNumber = 0,
            WindowsPartitionNumber = 3,
            EspPartitionNumber = 1,
            WindowsCapacityGb = 63,
            InstallIndex = 2,
            EmitFirstBootEvidence = true
        };

        var v2 = DeploymentPlan.FromPeGuidedPlan(v1, "job-evidence");

        v2.EmitFirstBootEvidence.Should().BeTrue();
        v2.ToPeGuidedPlan().EmitFirstBootEvidence.Should().BeTrue();
    }

    [Fact]
    public void MissingForClosedLoop_MigratedPlan_MissesSevenNodes()
    {
        var v2 = DeploymentPlan.FromPeGuidedPlan(new PeGuidedPlan
        {
            Mode = PeGuidedMode.Manual,
            DiskNumber = 0,
            WindowsPartitionNumber = 3,
            EspPartitionNumber = 1,
            WindowsCapacityGb = 63,
            InstallIndex = 2
        }, "job-003");

        var missing = DeploymentPlanValidator.MissingForClosedLoop(v2);
        missing.Should().BeEquivalentTo(
            "authorization", "image", "unattend", "peCarrier", "staging", "boot", "cleanup");
    }

    [Fact]
    public void MissingForClosedLoop_CompletePlan_IsEmpty()
    {
        var basePlan = ValidManualPlan() with
        {
            Mode = DeploymentPlanMode.Auto,
            ConfirmToken = "DEPLOY-R-0-3-WINDOWS-63",
            RebootOnSuccess = true,
            Image = new DeploymentImage(
                "win11.iso", ImageSourceFormat.Iso, "b".PadLeft(64, 'b'), 5L * OneGb, "media", "sources\\install.wim", null),
            Unattend = new DeploymentUnattend("unattend.xml", null, true),
            PeCarrier = new DeploymentPeCarrier(
                FirpeCarrierKind.Directory, null, null, "DesktopOps-PE-11PEX64.WIM", null, null, "onBootFinished", null),
            Staging = new DeploymentStaging(@"C:\DesktopOpsPE", []),
            Boot = new DeploymentBoot("DesktopOps PE", true, true),
            Cleanup = new DeploymentCleanup([], "first-boot-report.json")
        };
        var authorized = DeploymentPlanHasher.Authorize(basePlan, AuthorizationSource.NoviceStep3, DateTimeOffset.UtcNow);
        var plan = BcdApprovalTestFactory.SignedV2(authorized, ApprovalKey, DateTimeOffset.UtcNow);

        plan.PlanSha256.Should().Be(DeploymentPlanHasher.Compute(basePlan));
        DeploymentPlanValidator.Validate(plan).Should().BeEmpty();
        DeploymentPlanValidator.MissingForClosedLoop(plan).Should().BeEmpty();
    }

    [Fact]
    public void Validate_StagingExpectedFile_PathTraversal_IsRejected()
    {
        var plan = ValidManualPlan() with
        {
            Staging = new DeploymentStaging(
                @"C:\DesktopOpsPE",
                [new DeploymentExpectedFile("..\\evil.txt", null, 0)])
        };

        DeploymentPlanValidator.Validate(plan)
            .Should().Contain(error => error.Contains("期望文件路径非法"));
    }

    [Fact]
    public void StateMachine_AllowsForward_AndRejectsIllegal()
    {
        DeploymentJobStateMachine.CanTransition(
            DeploymentJobState.Draft, DeploymentJobState.CarrierReady).Should().BeTrue();
        DeploymentJobStateMachine.CanTransition(
            DeploymentJobState.CarrierReady, DeploymentJobState.Staged).Should().BeTrue();
        DeploymentJobStateMachine.CanTransition(
            DeploymentJobState.Staged, DeploymentJobState.BootRegistered).Should().BeTrue();
        DeploymentJobStateMachine.CanTransition(
            DeploymentJobState.BootRegistered, DeploymentJobState.Installing).Should().BeTrue();
        DeploymentJobStateMachine.CanTransition(
            DeploymentJobState.Installing, DeploymentJobState.Succeeded).Should().BeTrue();
        DeploymentJobStateMachine.CanTransition(
            DeploymentJobState.Succeeded, DeploymentJobState.Cleaned).Should().BeTrue();

        DeploymentJobStateMachine.CanTransition(
            DeploymentJobState.Cleaned, DeploymentJobState.Draft).Should().BeFalse();
        DeploymentJobStateMachine.CanTransition(
            DeploymentJobState.Draft, DeploymentJobState.Installing).Should().BeFalse();
        DeploymentJobStateMachine.CanTransition(
            DeploymentJobState.Failed, DeploymentJobState.Cleaned).Should().BeFalse();
    }

    [Fact]
    public void DeploymentPlanFactory_Builds_V2_From_V1_Input()
    {
        var plan = DeploymentPlanFactory.Build(new DeploymentPlanInput
        {
            Base = new PeGuidedPlanInput
            {
                Mode = PeGuidedMode.Manual,
                DiskNumber = 0,
                WindowsPartitionNumber = 3,
                EspPartitionNumber = 1,
                WindowsPartitionSizeBytes = 63L * OneGb,
                WindowsVolumeLabel = "Win 10!",
                InstallIndex = 2,
                BootMode = DeployBootMode.Uefi
            },
            JobId = "job-1"
        });

        plan.JobId.Should().Be("job-1");
        plan.SchemaVersion.Should().Be(DeploymentPlan.CurrentSchemaVersion);
        plan.Mode.Should().Be(DeploymentPlanMode.Manual);
        plan.DiskNumber.Should().Be(0);
        plan.WindowsPartitionNumber.Should().Be(3);
        plan.WindowsCapacityGb.Should().Be(63);
        plan.Discriminator.Should().Be("Win10");
        plan.InstallIndex.Should().Be(2);
        plan.BootMode.Should().Be(DeployBootMode.Uefi);

        // 工厂自动回填内容哈希（授权绑定与 PE 防篡改复核用）。
        plan.PlanSha256.Should().NotBeNullOrWhiteSpace();
        plan.PlanSha256.Should().Be(DeploymentPlanHasher.Compute(plan));

        DeploymentPlanValidator.Validate(plan).Should().BeEmpty();
    }

    [Fact]
    public void DeploymentPlanFactory_Attaches_V2_Nodes()
    {
        var plan = DeploymentPlanFactory.Build(new DeploymentPlanInput
        {
            Base = new PeGuidedPlanInput
            {
                Mode = PeGuidedMode.Manual,
                DiskNumber = 0,
                WindowsPartitionNumber = 3,
                EspPartitionNumber = 1,
                WindowsPartitionSizeBytes = 63L * OneGb,
                InstallIndex = 2
            },
            JobId = "job-2",
            Unattend = new DeploymentUnattend("unattend.xml", null, false),
            Image = new DeploymentImage("win11.iso", ImageSourceFormat.Iso, null, 5L * OneGb, "media", "sources\\install.wim", null),
            PeCarrier = new DeploymentPeCarrier(FirpeCarrierKind.Directory, null, null, "DesktopOps-PE-11PEX64.WIM", null, null, "onBootFinished", null),
            Boot = new DeploymentBoot("DesktopOps PE", true, true)
        });

        plan.Unattend!.RelativePath.Should().Be("unattend.xml");
        plan.Image!.FileName.Should().Be("win11.iso");
        plan.PeCarrier!.Kind.Should().Be(FirpeCarrierKind.Directory);
        plan.PeCarrier.HookStage.Should().Be("onBootFinished");
        plan.Boot!.OneShot.Should().BeTrue();
    }

    [Fact]
    public void DeploymentPlanFactory_Rejects_Blank_JobId()
    {
        var action = () => DeploymentPlanFactory.Build(new DeploymentPlanInput
        {
            Base = new PeGuidedPlanInput
            {
                DiskNumber = 0,
                WindowsPartitionNumber = 3,
                WindowsPartitionSizeBytes = 63L * OneGb,
                InstallIndex = 2
            },
            JobId = "  "
        });

        action.Should().Throw<ArgumentException>();
    }
}
