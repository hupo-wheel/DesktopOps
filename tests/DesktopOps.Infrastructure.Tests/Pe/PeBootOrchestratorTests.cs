using DesktopOps.Infrastructure.Pe;
using DesktopOps.Infrastructure.Pe.Bcd;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Pe;

public sealed class PeBootOrchestratorTests
{
    private const string LoaderGuid = "{11111111-2222-3333-4444-555555555555}";
    private const string EfiLoader = @"\windows\system32\boot\winload.efi";
    private const string BiosLoader = @"\windows\system32\winload.exe";

    [Fact]
    public async Task Register_DryRun_Writes_Plan_But_No_Changes()
    {
        using var workspace = new TestWorkspace();
        var (wim, _, staging, artifacts) = CreateFixture(workspace);
        var bcd = new Mock<IBcdService>(MockBehavior.Strict);
        SetupEnumeration(bcd, BiosLoader, pendingSequence: null, ramdiskOptions: null);

        var orchestrator = new PeBootOrchestrator(bcd.Object);
        var outcome = await orchestrator.RegisterAsync(
            new PeBootRegisterRequest(wim, null, staging, artifacts, null, Apply: false, Force: false));

        outcome.Succeeded.Should().BeTrue();
        outcome.Plan.Should().NotBeNull();
        outcome.Plan!.Apply.Should().BeFalse();
        outcome.Plan.LoaderPath.Should().Be(BiosLoader);
        outcome.Report.Should().BeNull();
        outcome.PlanFile.Should().NotBeNull();
        File.Exists(outcome.PlanFile).Should().BeTrue();
        Directory.Exists(staging).Should().BeFalse("dry-run 不创建暂存目录");
    }

    [Fact]
    public async Task Register_Rejects_Pending_BootSequence_Without_Force()
    {
        using var workspace = new TestWorkspace();
        var (wim, _, staging, artifacts) = CreateFixture(workspace);
        var bcd = new Mock<IBcdService>(MockBehavior.Strict);
        SetupEnumeration(bcd, EfiLoader, pendingSequence: "{99999999-8888-7777-6666-555555555555}", ramdiskOptions: null);

        var orchestrator = new PeBootOrchestrator(bcd.Object);
        var outcome = await orchestrator.RegisterAsync(
            new PeBootRegisterRequest(wim, null, staging, artifacts, null, Apply: true, Force: false));

        outcome.Succeeded.Should().BeFalse();
        outcome.Plan.Should().BeNull();
        outcome.Errors.Should().ContainMatch("*已有待执行的一次性引导*");
    }

    [Fact]
    public async Task Register_Rejects_Foreign_RamdiskSdiPath_Without_Force()
    {
        using var workspace = new TestWorkspace();
        var (wim, _, staging, artifacts) = CreateFixture(workspace);
        var bcd = new Mock<IBcdService>(MockBehavior.Strict);
        SetupEnumeration(
            bcd,
            EfiLoader,
            pendingSequence: null,
            ramdiskOptions: Snapshot("{ramdiskoptions}", ("ramdisksdipath", @"\Other\BOOT.SDI")));

        var orchestrator = new PeBootOrchestrator(bcd.Object);
        var outcome = await orchestrator.RegisterAsync(
            new PeBootRegisterRequest(wim, null, staging, artifacts, null, Apply: true, Force: false));

        outcome.Succeeded.Should().BeFalse();
        outcome.Errors.Should().ContainMatch("*ramdisksdipath*");
    }

