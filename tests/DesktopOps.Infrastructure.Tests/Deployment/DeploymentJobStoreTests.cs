using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class DeploymentJobStoreTests
{
    private static string TempRoot() =>
        Path.Combine(Path.GetTempPath(), "desktopops-jobs-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void SaveJob_TryLoadJob_RoundTrips()
    {
        var store = new DeploymentJobStore(TempRoot());
        var job = new DeploymentJob
        {
            JobId = "job-001",
            State = DeploymentJobState.Staged,
            PlanPath = @"C:\DesktopOpsPE\deploy-plan.json"
        };

        store.SaveJob(job);
        var loaded = store.TryLoadJob("job-001", out var error);

        error.Should().BeNull();
        loaded.Should().NotBeNull();
        loaded!.State.Should().Be(DeploymentJobState.Staged);
        loaded.PlanPath.Should().Be(@"C:\DesktopOpsPE\deploy-plan.json");
    }

    [Fact]
    public void SavePlan_TryLoadPlan_RoundTrips_AndEnumIsString()
    {
        var store = new DeploymentJobStore(TempRoot());
        var plan = new DeploymentPlan
        {
            JobId = "job-002",
            Mode = DeploymentPlanMode.Auto,
            DiskNumber = 0,
            WindowsPartitionNumber = 3,
            EspPartitionNumber = 1,
            WindowsCapacityGb = 63,
            InstallIndex = 2,
            BootMode = DeployBootMode.Uefi,
            ConfirmToken = "DEPLOY-R-0-3-WINDOWS-63",
            BcdToken = "BCD-OVERWRITE-OK",
            RebootOnSuccess = true,
            PeCarrier = new DeploymentPeCarrier(
                FirpeCarrierKind.Directory, null, null, "DesktopOps-PE-11PEX64.WIM", null, null, "onBootFinished", null)
        };

        var planPath = store.SavePlan("job-002", plan);
        var loaded = store.TryLoadPlan("job-002", out var error);

        error.Should().BeNull();
        loaded.Should().NotBeNull();
        loaded!.JobId.Should().Be("job-002");
        loaded.Mode.Should().Be(DeploymentPlanMode.Auto);
        loaded.PeCarrier!.Kind.Should().Be(FirpeCarrierKind.Directory);
        loaded.PeCarrier.HookStage.Should().Be("onBootFinished");

        // 枚举以字符串、camelCase 落盘。
        var json = File.ReadAllText(planPath);
        json.Should().Contain("\"mode\": \"auto\"");
        json.Should().Contain("\"bootMode\": \"uefi\"");
        json.Should().Contain("\"kind\": \"directory\"");
    }

    [Fact]
    public void TryLoadJob_Missing_ReturnsNullWithError()
    {
        var store = new DeploymentJobStore(TempRoot());
        var loaded = store.TryLoadJob("job-missing", out var error);
        loaded.Should().BeNull();
        error.Should().Contain("不存在");
    }

    [Fact]
    public void TryLoadPlan_Missing_ReturnsNullWithError()
    {
        var store = new DeploymentJobStore(TempRoot());
        var loaded = store.TryLoadPlan("job-missing", out var error);
        loaded.Should().BeNull();
        error.Should().Contain("不存在");
    }

    [Fact]
    public void SavePlan_WritesSchemaVersion2()
    {
        var store = new DeploymentJobStore(TempRoot());
        var plan = new DeploymentPlan
        {
            JobId = "job-003",
            DiskNumber = 0,
            WindowsPartitionNumber = 3,
            EspPartitionNumber = 1,
            WindowsCapacityGb = 63,
            InstallIndex = 2
        };

        var planPath = store.SavePlan("job-003", plan);
        var json = File.ReadAllText(planPath);
        json.Should().Contain("\"schemaVersion\": 2");
        json.Should().Contain("\"kind\": \"desktopops.deployment-plan\"");
    }

    [Fact]
    public void SavePlan_LoadPlan_CompletePlan_RoundTrips_AllNodes()
    {
        var store = new DeploymentJobStore(TempRoot());
        var plan = new DeploymentPlan
        {
            JobId = "job-full",
            Mode = DeploymentPlanMode.Auto,
            DiskNumber = 0,
            WindowsPartitionNumber = 3,
            EspPartitionNumber = 1,
            WindowsCapacityGb = 63,
            InstallIndex = 2,
            BootMode = DeployBootMode.Uefi,
            ConfirmToken = "DEPLOY-R-0-3-WINDOWS-63",
            BcdToken = "BCD-OVERWRITE-OK",
            RebootOnSuccess = true,
            PlanSha256 = "a".PadLeft(64, 'a'),
            Authorization = new DeploymentAuthorization(
                AuthorizationSource.NoviceStep3,
                DateTimeOffset.UtcNow,
                "a".PadLeft(64, 'a'),
                null,
                "nonce-1"),
            Image = new DeploymentImage(
                "win11.iso", ImageSourceFormat.Iso, "b".PadLeft(64, 'b'), 5L * 1024 * 1024 * 1024, "media", "sources\\install.wim", null),
            Unattend = new DeploymentUnattend("unattend.xml", "c".PadLeft(64, 'c'), true),
            PeCarrier = new DeploymentPeCarrier(
                FirpeCarrierKind.Directory, "srcfp", "injfp", "DesktopOps-PE-11PEX64.WIM", "d".PadLeft(64, 'd'), "e".PadLeft(64, 'e'), "onBootFinished", null),
            Staging = new DeploymentStaging(@"C:\DesktopOpsPE", [new DeploymentExpectedFile("deploy-plan.json", null, 1024)]),
            Boot = new DeploymentBoot("DesktopOps PE", true, true),
            Cleanup = new DeploymentCleanup(
                [new DeploymentCleanupAction("del-staging", DeploymentCleanupActionKind.DeleteDir, @"C:\DesktopOpsPE", true)],
                "first-boot-report.json"),
            Progress = new DeploymentProgress("progress.json", ["probe", "inject", "commit"])
        };

        store.SavePlan("job-full", plan);
        var loaded = store.TryLoadPlan("job-full", out var error);

        error.Should().BeNull();
        loaded.Should().NotBeNull();
        loaded!.Authorization!.SingleUseNonce.Should().Be("nonce-1");
        loaded.Image!.SourceFormat.Should().Be(ImageSourceFormat.Iso);
        loaded.Unattend!.HasSecrets.Should().BeTrue();
        loaded.PeCarrier!.Kind.Should().Be(FirpeCarrierKind.Directory);
        loaded.Staging!.ExpectedFiles.Should().HaveCount(1);
        loaded.Boot!.ClearEspBootSequenceOnSuccess.Should().BeTrue();
        loaded.Cleanup!.FirstLogon.Should().HaveCount(1);
        loaded.Cleanup.FirstLogon[0].Kind.Should().Be(DeploymentCleanupActionKind.DeleteDir);
        loaded.Cleanup.ReportRelativePath.Should().Be("first-boot-report.json");
        loaded.Progress!.Stages.Should().Equal("probe", "inject", "commit");
    }
}
