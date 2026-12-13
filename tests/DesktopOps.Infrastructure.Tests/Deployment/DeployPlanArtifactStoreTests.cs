using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class DeployPlanArtifactStoreTests
{
    [Fact]
    public void Save_Then_LoadAll_Roundtrips()
    {
        using var workspace = new TestWorkspace();
        var directory = Path.Combine(workspace.Root, "plans");
        var generatedAt = new DateTimeOffset(2026, 12, 12, 8, 30, 0, TimeSpan.Zero);
        var artifact = CreateArtifact("plan-a", generatedAt);

        var path = DeployPlanArtifactStore.Save(directory, artifact);

        File.Exists(path).Should().BeTrue();
        path.Should().EndWith("plan-a.json");
        var loaded = DeployPlanArtifactStore.LoadAll(directory);
        loaded.Should().ContainSingle();
        loaded[0].PlanId.Should().Be("plan-a");
        loaded[0].GeneratedAtUtc.Should().Be(generatedAt);
        loaded[0].DryRun.Should().BeTrue();
        loaded[0].Target.Discriminator.Should().Be("WINDOWS");
        loaded[0].Steps.Should().ContainSingle().Which.StepId.Should().Be("D00.firmware");
        loaded[0].Steps[0].Outcome.Should().Be("Planned");
    }

    [Fact]
    public void LoadAll_Returns_Latest_First()
    {
        using var workspace = new TestWorkspace();
        var directory = Path.Combine(workspace.Root, "plans");
        DeployPlanArtifactStore.Save(directory, CreateArtifact("plan-old", DateTimeOffset.UtcNow.AddHours(-2)));
        DeployPlanArtifactStore.Save(directory, CreateArtifact("plan-new", DateTimeOffset.UtcNow));

        var loaded = DeployPlanArtifactStore.LoadAll(directory);

        loaded.Select(item => item.PlanId).Should().Equal("plan-new", "plan-old");
    }

    [Fact]
    public void LoadAll_Missing_Directory_Returns_Empty()
    {
        using var workspace = new TestWorkspace();
        var directory = Path.Combine(workspace.Root, "absent");

        var loaded = DeployPlanArtifactStore.LoadAll(directory);

        loaded.Should().BeEmpty();
    }

    [Fact]
    public void LoadAll_Skips_Corrupt_Files()
    {
        using var workspace = new TestWorkspace();
        var directory = workspace.CreateDirectory("plans");
        File.WriteAllText(Path.Combine(directory, "broken.json"), "{ not json");
        DeployPlanArtifactStore.Save(directory, CreateArtifact("plan-ok", DateTimeOffset.UtcNow));

        var loaded = DeployPlanArtifactStore.LoadAll(directory);

        loaded.Should().ContainSingle().Which.PlanId.Should().Be("plan-ok");
    }

    [Fact]
    public void Factory_Merges_Extra_Blocked_Reasons()
    {
        var report = CreateReport(blocked: false, blockedReasons: []);
        var artifact = DeployPlanArtifactFactory.Create(
            report,
            CreateTarget(),
            CreateImage(),
            ["D:\\Drivers\\usb3"],
            [],
            ["启用的驱动目录不存在：D:\\Drivers\\usb3"]);

        artifact.SchemaVersion.Should().Be(DeployPlanArtifactFactory.CurrentSchemaVersion);
        artifact.Blocked.Should().BeTrue();
        artifact.BlockedReasons.Should().ContainSingle()
            .Which.Should().Contain("驱动目录不存在");
        artifact.DriverDirs.Should().Equal("D:\\Drivers\\usb3");
    }

    [Fact]
    public void Factory_Preserves_Report_Blocked_Reasons()
    {
        var report = CreateReport(blocked: true, blockedReasons: ["提权检查失败"]);
        var artifact = DeployPlanArtifactFactory.Create(
            report,
            CreateTarget(),
            CreateImage(),
            [],
            [],
            []);

        artifact.Blocked.Should().BeTrue();
        artifact.BlockedReasons.Should().Equal("提权检查失败");
    }

    private static StageReport CreateReport(bool blocked, IReadOnlyList<string> blockedReasons) => new(
        "deploy",
        "plan-a",
        DryRun: true,
        DateTimeOffset.UtcNow,
        [new StageStepResult("D00.firmware", "固件探测", "fwinfo.exe", StageStepOutcome.Planned)],
        blocked,
        blockedReasons,
        StageExitCodes.Ok);

    private static DeployPlanArtifact CreateArtifact(string planId, DateTimeOffset generatedAt) =>
        DeployPlanArtifactFactory.Create(
            CreateReport(blocked: false, blockedReasons: []) with { PlanId = planId, GeneratedAtUtc = generatedAt },
            CreateTarget(),
            CreateImage(),
            [],
            [],
            []);

    private static DeployPlanTargetRecord CreateTarget() => new(0, 3, 1, 63, "WINDOWS");

    private static DeployPlanImageRecord CreateImage() => new(
        "install.iso",
        @"C:\Cache\objects\abc\install.iso",
        new string('a', 64),
        6);
}
