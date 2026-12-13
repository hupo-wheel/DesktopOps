using DesktopOps.Infrastructure.Pe;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Pe;

public sealed class FirPeSourceProviderTests
{
    private readonly FirPeSourceProvider _provider = new();

    [Fact]
    public void Validate_Succeeds_On_Conforming_Source()
    {
        using var workspace = new TestWorkspace();
        var root = CreateSourceTree(workspace, wimBytes: 32);

        var result = _provider.Validate(new PeSourceProbe(root, "FIRPE_V2.1.1"), CreateManifest());

        result.Succeeded.Should().BeTrue();
        result.WimPath.Should().NotBeNull();
        result.BootSdiPath.Should().NotBeNull();
        result.VolumeLabel.Should().Be("FIRPE_V2.1.1");
    }

    [Fact]
    public void Validate_Fails_On_Volume_Label_Mismatch()
    {
        using var workspace = new TestWorkspace();
        var root = CreateSourceTree(workspace, wimBytes: 32);

        var result = _provider.Validate(new PeSourceProbe(root, "WIN11_X64"), CreateManifest());

        result.Succeeded.Should().BeFalse();
        result.Errors.Should().ContainMatch("*卷标不匹配*");
    }

    [Fact]
    public void Validate_Fails_On_Missing_File()
    {
        using var workspace = new TestWorkspace();
        var root = CreateSourceTree(workspace, wimBytes: 32);
        File.Delete(Path.Combine(root, "BOOT", "BCD"));

        var result = _provider.Validate(new PeSourceProbe(root, "FIRPE"), CreateManifest());

        result.Succeeded.Should().BeFalse();
        result.Errors.Should().ContainMatch("*BOOT/BCD*");
    }

    [Fact]
    public void Validate_Fails_On_Too_Small_Wim()
    {
        using var workspace = new TestWorkspace();
        var root = CreateSourceTree(workspace, wimBytes: 4);

        var result = _provider.Validate(new PeSourceProbe(root, "FIRPE"), CreateManifest());

        result.Succeeded.Should().BeFalse();
        result.Errors.Should().ContainMatch("*体积异常*");
        result.WimPath.Should().BeNull();
    }

    [Fact]
    public void CreateBuildPlan_Maps_Extractions_And_Injections()
    {
        using var workspace = new TestWorkspace();
        var root = CreateSourceTree(workspace, wimBytes: 32);
        var hook = workspace.CreateFile("assets/onBootFinished.cmd", "@echo off");
        var payload = workspace.CreateDirectory("payload");
        var output = Path.Combine(workspace.Root, "out");
        var validation = _provider.Validate(new PeSourceProbe(root, "FIRPE_V2.1.1"), CreateManifest());
        var context = new PeBuildPlanContext(
            Path.Combine(workspace.Root, "FirPE.iso"),
            output,
            "firpe-build-test",
            hook,
            payload,
            DryRun: true);

        var plan = _provider.CreateBuildPlan(context, CreateManifest(), validation);

        plan.PlanId.Should().Be("firpe-build-test");
        plan.ProviderId.Should().Be("firpe");
        plan.WimIndex.Should().Be(1);
        plan.SourceWimBytes.Should().Be(32);
        plan.OutputWimPath.Should().Be(Path.Combine(output, "DesktopOps-PE-11PEX64.WIM"));
        plan.OutputSdiPath.Should().Be(Path.Combine(output, "BOOT.SDI"));
        plan.Extractions.Should().HaveCount(2);
        plan.Extractions.Should().Contain(item => item.SourceRelativePath == "BOOT/11PEX64.WIM");
        plan.Injections.Should().HaveCount(2);
        plan.Injections[0].Kind.Should().Be("hook");
        plan.Injections[0].TargetPath.Should().Be("Windows\\hooks\\onBootFinished.cmd");
        plan.Injections[1].Kind.Should().Be("payload");
        plan.Injections[1].TargetPath.Should().Be("Program Files\\DesktopOps");
        plan.DryRun.Should().BeTrue();
    }

    [Fact]
    public void CreateBuildPlan_Without_Payload_Only_Injects_Hook()
    {
        using var workspace = new TestWorkspace();
        var root = CreateSourceTree(workspace, wimBytes: 32);
        var hook = workspace.CreateFile("assets/onBootFinished.cmd", "@echo off");
        var validation = _provider.Validate(new PeSourceProbe(root, "FIRPE"), CreateManifest());
        var context = new PeBuildPlanContext(
            Path.Combine(workspace.Root, "FirPE.iso"),
            Path.Combine(workspace.Root, "out"),
            "firpe-build-test",
            hook,
            PayloadDirectory: null,
            DryRun: true);

        var plan = _provider.CreateBuildPlan(context, CreateManifest(), validation);

        plan.Injections.Should().ContainSingle().Which.Kind.Should().Be("hook");
    }

    private static string CreateSourceTree(TestWorkspace workspace, int wimBytes)
    {
        var root = workspace.CreateDirectory("iso");
        workspace.CreateFile("iso/BOOT/11PEX64.WIM", new string('w', wimBytes));
        workspace.CreateFile("iso/BOOT/BOOT.SDI", new string('s', 8));
        workspace.CreateFile("iso/BOOT/BCD", "bcd");
        return root;
    }

    private static PeManifest CreateManifest() => new()
    {
        SchemaVersion = 1,
        Kind = "pe.source",
        Metadata = new PeManifestMetadata { Id = "firpe", RequiresApproval = true },
        Source = new PeSourceSpec
        {
            VolumeLabelPattern = "(?i)^FIRPE",
            RequiredFiles = ["BOOT/11PEX64.WIM", "BOOT/BOOT.SDI", "BOOT/BCD"],
            Wim = new PeWimSpec { Path = "BOOT/11PEX64.WIM", MinBytes = 16, Index = 1 },
            Extract = ["BOOT/11PEX64.WIM", "BOOT/BOOT.SDI"]
        },
        Injection = new PeInjectionSpec
        {
            HookStage = "onBootFinished",
            HookAsset = "assets/onBootFinished.cmd",
            PayloadTargetDir = "Program Files/DesktopOps"
        }
    };
}
