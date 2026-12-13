using DesktopOps.Infrastructure.Imaging;
using DesktopOps.Infrastructure.Pe;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Pe;

public sealed class PeBuildOrchestratorTests
{
    [Fact]
    public async Task DryRun_Generates_Plan_Artifact_Without_Copying()
    {
        using var workspace = new TestWorkspace();
        var (iso, sourceRoot, manifestDir) = CreateFixture(workspace);
        var output = Path.Combine(workspace.Root, "out");
        var builds = Path.Combine(workspace.Root, "builds");
        var orchestrator = CreateOrchestrator(sourceRoot, "FIRPE_V2.1.1");

        var outcome = await orchestrator.RunAsync(
            new PeBuildRequest(iso, output, builds, manifestDir, PayloadDirectory: null, DryRun: true));

        outcome.Succeeded.Should().BeTrue();
        outcome.Plan.Should().NotBeNull();
        outcome.Report.Should().BeNull();
        outcome.PlanFile.Should().NotBeNull();
        File.Exists(outcome.PlanFile).Should().BeTrue();
        var planText = await File.ReadAllTextAsync(outcome.PlanFile!);
        planText.Should().Contain("onBootFinished");
        planText.Should().Contain("\"dryRun\": true");
        Directory.Exists(output).Should().BeFalse("dry-run 不复制 WIM");
    }

    [Fact]
    public async Task Validation_Failure_Returns_Errors_And_No_Plan()
    {
        using var workspace = new TestWorkspace();
        var (iso, sourceRoot, manifestDir) = CreateFixture(workspace);
        var orchestrator = CreateOrchestrator(sourceRoot, "WIN11_SETUP");

        var outcome = await orchestrator.RunAsync(
            new PeBuildRequest(
                iso,
                Path.Combine(workspace.Root, "out"),
                Path.Combine(workspace.Root, "builds"),
                manifestDir,
                PayloadDirectory: null,
                DryRun: true));

        outcome.Succeeded.Should().BeFalse();
        outcome.Plan.Should().BeNull();
        outcome.Errors.Should().ContainMatch("*卷标不匹配*");
    }

    [Fact]
    public async Task Missing_Iso_Returns_Error()
    {
        using var workspace = new TestWorkspace();
        var (_, sourceRoot, manifestDir) = CreateFixture(workspace);
        var orchestrator = CreateOrchestrator(sourceRoot, "FIRPE");

        var outcome = await orchestrator.RunAsync(
            new PeBuildRequest(
                Path.Combine(workspace.Root, "absent.iso"),
                Path.Combine(workspace.Root, "out"),
                Path.Combine(workspace.Root, "builds"),
                manifestDir,
                PayloadDirectory: null,
                DryRun: true));

        outcome.Succeeded.Should().BeFalse();
        outcome.Errors.Should().ContainMatch("*ISO 文件不存在*");
    }

    [Fact]
    public async Task Manifest_Id_Mismatch_Returns_Error()
    {
        using var workspace = new TestWorkspace();
        var (iso, sourceRoot, manifestDir) = CreateFixture(workspace);
        var yamlPath = Path.Combine(manifestDir, "firpe.yaml");
        await File.WriteAllTextAsync(
            yamlPath,
            (await File.ReadAllTextAsync(yamlPath)).Replace("  id: firpe", "  id: firpe-other"));
        var orchestrator = CreateOrchestrator(sourceRoot, "FIRPE");

        var outcome = await orchestrator.RunAsync(
            new PeBuildRequest(
                iso,
                Path.Combine(workspace.Root, "out"),
                Path.Combine(workspace.Root, "builds"),
                manifestDir,
                PayloadDirectory: null,
                DryRun: true));

        outcome.Succeeded.Should().BeFalse();
        outcome.Errors.Should().ContainMatch("*不一致*");
    }

