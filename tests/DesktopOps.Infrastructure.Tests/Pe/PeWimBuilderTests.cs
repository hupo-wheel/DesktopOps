using DesktopOps.Infrastructure.Dism;
using DesktopOps.Infrastructure.Pe;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Pe;

public sealed class PeWimBuilderTests
{
    private static readonly DismExecutionOptions Mutating = new(DryRun: false, AllowMutatingOperations: true);

    [Fact]
    public async Task Build_Injects_Hook_And_Payload_Then_Commits()
    {
        using var workspace = new TestWorkspace();
        var plan = CreatePlan(workspace);
        var dism = new FakeDismService();
        var builder = new PeWimBuilder(dism);

        var report = await builder.BuildAsync(plan, Mutating);

        report.PlanId.Should().Be(plan.PlanId);
        report.InjectedFiles.Should().HaveCount(2);
        report.InjectedFiles[0].TargetPath.Should().Be("Windows\\hooks\\onBootFinished.cmd");
        report.InjectedFiles[0].Sha256.Should().HaveLength(64);
        report.InjectedFiles[1].TargetPath.Should().Be("Program Files\\DesktopOps (2 files)");
        report.OutputWimSha256.Should().HaveLength(64);
        report.OutputWimBytes.Should().Be(new FileInfo(plan.OutputWimPath).Length);

        var mount = Path.Combine(plan.OutputDirectory, ".mount-" + plan.PlanId);
        File.Exists(Path.Combine(mount, "Windows", "hooks", "onBootFinished.cmd")).Should().BeTrue();
        File.Exists(Path.Combine(mount, "Program Files", "DesktopOps", "DesktopOps.Cli.exe")).Should().BeTrue();
        File.Exists(Path.Combine(mount, "Program Files", "DesktopOps", "sub", "data.txt")).Should().BeTrue();
        dism.UnmountCommitCalls.Should().Equal(true);
    }

    [Fact]
    public async Task Build_Throws_When_Mount_Fails_Without_Unmount()
    {
        using var workspace = new TestWorkspace();
        var plan = CreatePlan(workspace);
        var dism = new FakeDismService { FailMount = true };
        var builder = new PeWimBuilder(dism);

        var action = () => builder.BuildAsync(plan, Mutating);

        await action.Should().ThrowAsync<DismException>().WithMessage("*挂载失败*");
        dism.UnmountCommitCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Build_Discards_When_Commit_Fails()
    {
        using var workspace = new TestWorkspace();
        var plan = CreatePlan(workspace);
        var dism = new FakeDismService { FailCommit = true };
        var builder = new PeWimBuilder(dism);

        var action = () => builder.BuildAsync(plan, Mutating);

        await action.Should().ThrowAsync<DismException>().WithMessage("*提交失败*");
        dism.UnmountCommitCalls.Should().Equal(true, false);
    }

    [Fact]
    public async Task Build_Rejects_DryRun_Options()
    {
        using var workspace = new TestWorkspace();
        var plan = CreatePlan(workspace);
        var builder = new PeWimBuilder(new FakeDismService());

        var action = () => builder.BuildAsync(plan, new DismExecutionOptions(DryRun: true));

        await action.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Build_CleansUp_Stale_Mount_Directory()
    {
        using var workspace = new TestWorkspace();
        var plan = CreatePlan(workspace);
        var dism = new FakeDismService();
        var builder = new PeWimBuilder(dism);

        // 预置非空残留挂载目录（模拟上次中断/断电）。
        var mount = Path.Combine(plan.OutputDirectory, ".mount-" + plan.PlanId);
        Directory.CreateDirectory(mount);
        File.WriteAllText(Path.Combine(mount, "stale.txt"), "leftover");

        var report = await builder.BuildAsync(plan, Mutating);

        // 残留被清理后重新挂载注入成功，而非抛「挂载目录非空」。
        report.InjectedFiles.Should().NotBeEmpty();
        dism.UnmountCommitCalls.Should().Equal(false, true);
    }

    private static PeBuildPlan CreatePlan(TestWorkspace workspace)
    {
        var output = workspace.CreateDirectory("out");
        var wim = workspace.CreateFile("out/DesktopOps-PE-11PEX64.WIM", "wim-bytes");
        var sdi = workspace.CreateFile("out/BOOT.SDI", "sdi");
        var hook = workspace.CreateFile("assets/onBootFinished.cmd", "@echo off");
        workspace.CreateFile("payload/DesktopOps.Cli.exe", "exe");
        workspace.CreateFile("payload/sub/data.txt", "data");
        var payload = Path.Combine(workspace.Root, "payload");

        return new PeBuildPlan
        {
            PlanId = "firpe-build-test",
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            ProviderId = "firpe",
            SourceIsoPath = Path.Combine(workspace.Root, "FirPE.iso"),
            SourceVolumeLabel = "FIRPE_V2.1.1",
            OutputDirectory = output,
            OutputWimPath = wim,
            OutputSdiPath = sdi,
            WimIndex = 1,
            SourceWimBytes = new FileInfo(wim).Length,
            Extractions =
            [
                new PeExtractRecord("BOOT/11PEX64.WIM", "DesktopOps-PE-11PEX64.WIM", new FileInfo(wim).Length)
            ],
            Injections =
            [
                new PeInjectionRecord("hook", hook, "Windows\\hooks\\onBootFinished.cmd"),
                new PeInjectionRecord("payload", payload, "Program Files\\DesktopOps")
            ],
            DryRun = false
        };
    }
}