    [Fact]
    public async Task Register_Apply_Stages_Files_Writes_Bcd_And_Persists_State()
    {
        using var workspace = new TestWorkspace();
        var (wim, sdi, staging, artifacts) = CreateFixture(workspace);
        var written = new Dictionary<(string Identifier, string Element), string>();
        string? bootSequence = null;
        var bcd = new Mock<IBcdService>(MockBehavior.Strict);

        bcd.Setup(item => item.TryEnumObjectAsync("{current}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot("{current}", ("path", EfiLoader)));
        bcd.Setup(item => item.EnumAllRawAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(string.Empty);

        var bootManagerCalls = 0;
        bcd.Setup(item => item.TryEnumObjectAsync("{bootmgr}", It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (bootManagerCalls++ == 0)
                {
                    return Task.FromResult<BcdObjectSnapshot?>(Snapshot("{bootmgr}", ("device", "partition=C:")));
                }

                return Task.FromResult<BcdObjectSnapshot?>(Snapshot(
                    "{bootmgr}",
                    ("bootsequence", bootSequence ?? string.Empty)));
            });

        bcd.Setup(item => item.TryEnumObjectAsync("{ramdiskoptions}", It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult<BcdObjectSnapshot?>(null));
        bcd.Setup(item => item.CreateObjectAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        bcd.Setup(item => item.SetElementAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, CancellationToken>(
                (identifier, element, value, _) => written[(identifier, element)] = value)
            .Returns(Task.CompletedTask);
        bcd.Setup(item => item.CopyCurrentEntryAsync(
                PeBootOrchestrator.DefaultDescription, It.IsAny<CancellationToken>()))
            .ReturnsAsync(LoaderGuid);
        bcd.Setup(item => item.TryDeleteElementAsync(
                LoaderGuid, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        bcd.Setup(item => item.TryEnumObjectAsync(LoaderGuid, It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult<BcdObjectSnapshot?>(Snapshot(
                LoaderGuid,
                ("device", written[(LoaderGuid, "device")]),
                ("path", written[(LoaderGuid, "path")]),
                ("winpe", written[(LoaderGuid, "winpe")]))));
        bcd.Setup(item => item.SetBootSequenceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((identifier, _) => bootSequence = identifier)
            .Returns(Task.CompletedTask);

        var orchestrator = new PeBootOrchestrator(bcd.Object);
        var outcome = await orchestrator.RegisterAsync(
            new PeBootRegisterRequest(wim, null, staging, artifacts, null, Apply: true, Force: false));

        outcome.Succeeded.Should().BeTrue(string.Join(" | ", outcome.Errors));
        outcome.Report.Should().NotBeNull();
        outcome.Report!.LoaderGuid.Should().Be(LoaderGuid);
        File.Exists(outcome.ReportFile).Should().BeTrue();
        File.Exists(outcome.PlanFile).Should().BeTrue();

        File.Exists(Path.Combine(staging, Path.GetFileName(wim))).Should().BeTrue();
        File.Exists(Path.Combine(staging, Path.GetFileName(sdi))).Should().BeTrue();

        written[("{ramdiskoptions}", "ramdisksdidevice")]
            .Should().Be("partition=" + SystemRoot().TrimEnd('\\'));
        written[("{ramdiskoptions}", "ramdisksdipath")]
            .Should().Be(ExpectedSdiPath(staging));
        written[(LoaderGuid, "device")].Should().Be(ExpectedDevice(wim, staging));
        written[(LoaderGuid, "osdevice")].Should().Be(ExpectedDevice(wim, staging));
        written[(LoaderGuid, "path")].Should().Be(EfiLoader);
        written[(LoaderGuid, "winpe")].Should().Be("Yes");
        written[(LoaderGuid, "recoveryenabled")].Should().Be("No");
        bootSequence.Should().Be(LoaderGuid);

        var state = PeBootArtifactStore.TryReadState(artifacts);
        state.Should().NotBeNull();
        state!.LoaderGuid.Should().Be(LoaderGuid);
        state.RamdiskOptionsCreatedByUs.Should().BeTrue();
        state.StagingDirectory.Should().Be(staging);
    }

    [Fact]
    public async Task Register_Failure_Cleans_Up_Created_Objects()
    {
        using var workspace = new TestWorkspace();
        var (wim, _, staging, artifacts) = CreateFixture(workspace);
        var bcd = new Mock<IBcdService>(MockBehavior.Strict);

        bcd.Setup(item => item.TryEnumObjectAsync("{current}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot("{current}", ("path", EfiLoader)));
        bcd.Setup(item => item.EnumAllRawAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(string.Empty);
        bcd.Setup(item => item.TryEnumObjectAsync("{bootmgr}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot("{bootmgr}", ("device", "partition=C:")));
        bcd.Setup(item => item.TryEnumObjectAsync("{ramdiskoptions}", It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult<BcdObjectSnapshot?>(null));
        bcd.Setup(item => item.CreateObjectAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        bcd.Setup(item => item.SetElementAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        bcd.Setup(item => item.SetElementAsync(
                LoaderGuid, "winpe", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BcdException("winpe 设置失败", 1, string.Empty, "模拟失败"));
        bcd.Setup(item => item.CopyCurrentEntryAsync(
                PeBootOrchestrator.DefaultDescription, It.IsAny<CancellationToken>()))
            .ReturnsAsync(LoaderGuid);
        bcd.Setup(item => item.DeleteObjectAsync(
                It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var orchestrator = new PeBootOrchestrator(bcd.Object);
        var outcome = await orchestrator.RegisterAsync(
            new PeBootRegisterRequest(wim, null, staging, artifacts, null, Apply: true, Force: false));

        outcome.Succeeded.Should().BeFalse();
        outcome.Errors.Should().ContainMatch("*winpe 设置失败*");
        outcome.Report.Should().BeNull();
        bcd.Verify(
            item => item.DeleteObjectAsync(LoaderGuid, true, It.IsAny<CancellationToken>()),
            Times.Once);
        bcd.Verify(
            item => item.DeleteObjectAsync("{ramdiskoptions}", true, It.IsAny<CancellationToken>()),
            Times.Once);
        PeBootArtifactStore.TryReadState(artifacts).Should().BeNull();
    }

    [Fact]
    public async Task Register_Reuses_Entry_Matched_By_Description()
    {
        using var workspace = new TestWorkspace();
        var (wim, _, staging, artifacts) = CreateFixture(workspace);
        var written = new Dictionary<(string Identifier, string Element), string>();
        var existing = "{33333333-4444-5555-6666-777777777777}";
        var enumAll = $"""
            已存在对象
            标识符                  {existing}
            description             {PeBootOrchestrator.DefaultDescription}
            """;
        var bcd = new Mock<IBcdService>(MockBehavior.Strict);

        bcd.Setup(item => item.TryEnumObjectAsync("{current}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot("{current}", ("path", EfiLoader)));
        bcd.Setup(item => item.EnumAllRawAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(enumAll);
        var bootManagerCalls = 0;
        bcd.Setup(item => item.TryEnumObjectAsync("{bootmgr}", It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (bootManagerCalls++ == 0)
                {
                    return Task.FromResult<BcdObjectSnapshot?>(Snapshot("{bootmgr}", ("device", "partition=C:")));
                }

                return Task.FromResult<BcdObjectSnapshot?>(Snapshot("{bootmgr}", ("bootsequence", existing)));
            });
        bcd.Setup(item => item.TryEnumObjectAsync("{ramdiskoptions}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot("{ramdiskoptions}", ("ramdisksdipath", ExpectedSdiPath(staging))));
        bcd.Setup(item => item.SetElementAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, CancellationToken>(
                (identifier, element, value, _) => written[(identifier, element)] = value)
            .Returns(Task.CompletedTask);
        bcd.Setup(item => item.TryDeleteElementAsync(
                existing, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        bcd.Setup(item => item.TryEnumObjectAsync(existing, It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult<BcdObjectSnapshot?>(Snapshot(
                existing,
                ("device", written[(existing, "device")]),
                ("path", written[(existing, "path")]),
                ("winpe", written[(existing, "winpe")]))));
        bcd.Setup(item => item.SetBootSequenceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var orchestrator = new PeBootOrchestrator(bcd.Object);
        var outcome = await orchestrator.RegisterAsync(
            new PeBootRegisterRequest(wim, null, staging, artifacts, null, Apply: true, Force: false));

        outcome.Succeeded.Should().BeTrue(string.Join(" | ", outcome.Errors));
        outcome.Report!.LoaderGuid.Should().Be(existing);
        bcd.Verify(
            item => item.CopyCurrentEntryAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        bcd.Verify(
            item => item.CreateObjectAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        var state = PeBootArtifactStore.TryReadState(artifacts);
        state!.RamdiskOptionsCreatedByUs.Should().BeFalse();
    }

    [Fact]
    public async Task Unregister_Apply_Cleans_Owned_Assets_And_Keeps_Custom_Staging()
    {
        using var workspace = new TestWorkspace();
        var staging = workspace.CreateDirectory("stage");
        workspace.CreateFile("stage/PE.WIM", "wim");
        var artifacts = workspace.CreateDirectory("artifacts");
        PeBootArtifactStore.SaveState(artifacts, new PeBootStateRecord
        {
            LoaderGuid = LoaderGuid,
            Description = PeBootOrchestrator.DefaultDescription,
            RamdiskOptionsCreatedByUs = true,
            StagingDirectory = staging,
            RegisteredAtUtc = DateTimeOffset.UtcNow
        });

        var bcd = new Mock<IBcdService>(MockBehavior.Strict);
        bcd.Setup(item => item.EnumAllRawAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(string.Empty);
        bcd.Setup(item => item.TryEnumObjectAsync(LoaderGuid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot(LoaderGuid, ("path", EfiLoader)));
        var bootManagerCalls = 0;
        bcd.Setup(item => item.TryEnumObjectAsync("{bootmgr}", It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (bootManagerCalls++ == 0)
                {
                    return Task.FromResult<BcdObjectSnapshot?>(Snapshot(
                        "{bootmgr}", ("bootsequence", LoaderGuid)));
                }

                return Task.FromResult<BcdObjectSnapshot?>(Snapshot(
                    "{bootmgr}", ("device", "partition=C:")));
            });
        bcd.Setup(item => item.TryEnumObjectAsync("{ramdiskoptions}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot("{ramdiskoptions}", ("ramdisksdipath", ExpectedSdiPath(staging))));
        bcd.Setup(item => item.TryDeleteElementAsync(
                "{bootmgr}", "bootsequence", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        bcd.Setup(item => item.DeleteObjectAsync(
                It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var orchestrator = new PeBootOrchestrator(bcd.Object);
        var outcome = await orchestrator.UnregisterAsync(
            new PeBootUnregisterRequest(artifacts, Apply: true));

        outcome.Succeeded.Should().BeTrue(string.Join(" | ", outcome.Errors));
        outcome.Report.Should().NotBeNull();
        bcd.Verify(
            item => item.TryDeleteElementAsync("{bootmgr}", "bootsequence", It.IsAny<CancellationToken>()),
            Times.Once);
        bcd.Verify(
            item => item.DeleteObjectAsync(LoaderGuid, true, It.IsAny<CancellationToken>()),
            Times.Once);
        bcd.Verify(
            item => item.DeleteObjectAsync("{ramdiskoptions}", true, It.IsAny<CancellationToken>()),
            Times.Once);
        Directory.Exists(staging).Should().BeTrue("非默认暂存目录白名单外保留");
        PeBootArtifactStore.TryReadState(artifacts).Should().BeNull();
    }

    [Fact]
    public async Task Unregister_DryRun_Changes_Nothing()
    {
        using var workspace = new TestWorkspace();
        var staging = workspace.CreateDirectory("stage");
        workspace.CreateFile("stage/PE.WIM", "wim");
        var artifacts = workspace.CreateDirectory("artifacts");
        PeBootArtifactStore.SaveState(artifacts, new PeBootStateRecord
        {
            LoaderGuid = LoaderGuid,
            Description = PeBootOrchestrator.DefaultDescription,
            RamdiskOptionsCreatedByUs = true,
            StagingDirectory = staging,
            RegisteredAtUtc = DateTimeOffset.UtcNow
        });

        var bcd = new Mock<IBcdService>(MockBehavior.Strict);
        bcd.Setup(item => item.EnumAllRawAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(string.Empty);
        bcd.Setup(item => item.TryEnumObjectAsync(LoaderGuid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot(LoaderGuid, ("path", EfiLoader)));
        bcd.Setup(item => item.TryEnumObjectAsync("{bootmgr}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot("{bootmgr}", ("bootsequence", LoaderGuid)));

        var orchestrator = new PeBootOrchestrator(bcd.Object);
        var outcome = await orchestrator.UnregisterAsync(
            new PeBootUnregisterRequest(artifacts, Apply: false));

        outcome.Succeeded.Should().BeTrue();
        outcome.Plan.Should().NotBeNull();
        outcome.Plan!.Actions.Should().Contain(action => action.Kind == "delete-loader");
        outcome.Report.Should().BeNull();
        Directory.Exists(staging).Should().BeTrue();
        PeBootArtifactStore.TryReadState(artifacts).Should().NotBeNull();
    }

    [Fact]
    public async Task Status_Reports_Staging_Loader_Pending_And_Hook_Result()
    {
        using var workspace = new TestWorkspace();
        var staging = workspace.CreateDirectory("stage");
        workspace.CreateFile("stage/PE.WIM", "wim");
        workspace.CreateFile("stage/hook-result.log", "stage=onBootFinished drive=C probe-mode hook=done");
        var artifacts = workspace.CreateDirectory("artifacts");
        PeBootArtifactStore.SaveState(artifacts, new PeBootStateRecord
        {
            LoaderGuid = LoaderGuid,
            Description = PeBootOrchestrator.DefaultDescription,
            RamdiskOptionsCreatedByUs = false,
            StagingDirectory = staging,
            RegisteredAtUtc = DateTimeOffset.UtcNow
        });

        var bcd = new Mock<IBcdService>(MockBehavior.Strict);
        bcd.Setup(item => item.EnumAllRawAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(string.Empty);
        bcd.Setup(item => item.TryEnumObjectAsync(LoaderGuid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot(LoaderGuid, ("path", EfiLoader)));
        bcd.Setup(item => item.TryEnumObjectAsync("{bootmgr}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot("{bootmgr}", ("bootsequence", LoaderGuid)));
        bcd.Setup(item => item.TryEnumObjectAsync("{ramdiskoptions}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot("{ramdiskoptions}", ("ramdisksdipath", ExpectedSdiPath(staging))));

        var orchestrator = new PeBootOrchestrator(bcd.Object);
        var status = await orchestrator.GetStatusAsync(artifacts);

        status.StagingExists.Should().BeTrue();
        status.StagedFiles.Should().Contain(file => file.Name == "PE.WIM");
        status.LoaderEntryExists.Should().BeTrue();
        status.LoaderGuid.Should().Be(LoaderGuid);
        status.PendingBootSequence.Should().Be(LoaderGuid);
        status.RamdiskOptionsExists.Should().BeTrue();
        status.HookResult.Should().Contain("hook=done");
    }

    [Fact]
    public async Task Status_Reads_Gbk_Hook_Result_When_Not_Utf8()
    {
        using var workspace = new TestWorkspace();
        var staging = workspace.CreateDirectory("stage");
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var gbkLine = "2026/12/13 周日 18:29:00.37 stage=onBootFinished drive=C probe-mode hook=done";
        File.WriteAllBytes(
            Path.Combine(staging, "hook-result.log"),
            System.Text.Encoding.GetEncoding(936).GetBytes(gbkLine));
        var artifacts = workspace.CreateDirectory("artifacts");
        PeBootArtifactStore.SaveState(artifacts, new PeBootStateRecord
        {
            LoaderGuid = LoaderGuid,
            Description = PeBootOrchestrator.DefaultDescription,
            RamdiskOptionsCreatedByUs = false,
            StagingDirectory = staging,
            RegisteredAtUtc = DateTimeOffset.UtcNow
        });

        var bcd = new Mock<IBcdService>(MockBehavior.Strict);
        bcd.Setup(item => item.EnumAllRawAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(string.Empty);
        bcd.Setup(item => item.TryEnumObjectAsync(LoaderGuid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot(LoaderGuid, ("path", EfiLoader)));
        bcd.Setup(item => item.TryEnumObjectAsync("{bootmgr}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot("{bootmgr}", ("device", "partition=C:")));
        bcd.Setup(item => item.TryEnumObjectAsync("{ramdiskoptions}", It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult<BcdObjectSnapshot?>(null));

        var orchestrator = new PeBootOrchestrator(bcd.Object);
        var status = await orchestrator.GetStatusAsync(artifacts);

        status.HookResult.Should().Contain("周日");
        status.HookResult.Should().Contain("hook=done");
    }

    private static (string Wim, string Sdi, string Staging, string Artifacts) CreateFixture(
        TestWorkspace workspace)
    {
        var wim = workspace.CreateFile("source/DesktopOps-PE.WIM", "wim-bytes");
        var sdi = workspace.CreateFile("source/BOOT.SDI", "sdi-bytes");
        var staging = Path.Combine(workspace.Root, "stage");
        var artifacts = workspace.CreateDirectory("artifacts");
        return (wim, sdi, staging, artifacts);
    }

    private static void SetupEnumeration(
        Mock<IBcdService> bcd,
        string currentLoaderPath,
        string? pendingSequence,
        BcdObjectSnapshot? ramdiskOptions)
    {
        bcd.Setup(item => item.TryEnumObjectAsync("{current}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot("{current}", ("path", currentLoaderPath)));
        bcd.Setup(item => item.EnumAllRawAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(string.Empty);
        bcd.Setup(item => item.TryEnumObjectAsync("{bootmgr}", It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult<BcdObjectSnapshot?>(pendingSequence is null
                ? Snapshot("{bootmgr}", ("device", "partition=C:"))
                : Snapshot("{bootmgr}", ("bootsequence", pendingSequence))));
        bcd.Setup(item => item.TryEnumObjectAsync("{ramdiskoptions}", It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(ramdiskOptions));
    }

    private static BcdObjectSnapshot Snapshot(string identifier, params (string Name, string Value)[] elements)
        => new(
            identifier,
            identifier + " raw",
            elements.ToDictionary(
                item => item.Name,
                item => item.Value,
                StringComparer.OrdinalIgnoreCase));

    private static string SystemRoot()
        => Path.GetPathRoot(Path.GetFullPath(Environment.SystemDirectory))!;

    private static string StagingRelative(string staging)
        => staging[SystemRoot().Length..]
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Replace('/', '\\');

    private static string ExpectedSdiPath(string staging)
        => "\\" + StagingRelative(staging) + "\\BOOT.SDI";

    private static string ExpectedDevice(string wim, string staging)
        => "ramdisk=[" + SystemRoot()[..2] + "]\\" + StagingRelative(staging)
            + "\\" + Path.GetFileName(wim) + ",{ramdiskoptions}";
}