    [Fact]
    public async Task Real_Run_Copies_Wim_And_Sdi_Then_Builds()
    {
        using var workspace = new TestWorkspace();
        var (iso, sourceRoot, manifestDir) = CreateFixture(workspace);
        var wimSource = Path.Combine(sourceRoot, "BOOT", "11PEX64.WIM");
        var sdiSource = Path.Combine(sourceRoot, "BOOT", "BOOT.SDI");
        File.SetAttributes(wimSource, FileAttributes.ReadOnly);
        File.SetAttributes(sdiSource, FileAttributes.ReadOnly);
        try
        {
            var output = Path.Combine(workspace.Root, "out");
            var orchestrator = CreateOrchestrator(sourceRoot, "FIRPE");

            var outcome = await orchestrator.RunAsync(
                new PeBuildRequest(
                    iso,
                    output,
                    Path.Combine(workspace.Root, "builds"),
                    manifestDir,
                    PayloadDirectory: null,
                    DryRun: false));

            outcome.Succeeded.Should().BeTrue(string.Join(" | ", outcome.Errors));
            var outputWim = Path.Combine(output, "DesktopOps-PE-11PEX64.WIM");
            File.Exists(outputWim).Should().BeTrue();
            (File.GetAttributes(outputWim) & FileAttributes.ReadOnly).Should().Be(
                0,
                "ISO 复制出的 WIM 必须可写，否则 DISM 挂载拒绝访问");
            File.Exists(Path.Combine(output, "BOOT.SDI")).Should().BeTrue();
            outcome.Report.Should().NotBeNull();
            outcome.Report!.InjectedFiles.Should().Contain(item => item.TargetPath == "Windows\\hooks\\onBootFinished.cmd");
            outcome.Report!.OutputWimSha256.Should().NotBeNullOrEmpty();
            outcome.ReportFile.Should().NotBeNull();
            File.Exists(outcome.ReportFile).Should().BeTrue();
        }
        finally
        {
            File.SetAttributes(wimSource, FileAttributes.Normal);
            File.SetAttributes(sdiSource, FileAttributes.Normal);
        }
    }

    private static PeBuildOrchestrator CreateOrchestrator(string sourceRoot, string volumeLabel)
        => new(
            new FakeMounter(sourceRoot),
            new FirPeSourceProvider(),
            new PeWimBuilder(new FakeDismService()),
            logger: null,
            mountContextFactory: _ => new PeMountedSource(sourceRoot, volumeLabel));

    private sealed class FakeMounter(string rootPath) : IIsoMounter
    {
        public Task<IsoMountSession> MountAsync(string isoPath, CancellationToken cancellationToken = default)
            => Task.FromResult(new IsoMountSession(
                isoPath,
                rootPath.TrimEnd('\\') + ":",
                _ => Task.CompletedTask));
    }

    private static (string Iso, string SourceRoot, string ManifestDir) CreateFixture(TestWorkspace workspace)
    {
        var sourceRoot = workspace.CreateDirectory("iso");
        workspace.CreateFile("iso/BOOT/11PEX64.WIM", new string('w', 32));
        workspace.CreateFile("iso/BOOT/BOOT.SDI", new string('s', 8));
        workspace.CreateFile("iso/BOOT/BCD", "bcd");
        var iso = workspace.CreateFile("FirPE.iso", "fake-iso");
        var manifestDir = workspace.CreateDirectory("pe");
        workspace.CreateFile("pe/firpe.yaml", MinimalYaml());
        workspace.CreateFile("pe/assets/onBootFinished.cmd", "@echo off");
        return (iso, sourceRoot, manifestDir);
    }

    private static string MinimalYaml() => """
        schemaVersion: 1
        kind: pe.source
        metadata:
          id: firpe
          displayName: FirPE
          requiresApproval: true
        source:
          volumeLabelPattern: "(?i)^FIRPE"
          requiredFiles:
            - BOOT/11PEX64.WIM
            - BOOT/BOOT.SDI
            - BOOT/BCD
          wim:
            path: BOOT/11PEX64.WIM
            minBytes: 16
            index: 1
          extract:
            - BOOT/11PEX64.WIM
            - BOOT/BOOT.SDI
        injection:
          hookStage: onBootFinished
          hookAsset: assets/onBootFinished.cmd
          payloadTargetDir: "Program Files/DesktopOps"
        """;
}
