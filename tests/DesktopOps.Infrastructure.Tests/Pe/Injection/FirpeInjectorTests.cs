using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Imaging;
using DesktopOps.Infrastructure.Pe;
using DesktopOps.Infrastructure.Pe.Injection;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Pe.Injection;

public sealed class FirpeInjectorTests
{
    [Fact]
    public async Task Probe_DirectorySource_SkipsVolumeLabel_AndIsUsable()
    {
        using var workspace = new TestWorkspace();
        var fixture = CreateFixture(workspace);
        var injector = CreateInjector(fixture.SourceRoot);

        var result = await injector.ProbeAsync(
            new FirpeCarrierSource(FirpeCarrierKind.Directory, fixture.SourceRoot),
            fixture.ManifestDir);

        result.Usable.Should().BeTrue(result.Errors.Count > 0 ? result.Errors[0] : string.Empty);
        result.SourceFingerprint.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Probe_MissingRequiredFile_IsNotUsable()
    {
        using var workspace = new TestWorkspace();
        var fixture = CreateFixture(workspace);
        File.Delete(Path.Combine(fixture.SourceRoot, "BOOT", "BCD"));
        var injector = CreateInjector(fixture.SourceRoot);

        var result = await injector.ProbeAsync(
            new FirpeCarrierSource(FirpeCarrierKind.Directory, fixture.SourceRoot),
            fixture.ManifestDir);

        result.Usable.Should().BeFalse();
        result.Errors.Should().Contain(error => error.Contains("BCD"));
    }

    [Fact]
    public async Task Inject_DryRun_DoesNotProduceOutput()
    {
        using var workspace = new TestWorkspace();
        var fixture = CreateFixture(workspace);
        var output = Path.Combine(workspace.Root, "out");
        var injector = CreateInjector(fixture.SourceRoot);

        var outcome = await injector.InjectAsync(new InjectRequest(
            new FirpeCarrierSource(FirpeCarrierKind.Directory, fixture.SourceRoot),
            fixture.PayloadDir,
            fixture.ManifestDir,
            output,
            ReuseIfValid: true,
            DryRun: true));

        outcome.Status.Should().Be(InjectStatus.Injected);
        outcome.WimPath.Should().BeNull("dry-run 不产出 WIM");
        Directory.Exists(output).Should().BeFalse("dry-run 不写盘");
    }

    [Fact]
    public async Task Inject_FirstTime_InjectsAndWritesManifest()
    {
        using var workspace = new TestWorkspace();
        var fixture = CreateFixture(workspace);
        var output = Path.Combine(workspace.Root, "out");
        var injector = CreateInjector(fixture.SourceRoot);

        var outcome = await injector.InjectAsync(new InjectRequest(
            new FirpeCarrierSource(FirpeCarrierKind.Directory, fixture.SourceRoot),
            fixture.PayloadDir,
            fixture.ManifestDir,
            output,
            ReuseIfValid: true,
            DryRun: false));

        outcome.Status.Should().Be(InjectStatus.Injected);
        outcome.WimPath.Should().NotBeNull();
        outcome.SdiPath.Should().NotBeNull();
        File.Exists(outcome.WimPath!).Should().BeTrue();
        File.Exists(outcome.SdiPath!).Should().BeTrue();
        outcome.ManifestFile.Should().NotBeNull();
        File.Exists(outcome.ManifestFile!).Should().BeTrue();

        var manifest = InjectArtifactStore.TryLoadManifest(output, out var error);
        error.Should().BeNull();
        manifest.Should().NotBeNull();
        manifest!.HookStage.Should().Be("onBootFinished");
        manifest.InjectedFiles.Should().Contain(item => item.TargetPath == "Windows\\hooks\\onBootFinished.cmd");
        manifest.InjectedFiles.Should().Contain(item => item.TargetPath.Contains("Program Files\\DesktopOps"));
    }

    [Fact]
    public async Task Inject_SameFingerprint_IsReused()
    {
        using var workspace = new TestWorkspace();
        var fixture = CreateFixture(workspace);
        var output = Path.Combine(workspace.Root, "out");
        var injector = CreateInjector(fixture.SourceRoot);
        var request = new InjectRequest(
            new FirpeCarrierSource(FirpeCarrierKind.Directory, fixture.SourceRoot),
            fixture.PayloadDir,
            fixture.ManifestDir,
            output,
            ReuseIfValid: true,
            DryRun: false);

        var first = await injector.InjectAsync(request);
        var second = await injector.InjectAsync(request);

        first.Status.Should().Be(InjectStatus.Injected);
        second.Status.Should().Be(InjectStatus.Reused);
        second.WimPath.Should().Be(first.WimPath);
    }

    [Fact]
    public async Task Inject_PayloadChanged_Rebuilds()
    {
        using var workspace = new TestWorkspace();
        var fixture = CreateFixture(workspace);
        var output = Path.Combine(workspace.Root, "out");
        var injector = CreateInjector(fixture.SourceRoot);

        var first = await injector.InjectAsync(new InjectRequest(
            new FirpeCarrierSource(FirpeCarrierKind.Directory, fixture.SourceRoot),
            fixture.PayloadDir,
            fixture.ManifestDir,
            output,
            ReuseIfValid: true,
            DryRun: false));

        // 载荷变化 → 指纹变化 → 重建而非复用。
        workspace.CreateFile(Path.Combine(fixture.PayloadDir, "new.txt"), "changed");
        var second = await injector.InjectAsync(new InjectRequest(
            new FirpeCarrierSource(FirpeCarrierKind.Directory, fixture.SourceRoot),
            fixture.PayloadDir,
            fixture.ManifestDir,
            output,
            ReuseIfValid: true,
            DryRun: false));

        first.Status.Should().Be(InjectStatus.Injected);
        second.Status.Should().Be(InjectStatus.Injected);
        second.Fingerprint.Should().NotBe(first.Fingerprint);
    }

    [Fact]
    public async Task Rollback_RemovesProductsAndManifest()
    {
        using var workspace = new TestWorkspace();
        var fixture = CreateFixture(workspace);
        var output = Path.Combine(workspace.Root, "out");
        var injector = CreateInjector(fixture.SourceRoot);

        var outcome = await injector.InjectAsync(new InjectRequest(
            new FirpeCarrierSource(FirpeCarrierKind.Directory, fixture.SourceRoot),
            fixture.PayloadDir,
            fixture.ManifestDir,
            output,
            ReuseIfValid: true,
            DryRun: false));

        var wimPath = outcome.WimPath!;
        var sdiPath = outcome.SdiPath!;
        var manifestFile = outcome.ManifestFile!;
        File.Exists(wimPath).Should().BeTrue();
        File.Exists(manifestFile).Should().BeTrue();

        var rollback = await injector.RollbackAsync(manifestFile);

        rollback.Status.Should().Be(InjectStatus.Injected);
        File.Exists(wimPath).Should().BeFalse("回滚删除 WIM");
        File.Exists(sdiPath).Should().BeFalse("回滚删除 SDI");
        File.Exists(manifestFile).Should().BeFalse("回滚删除清单");
    }

    [Fact]
    public async Task Inject_CommitFailure_CleansUpOutput()
    {
        using var workspace = new TestWorkspace();
        var fixture = CreateFixture(workspace);
        var output = Path.Combine(workspace.Root, "out");
        var injector = new FirpeInjector(
            new FakeMounter(fixture.SourceRoot),
            new FirPeSourceProvider(),
            new PeWimBuilder(new FakeDismService { FailCommit = true }));

        var outcome = await injector.InjectAsync(new InjectRequest(
            new FirpeCarrierSource(FirpeCarrierKind.Directory, fixture.SourceRoot),
            fixture.PayloadDir,
            fixture.ManifestDir,
            output,
            ReuseIfValid: true,
            DryRun: false));

        outcome.Status.Should().Be(InjectStatus.Failed);
        File.Exists(Path.Combine(output, "DesktopOps-PE-11PEX64.WIM")).Should().BeFalse("失败后清理半成品 WIM");
        File.Exists(Path.Combine(output, "BOOT.SDI")).Should().BeFalse("失败后清理半成品 SDI");
        File.Exists(Path.Combine(output, "inject.manifest.json")).Should().BeFalse("失败后不写清单");
    }

    [Theory]
    [InlineData("F:")]
    [InlineData("F:\\")]
    public void ResolveMountRoot_Keeps_Drive_Colon(string letter)
    {
        FirpeInjector.ResolveMountRoot(letter).Should().Be("F:\\");
    }

    private static FirpeInjector CreateInjector(string sourceRoot)
        => new(
            new FakeMounter(sourceRoot),
            new FirPeSourceProvider(),
            new PeWimBuilder(new FakeDismService()));

    private sealed class FakeMounter(string rootPath) : IIsoMounter
    {
        public Task<IsoMountSession> MountAsync(string isoPath, CancellationToken cancellationToken = default)
            => Task.FromResult(new IsoMountSession(
                isoPath,
                rootPath.TrimEnd('\\') + ":",
                _ => Task.CompletedTask));
    }

    private sealed record Fixture(string SourceRoot, string ManifestDir, string PayloadDir);

    private static Fixture CreateFixture(TestWorkspace workspace)
    {
        var sourceRoot = workspace.CreateDirectory("firpe");
        workspace.CreateFile("firpe/BOOT/11PEX64.WIM", new string('w', 32));
        workspace.CreateFile("firpe/BOOT/BOOT.SDI", new string('s', 8));
        workspace.CreateFile("firpe/BOOT/BCD", "bcd");
        var manifestDir = workspace.CreateDirectory("pe");
        workspace.CreateFile("pe/firpe.yaml", MinimalYaml());
        workspace.CreateFile("pe/assets/onBootFinished.cmd", "@echo off");
        var payloadDir = workspace.CreateDirectory("payload");
        workspace.CreateFile("payload/tool.exe", "exe");
        return new Fixture(sourceRoot, manifestDir, payloadDir);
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
