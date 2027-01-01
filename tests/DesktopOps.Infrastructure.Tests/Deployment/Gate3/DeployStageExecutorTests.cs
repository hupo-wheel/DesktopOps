using System.Globalization;
using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Security;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Deployment.Gate3;

[Collection("StageExecutorSerial")]
public sealed class DeployStageExecutorTests
{
    private const string ExpectedToken = "DEPLOY-R-0-3-WINDOWS-63";

    private static readonly DateTimeOffset Clock =
        DateTimeOffset.Parse("2026-12-09T10:00:00+08:00", CultureInfo.InvariantCulture);

    private const string DiskpartVerifyEcho = """
        磁盘 0 现在是所选磁盘。

        分区 3 现在是所选分区。

        分区 1 现在是所选分区。

        """;

    private sealed class FakeProbe(bool isPe, bool elevated, DeployBootMode? firmware = DeployBootMode.Uefi)
        : IEnvironmentProbe
    {
        public Task<bool> IsWinPeAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(isPe);

        public Task<bool> IsElevatedAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(elevated);

        public Task<DeployBootMode?> GetFirmwareBootModeAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(firmware);
    }

    private static StageExecutionOptions DryRunOptions() => new();

    // 显式给不存在的介质根：避免宿主机真实介质（如 D:\sources）被自动探测后让 <MEDIA_ROOT> 占位渲染随环境漂移。
    private static string NoMediaRoot()
        => Path.Combine(Path.GetTempPath(), "desktopops-no-media-" + Guid.NewGuid().ToString("N"));

    private static StageExecutionOptions RealOptions() => new() { DryRun = false, AllowMutatingOperations = true };

    private static readonly Lazy<BcdApprovalTestKey> SharedBcdKey = new(() => new BcdApprovalTestKey());

    private static readonly Lazy<string> TrustRoot = new(() =>
    {
        var root = Path.Combine(Path.GetTempPath(), "DesktopOps.Tests", "bcd-trust-" + Guid.NewGuid().ToString("N"));
        SharedBcdKey.Value.WriteTrustFile(root);
        return root;
    });

    private static string NewLedgerPath()
    {
        var directory = Path.Combine(Path.GetTempPath(), "DesktopOps.Tests", "ledgers");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json");
    }

    private static DeployStageRequest SignRequest(DeployStageRequest request, DateTimeOffset? issuedAtUtc = null)
    {
        var esp = request.BootMode == DeployBootMode.Legacy || request.EspPartitionNumber <= 0
            ? (int?)null
            : request.EspPartitionNumber;
        var bootMode = request.BootMode switch
        {
            DeployBootMode.Auto => BcdBootMode.Auto,
            DeployBootMode.Uefi => BcdBootMode.Uefi,
            DeployBootMode.Legacy => BcdBootMode.Legacy,
            _ => throw new ArgumentOutOfRangeException(nameof(request))
        };
        var context = new BcdApprovalContext(
            new string('a', 64),
            "stage-test-job",
            request.DiskNumber,
            request.WindowsPartitionNumber,
            esp,
            bootMode);
        return request with
        {
            BcdToken = SharedBcdKey.Value.Sign(context, issuedAtUtc ?? Clock),
            BcdApprovalContext = context,
            BcdTrustPublicKeyPath = BcdTrustAnchorStore.GetStagedTrustPath(TrustRoot.Value)
        };
    }

    private static DeployStageRequest Request(
        string templatesRoot,
        string mediaRoot = "",
        string? confirmToken = ExpectedToken,
        string? bcdToken = "auto",
        string? unattendPath = null)
    {
        var request = new DeployStageRequest
        {
            MediaRoot = mediaRoot,
            DiskNumber = 0,
            WindowsPartitionNumber = 3,
            EspPartitionNumber = 1,
            WindowsCapacityGb = 63,
            Discriminator = "WINDOWS",
            InstallIndex = 2,
            ConfirmToken = confirmToken,
            TemplatesRoot = templatesRoot,
            UnattendPathOverride = unattendPath,
            BcdConsumptionLedgerPathOverride = NewLedgerPath()
        };
        if (bcdToken is null)
        {
            return request;
        }

        var signed = SignRequest(request);
        return bcdToken == "auto" ? signed : signed with { BcdToken = bcdToken };
    }

    private static DeployStageExecutor CreateExecutor(
        Mock<IProcessRunner> runner,
        bool isPe = true,
        bool elevated = true,
        Func<string, bool>? rootExists = null,
        DeployBootMode? firmware = DeployBootMode.Uefi)
        => new(runner.Object, new FakeProbe(isPe, elevated, firmware), () => Clock, rootExists);

    [Fact]
    public async Task DryRun_Renders_Full_Chain_And_Listens_To_WinRE_Guards()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var report = await CreateExecutor(runner)
            .RunAsync(Request(FindTemplatesRoot(), NoMediaRoot()), DryRunOptions());

        report.Stage.Should().Be("deploy");
        report.DryRun.Should().BeTrue();
        report.Blocked.Should().BeFalse();
        report.ExitCode.Should().Be(0);
        report.Steps.Select(step => step.StepId).Should().Equal(
            "D00.firmware",
            "D01.wpeinit", "D02.share", "D03.assign-letters", "D04.env-check", "D05.elevation-check",
            "D06.confirm-tokens", "D07.verify-layout", "D08.format", "D09.apply-image",
            "D09b.drivers", "D09c.packages", "D09d.bcd-approval-consume", "D09e.clear-esp-bcd",
            "D10.bcdboot", "D11.feature", "D12.unattend", "D13.cache-cleanup");
        report.Steps.Single(step => step.StepId == "D00.firmware").Message.Should().Contain("UEFI");
        report.Steps.Single(step => step.StepId == "D01.wpeinit").Message.Should().Contain("跳过");
        report.Steps.Single(step => step.StepId == "D02.share").Message.Should().Contain("跳过");
        report.Steps.Single(step => step.StepId == "D02.share").CommandLine
            .Should().Contain(@"\\172.16.20.1\VM_Share").And.Contain("Z:");
        report.Steps.Single(step => step.StepId == "D03.assign-letters").Detail
            .Should().Contain("assign letter=W").And.Contain("assign letter=S");
        report.Steps.Single(step => step.StepId == "D08.format").Detail
            .Should().Contain("format fs=ntfs quick label=\"WINDOWS\"");
        report.Steps.Single(step => step.StepId == "D09.apply-image").CommandLine
            .Should().Contain("/Apply-Image").And.Contain("/Index:2").And.Contain("/ApplyDir:W:\\")
            .And.Contain("<MEDIA_ROOT>");
        report.Steps.Single(step => step.StepId == "D10.bcdboot").CommandLine
            .Should().Contain(@"/s S:").And.Contain("/f UEFI").And.Contain("/l zh-cn");
        report.Steps.Single(step => step.StepId == "D11.feature").CommandLine
            .Should().Contain("/LimitAccess").And.Contain("/FeatureName:NetFx3");
        report.Steps.Single(step => step.StepId == "D12.unattend").Detail
            .Should().Contain("JoinWorkgroup").And.Contain("China Standard Time").And.Contain("ComputerName>*");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DryRun_NonPe_Blocks_With_Code3_But_Keeps_Rendering()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var report = await CreateExecutor(runner, isPe: false)
            .RunAsync(Request(FindTemplatesRoot()), DryRunOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(3);
        report.Steps.Single(step => step.StepId == "D04.env-check").Outcome.Should().Be(StageStepOutcome.Blocked);
        report.Steps[^1].StepId.Should().Be("D13.cache-cleanup");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DryRun_NonElevated_Blocks_With_Code2()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var report = await CreateExecutor(runner, elevated: false)
            .RunAsync(Request(FindTemplatesRoot()), DryRunOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(2);
        report.Steps.Single(step => step.StepId == "D05.elevation-check").Outcome.Should().Be(StageStepOutcome.Blocked);
    }

    [Fact]
    public async Task DryRun_Missing_Tokens_Is_NotEvaluated_Not_Blocked()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var report = await CreateExecutor(runner)
            .RunAsync(Request(FindTemplatesRoot(), confirmToken: null, bcdToken: null), DryRunOptions());

        report.Blocked.Should().BeFalse();
        report.ExitCode.Should().Be(0);
        var tokenStep = report.Steps.Single(step => step.StepId == "D06.confirm-tokens");
        tokenStep.Outcome.Should().Be(StageStepOutcome.NotEvaluated);
        tokenStep.Message.Should().Contain(ExpectedToken).And.Contain("BCDSIG-v1");
    }

    [Fact]
    public async Task DryRun_Wrong_Token_Blocks_With_Code2()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var report = await CreateExecutor(runner)
            .RunAsync(Request(FindTemplatesRoot(), confirmToken: "DEPLOY-R-0-3-WINDOWS-99"), DryRunOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(2);
        report.Steps.Single(step => step.StepId == "D06.confirm-tokens").Outcome.Should().Be(StageStepOutcome.Blocked);
    }

    [Fact]
    public async Task DryRun_Legacy_Firmware_Renders_Mbr_Chain()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var report = await CreateExecutor(runner, firmware: DeployBootMode.Legacy)
            .RunAsync(Request(FindTemplatesRoot(), NoMediaRoot()), DryRunOptions());

        report.Blocked.Should().BeFalse();
        report.ExitCode.Should().Be(0);
        report.Steps.Single(step => step.StepId == "D00.firmware").Message
            .Should().Contain("Legacy BIOS").And.Contain("MBR");
        var assign = report.Steps.Single(step => step.StepId == "D03.assign-letters");
        assign.Detail.Should().Contain("assign letter=W").And.NotContain("letter=S");
        var verify = report.Steps.Single(step => step.StepId == "D07.verify-layout");
        verify.Detail.Should().Contain("select partition 3").And.NotContain("select partition 1");
        report.Steps.Single(step => step.StepId == "D08.format").Detail!
            .Split('\n').Select(line => line.Trim()).Should().Contain("active");
        report.Steps.Single(step => step.StepId == "D10.bcdboot").CommandLine
            .Should().Contain(@"/s W:").And.Contain("/f BIOS").And.NotContain("/f UEFI");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DryRun_Explicit_BootMode_Skips_Firmware_Probe()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var request = SignRequest(Request(FindTemplatesRoot(), NoMediaRoot()) with
        {
            BootMode = DeployBootMode.Legacy,
            EspPartitionNumber = 0
        });

        var report = await CreateExecutor(runner, firmware: null).RunAsync(request, DryRunOptions());

        report.Blocked.Should().BeFalse();
        report.ExitCode.Should().Be(0);
        report.Steps.Single(step => step.StepId == "D00.firmware").Message.Should().Contain("显式指定");
        report.Steps.Single(step => step.StepId == "D10.bcdboot").CommandLine.Should().Contain("/f BIOS");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DryRun_Uefi_Without_Esp_Is_Blocked_With_Guard()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var request = Request(FindTemplatesRoot(), NoMediaRoot()) with { EspPartitionNumber = 0 };

        var report = await CreateExecutor(runner).RunAsync(request, DryRunOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(2);
        var firmware = report.Steps.Single(step => step.StepId == "D00.firmware");
        firmware.Outcome.Should().Be(StageStepOutcome.Blocked);
        firmware.Message.Should().Contain("--esp-partition");
    }

    [Fact]
    public async Task Real_Auto_Unknown_Firmware_Blocks_Before_Any_Process()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var report = await CreateExecutor(runner, firmware: null)
            .RunAsync(Request(FindTemplatesRoot()), RealOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(2);
        report.Steps.Select(step => step.StepId).Should().Equal(
            "G01.preflight-pe", "G02.preflight-elevation", "G03.preflight-tokens", "D00.firmware");
        report.Steps[^1].Outcome.Should().Be(StageStepOutcome.Blocked);
        report.Steps[^1].Message.Should().Contain("--boot-mode");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Real_Legacy_Firmware_Uses_Bios_Bcdboot_Without_Esp()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateFile(@"media\sources\install.wim", "wim");
        workspace.CreateDirectory(@"media\sources\sxs");
        var mediaRoot = Path.Combine(workspace.Root, "media");
        var unattendPath = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var requests = new List<ProcessRequest>();
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                if (request.FileName == "net.exe" && request.Arguments.Count == 2)
                {
                    return new ProcessResult(
                        2, string.Empty, "The network connection could not be found.", TimeSpan.Zero);
                }

                return new ProcessResult(
                    0,
                    request.FileName == "diskpart.exe" ? DiskpartVerifyEcho : string.Empty,
                    string.Empty,
                    TimeSpan.Zero);
            });
        var request = SignRequest(Request(FindTemplatesRoot(), mediaRoot, unattendPath: unattendPath) with
        {
            BootMode = DeployBootMode.Legacy,
            EspPartitionNumber = 0
        });

        var report = await CreateExecutor(runner, rootExists: _ => false, firmware: DeployBootMode.Legacy)
            .RunAsync(request, RealOptions());

        report.Blocked.Should().BeFalse();
        report.ExitCode.Should().Be(0);
        report.Steps.Single(step => step.StepId == "D07.verify-layout").Outcome
            .Should().Be(StageStepOutcome.Executed);
        var bcdboot = requests.Single(item => item.FileName == "bcdboot.exe");
        bcdboot.Arguments.Should().Contain(@"W:\Windows").And.Contain("/s").And.Contain("W:")
            .And.Contain("/f").And.Contain("BIOS").And.NotContain("S:").And.NotContain("UEFI");
    }

    [Fact]
    public async Task DryRun_Invokes_StepCompleted_For_Recorded_Steps()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var observed = new List<StageStepResult>();
        var options = new StageExecutionOptions { StepCompleted = observed.Add };

        var report = await CreateExecutor(runner)
            .RunAsync(Request(FindTemplatesRoot(), NoMediaRoot()), options);

        observed.Select(step => step.StepId).Should().Equal(report.Steps.Select(step => step.StepId));
        observed.Should().NotBeEmpty();
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DryRun_Invokes_StepStarted_Before_StepCompleted()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var events = new List<string>();
        var options = new StageExecutionOptions
        {
            StepStarted = (stepId, _) => events.Add("start:" + stepId),
            StepCompleted = step => events.Add("done:" + step.StepId)
        };

        var report = await CreateExecutor(runner)
            .RunAsync(Request(FindTemplatesRoot(), NoMediaRoot()), options);

        var started = events.Where(item => item.StartsWith("start:", StringComparison.Ordinal))
            .Select(item => item["start:".Length..]).ToList();
        started.Should().Contain("D00.firmware");
        started.Should().Contain("D08.format");
        started.Should().Contain("D09.apply-image");
        started.Should().Contain("D10.bcdboot");
        started.Should().Contain("D12.unattend");
        started.Should().OnlyContain(stepId => report.Steps.Any(step => step.StepId == stepId));
        foreach (var stepId in started)
        {
            events.IndexOf("start:" + stepId).Should().BeLessThan(events.IndexOf("done:" + stepId));
        }

        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Throwing_StepStarted_Callback_Does_Not_Break_Deployment()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var options = new StageExecutionOptions
        {
            StepStarted = (_, _) => throw new InvalidOperationException("console unavailable")
        };

        var report = await CreateExecutor(runner)
            .RunAsync(Request(FindTemplatesRoot(), NoMediaRoot()), options);

        report.Blocked.Should().BeFalse();
        report.ExitCode.Should().Be(StageExitCodes.Ok);
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Real_Preflight_NonPe_Blocks_Before_Any_Process()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var report = await CreateExecutor(runner, isPe: false)
            .RunAsync(Request(FindTemplatesRoot()), RealOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(3);
        report.Steps.Should().ContainSingle();
        report.Steps[0].StepId.Should().Be("G01.preflight-pe");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Real_Preflight_Wrong_Token_Blocks_Before_Any_Process()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var report = await CreateExecutor(runner)
            .RunAsync(Request(FindTemplatesRoot(), confirmToken: "DEPLOY-R-0-3-WINDOWS-99"), RealOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(2);
        report.Steps.Select(step => step.StepId).Should().Equal(
            "G01.preflight-pe", "G02.preflight-elevation", "G03.preflight-tokens");
        report.Steps[^1].Outcome.Should().Be(StageStepOutcome.Blocked);
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Real_Preflight_Legacy_Static_Bcd_Token_Blocks_Before_Any_Process()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var report = await CreateExecutor(runner)
            .RunAsync(Request(FindTemplatesRoot(), bcdToken: "BCD-OVERWRITE-OK"), RealOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(StageExitCodes.Guard);
        report.Steps[^1].StepId.Should().Be("G03.preflight-tokens");
        report.Steps[^1].Message.Should().Contain("已废弃");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Real_Preflight_Expired_Bcd_Envelope_Blocks_Before_Any_Process()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var request = Request(FindTemplatesRoot());
        request = request with
        {
            BcdToken = SharedBcdKey.Value.Sign(request.BcdApprovalContext!, Clock.AddMinutes(-30))
        };

        var report = await CreateExecutor(runner).RunAsync(request, RealOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(StageExitCodes.Guard);
        report.Steps[^1].StepId.Should().Be("G03.preflight-tokens");
        report.Steps[^1].Message.Should().Contain("过期");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Real_Preflight_Bcd_Envelope_Bound_To_Other_Plan_Blocks_Before_Any_Process()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var request = Request(FindTemplatesRoot());
        var otherContext = request.BcdApprovalContext! with
        {
            PlanSha256 = new string('c', 64)
        };
        request = request with { BcdToken = SharedBcdKey.Value.Sign(otherContext, Clock) };

        var report = await CreateExecutor(runner).RunAsync(request, RealOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(StageExitCodes.Guard);
        report.Steps[^1].StepId.Should().Be("G03.preflight-tokens");
        report.Steps[^1].Message.Should().Contain("计划哈希不一致");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Real_Preflight_Bcd_Envelope_From_Untrusted_Key_Blocks_Before_Any_Process()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        using var otherKey = new BcdApprovalTestKey();
        var request = Request(FindTemplatesRoot());
        request = request with { BcdToken = otherKey.Sign(request.BcdApprovalContext!, Clock) };

        var report = await CreateExecutor(runner).RunAsync(request, RealOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(StageExitCodes.Guard);
        report.Steps[^1].StepId.Should().Be("G03.preflight-tokens");
        report.Steps[^1].Message.Should().Contain("keyId");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Real_Missing_Media_Blocks_Before_Format()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(
                It.IsAny<ProcessRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                if (request.FileName == "net.exe" && request.Arguments.Count == 2)
                {
                    return new ProcessResult(
                        2, string.Empty, "The network connection could not be found.", TimeSpan.Zero);
                }

                return new ProcessResult(
                    0,
                    request.FileName == "ipconfig.exe"
                        ? "IPv4 Address. . . . . . . . . . . : 172.16.20.10"
                        : string.Empty,
                    string.Empty,
                    TimeSpan.Zero);
            });

        var report = await CreateExecutor(runner)
            .RunAsync(Request(FindTemplatesRoot(), NoMediaRoot()), RealOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(StageExitCodes.Environment);
        report.Steps.Select(step => step.StepId).Should().Contain("G04.preflight-media");
        report.Steps.Should().NotContain(step => step.StepId == "D07.verify-layout");
        report.Steps.Should().NotContain(step => step.StepId == "D08.format");
        report.Steps.Should().NotContain(step => step.StepId == "D09.apply-image");
        runner.Verify(
            item => item.RunAsync(
                It.Is<ProcessRequest>(request => request.FileName == "diskpart.exe"),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Real_Run_Executes_Guarded_Chain_And_Writes_Unattend()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateFile(@"media\sources\install.wim", "wim");
        workspace.CreateDirectory(@"media\sources\sxs");
        var mediaRoot = Path.Combine(workspace.Root, "media");
        var unattendPath = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var requests = new List<ProcessRequest>();
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                if (request.FileName == "net.exe" && request.Arguments.Count == 2)
                {
                    return new ProcessResult(
                        2, string.Empty, "The network connection could not be found.", TimeSpan.Zero);
                }

                return new ProcessResult(
                    0,
                    request.FileName == "diskpart.exe" ? DiskpartVerifyEcho : string.Empty,
                    string.Empty,
                    TimeSpan.Zero);
            });

        var report = await CreateExecutor(runner, rootExists: _ => false)
            .RunAsync(
                Request(FindTemplatesRoot(), mediaRoot, unattendPath: unattendPath),
                RealOptions());

        report.Blocked.Should().BeFalse();
        report.ExitCode.Should().Be(0);
        report.Steps.Select(step => step.StepId).Should().Equal(
            "G01.preflight-pe", "G02.preflight-elevation", "G03.preflight-tokens", "D00.firmware",
            "D01.wpeinit", "D02.share", "D03.assign-letters", "D04.env-check", "D05.elevation-check",
            "D06.confirm-tokens", "D07.verify-layout", "D08.format", "D09.apply-image",
            "D09b.drivers", "D09c.packages", "D09d.bcd-approval-consume", "D09e.clear-esp-bcd",
            "D10.bcdboot", "D11.feature", "D12.unattend", "D13.cache-cleanup");
        requests.Select(request => request.FileName).Should().Equal(
            "ipconfig.exe", "wpeinit.exe", "net.exe", "net.exe", "diskpart.exe", "diskpart.exe", "diskpart.exe",
            "dism.exe", "bcdboot.exe", "dism.exe");
        var applyRequest = requests.Single(request => request.FileName == "dism.exe"
            && request.Arguments.Contains("/Apply-Image"));
        applyRequest.Arguments.Should().Contain("/ImageFile:" + mediaRoot + @"\sources\install.wim");
        File.Exists(unattendPath).Should().BeTrue();
        File.ReadAllText(unattendPath).Should().Contain("JoinWorkgroup");
    }

    [Fact]
    public async Task Real_D09d_Blocks_When_Ledger_Consumed_By_Other_Job_Before_Bcdboot()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateFile(@"media\sources\install.wim", "wim");
        workspace.CreateDirectory(@"media\sources\sxs");
        var mediaRoot = Path.Combine(workspace.Root, "media");
        var ledger = NewLedgerPath();
        var seeded = BcdApprovalConsumptionStore.Consume(
            ledger, "other-job-nonce", new string('f', 64), "other-job", Clock);
        seeded.Succeeded.Should().BeTrue();

        var requests = new List<ProcessRequest>();
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                if (request.FileName == "net.exe" && request.Arguments.Count == 2)
                {
                    return new ProcessResult(
                        2, string.Empty, "The network connection could not be found.", TimeSpan.Zero);
                }

                return new ProcessResult(
                    0,
                    request.FileName == "diskpart.exe" ? DiskpartVerifyEcho : string.Empty,
                    string.Empty,
                    TimeSpan.Zero);
            });

        var request = Request(FindTemplatesRoot(), mediaRoot) with
        {
            BcdConsumptionLedgerPathOverride = ledger
        };
        var report = await CreateExecutor(runner, rootExists: _ => false)
            .RunAsync(request, RealOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(StageExitCodes.Guard);
        report.Steps[^1].StepId.Should().Be("D09d.bcd-approval-consume");
        report.Steps[^1].Outcome.Should().Be(StageStepOutcome.Blocked);
        report.Steps[^1].Message.Should().Contain("重放");
        report.Steps.Should().NotContain(step => step.StepId == "D09e.clear-esp-bcd");
        report.Steps.Should().NotContain(step => step.StepId == "D10.bcdboot");
        requests.Should().NotContain(item => item.FileName == "bcdboot.exe");
        BcdApprovalConsumptionStore.TryRead(ledger)!.JobId.Should().Be("other-job");
    }

    [Fact]
    public async Task Real_D09d_FailsClosed_When_Ledger_Write_Fails_Before_Bcdboot()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateFile(@"media\sources\install.wim", "wim");
        workspace.CreateDirectory(@"media\sources\sxs");
        var mediaRoot = Path.Combine(workspace.Root, "media");
        var blocker = workspace.CreateFile("ledger-blocker", "x");
        var unwritableLedger = Path.Combine(blocker, "bcd-approval-consumed.json");

        var requests = new List<ProcessRequest>();
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                if (request.FileName == "net.exe" && request.Arguments.Count == 2)
                {
                    return new ProcessResult(
                        2, string.Empty, "The network connection could not be found.", TimeSpan.Zero);
                }

                return new ProcessResult(
                    0,
                    request.FileName == "diskpart.exe" ? DiskpartVerifyEcho : string.Empty,
                    string.Empty,
                    TimeSpan.Zero);
            });

        var request = Request(FindTemplatesRoot(), mediaRoot) with
        {
            BcdConsumptionLedgerPathOverride = unwritableLedger
        };
        var report = await CreateExecutor(runner, rootExists: _ => false)
            .RunAsync(request, RealOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(StageExitCodes.Guard);
        report.Steps[^1].StepId.Should().Be("D09d.bcd-approval-consume");
        report.Steps[^1].Message.Should().Contain("fail-closed");
        report.Steps.Should().NotContain(step => step.StepId == "D10.bcdboot");
        requests.Should().NotContain(item => item.FileName == "bcdboot.exe");
    }

    [Fact]
    public async Task Real_Idempotent_Skips_Wpeinit_And_Share_When_Already_Prepared()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateFile(@"media\sources\install.wim", "wim");
        workspace.CreateDirectory(@"media\sources\sxs");
        var mediaRoot = Path.Combine(workspace.Root, "media");
        var unattendPath = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var requests = new List<ProcessRequest>();
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                if (request.FileName == "ipconfig.exe")
                {
                    return new ProcessResult(
                        0, "IPv4 地址 . . . . . . . . . . . . : 172.16.20.10", string.Empty, TimeSpan.Zero);
                }

                if (request.FileName == "net.exe" && request.Arguments.Count == 2)
                {
                    return new ProcessResult(
                        0,
                        @"OK  Z:  \\172.16.20.1\VM_Share  Microsoft Windows Network",
                        string.Empty,
                        TimeSpan.Zero);
                }

                return new ProcessResult(
                    0,
                    request.FileName == "diskpart.exe" ? DiskpartVerifyEcho : string.Empty,
                    string.Empty,
                    TimeSpan.Zero);
            });

        var report = await CreateExecutor(runner, rootExists: _ => false)
            .RunAsync(Request(FindTemplatesRoot(), mediaRoot, unattendPath: unattendPath), RealOptions());

        report.Blocked.Should().BeFalse();
        report.ExitCode.Should().Be(0);
        var wpeinitStep = report.Steps.Single(step => step.StepId == "D01.wpeinit");
        wpeinitStep.Outcome.Should().Be(StageStepOutcome.Skipped);
        wpeinitStep.Message.Should().Contain("IPv4").And.Contain("跳过 wpeinit");
        var shareStep = report.Steps.Single(step => step.StepId == "D02.share");
        shareStep.Outcome.Should().Be(StageStepOutcome.Skipped);
        shareStep.Message.Should().Contain("共享已挂载");
        requests.Select(request => request.FileName).Should().NotContain("wpeinit.exe");
        requests.Count(request => request.FileName == "net.exe").Should().Be(1);
        requests.Select(request => request.FileName).Should().Equal(
            "ipconfig.exe", "net.exe", "diskpart.exe", "diskpart.exe", "diskpart.exe",
            "dism.exe", "bcdboot.exe", "dism.exe");
    }

    [Fact]
    public async Task Real_D03_Skips_Assign_When_Drive_Letters_Already_Exist()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateFile(@"media\sources\install.wim", "wim");
        workspace.CreateDirectory(@"media\sources\sxs");
        var mediaRoot = Path.Combine(workspace.Root, "media");
        var unattendPath = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var requests = new List<ProcessRequest>();
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                if (request.FileName == "ipconfig.exe")
                {
                    return new ProcessResult(
                        0, "IPv4 地址 . . . . . . . . . . . . : 172.16.20.10", string.Empty, TimeSpan.Zero);
                }

                if (request.FileName == "net.exe" && request.Arguments.Count == 2)
                {
                    return new ProcessResult(
                        0,
                        @"OK  Z:  \\172.16.20.1\VM_Share  Microsoft Windows Network",
                        string.Empty,
                        TimeSpan.Zero);
                }

                return new ProcessResult(
                    0,
                    request.FileName == "diskpart.exe" ? DiskpartVerifyEcho : string.Empty,
                    string.Empty,
                    TimeSpan.Zero);
            });

        var report = await CreateExecutor(runner, rootExists: _ => true)
            .RunAsync(Request(FindTemplatesRoot(), mediaRoot, unattendPath: unattendPath), RealOptions());

        report.Blocked.Should().BeFalse();
        report.ExitCode.Should().Be(0);
        var assignStep = report.Steps.Single(step => step.StepId == "D03.assign-letters");
        assignStep.Outcome.Should().Be(StageStepOutcome.Skipped);
        assignStep.Message.Should().Contain("幂等");
        requests.Select(request => request.FileName).Should().Equal(
            "ipconfig.exe", "net.exe", "diskpart.exe", "diskpart.exe", "dism.exe", "bcdboot.exe", "dism.exe");
    }

    [Fact]
    public async Task Real_Share_Occupied_By_Other_Target_Blocks_Without_Touching_Mapping()
    {
        var requests = new List<ProcessRequest>();
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                if (request.FileName == "ipconfig.exe")
                {
                    return new ProcessResult(
                        0, "IPv4 Address. . . . . . . . . . . : 172.16.20.10", string.Empty, TimeSpan.Zero);
                }

                if (request.FileName == "net.exe" && request.Arguments.Count == 2)
                {
                    return new ProcessResult(
                        0, @"OK  Z:  \\10.0.0.9\OtherShare", string.Empty, TimeSpan.Zero);
                }

                return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
            });

        var report = await CreateExecutor(runner)
            .RunAsync(Request(FindTemplatesRoot()), RealOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(2);
        var shareStep = report.Steps.Single(step => step.StepId == "D02.share");
        shareStep.Outcome.Should().Be(StageStepOutcome.Blocked);
        shareStep.Message.Should().Contain("已被其他目标占用").And.Contain("/delete");
        report.Steps[^1].StepId.Should().Be("D02.share");
        requests.Select(request => request.FileName).Should().Equal("ipconfig.exe", "net.exe");
    }

    [Fact]
    public async Task Real_D08_Retries_Once_On_Device_In_Use_Then_Succeeds()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateFile(@"media\sources\install.wim", "wim");
        workspace.CreateDirectory(@"media\sources\sxs");
        var mediaRoot = Path.Combine(workspace.Root, "media");
        var unattendPath = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var requests = new List<ProcessRequest>();
        var diskpartCalls = 0;
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                if (request.FileName == "net.exe" && request.Arguments.Count == 2)
                {
                    return new ProcessResult(
                        2, string.Empty, "The network connection could not be found.", TimeSpan.Zero);
                }

                if (request.FileName == "diskpart.exe")
                {
                    diskpartCalls++;
                    if (diskpartCalls == 3)
                    {
                        // 以 D08 实测日志为准：-2147212269 = 0x80042413，设备正在使用中。
                        return new ProcessResult(
                            -2147212269,
                            "DiskPart 遇到错误: 设备正在使用中。\n有关详细信息，请参阅系统事件日志。",
                            string.Empty,
                            TimeSpan.Zero);
                    }

                    return new ProcessResult(0, DiskpartVerifyEcho, string.Empty, TimeSpan.Zero);
                }

                return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
            });

        var report = await CreateExecutor(runner, rootExists: _ => false)
            .RunAsync(Request(FindTemplatesRoot(), mediaRoot, unattendPath: unattendPath), RealOptions());

        report.Blocked.Should().BeFalse();
        report.ExitCode.Should().Be(0);
        var formatStep = report.Steps.Single(step => step.StepId == "D08.format");
        formatStep.Outcome.Should().Be(StageStepOutcome.Executed);
        formatStep.Message.Should().Contain("VDS_E_DEVICE_IN_USE").And.Contain("重试一次成功");
        requests.Count(request => request.FileName == "diskpart.exe").Should().Be(4);
        report.Steps.Select(step => step.StepId).Should().Contain("D12.unattend");
    }

    [Fact]
    public async Task Real_Diskpart_Other_Error_Code_Is_Not_Retried()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateFile(@"media\sources\install.wim", "wim");
        workspace.CreateDirectory(@"media\sources\sxs");
        var mediaRoot = Path.Combine(workspace.Root, "media");
        var unattendPath = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var requests = new List<ProcessRequest>();
        var diskpartCalls = 0;
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                if (request.FileName == "net.exe" && request.Arguments.Count == 2)
                {
                    return new ProcessResult(
                        2, string.Empty, "The network connection could not be found.", TimeSpan.Zero);
                }

                if (request.FileName == "diskpart.exe")
                {
                    diskpartCalls++;
                    if (diskpartCalls == 3)
                    {
                        return new ProcessResult(1, "磁盘 0 出现错误。", string.Empty, TimeSpan.Zero);
                    }

                    return new ProcessResult(0, DiskpartVerifyEcho, string.Empty, TimeSpan.Zero);
                }

                return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
            });

        var report = await CreateExecutor(runner, rootExists: _ => false)
            .RunAsync(Request(FindTemplatesRoot(), mediaRoot, unattendPath: unattendPath), RealOptions());

        report.Blocked.Should().BeTrue();
        report.ExitCode.Should().Be(1);
        var formatStep = report.Steps.Single(step => step.StepId == "D08.format");
        formatStep.Outcome.Should().Be(StageStepOutcome.Failed);
        formatStep.Message.Should().Contain("stdout：磁盘 0 出现错误。");
        report.Steps[^1].StepId.Should().Be("D08.format");
        requests.Count(request => request.FileName == "diskpart.exe").Should().Be(3);
    }

    [Fact]
    public async Task DryRun_Win7_Media_Without_Drivers_Hints_Tutorial()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateDirectory(@"media\sources");
        WriteWin7Wim(Path.Combine(workspace.Root, @"media\sources\install.wim"));
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var report = await CreateExecutor(runner)
            .RunAsync(Request(FindTemplatesRoot(), Path.Combine(workspace.Root, "media")), DryRunOptions());

        report.Blocked.Should().BeFalse();
        var driversStep = report.Steps.Single(step => step.StepId == "D09b.drivers");
        driversStep.Outcome.Should().Be(StageStepOutcome.Skipped);
        driversStep.Message.Should().Contain("Windows 7").And.Contain("USB 3.0").And.Contain("--driver-dirs");
        report.Steps.Single(step => step.StepId == "D09c.packages").Message
            .Should().Contain("KB2990941").And.Contain("KB3087873");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Real_Driver_Injection_Runs_Between_Apply_And_Bcdboot()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateFile(@"media\sources\install.wim", "wim");
        workspace.CreateDirectory(@"media\sources\sxs");
        var mediaRoot = Path.Combine(workspace.Root, "media");
        var unattendPath = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var requests = new List<ProcessRequest>();
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                if (request.FileName == "net.exe" && request.Arguments.Count == 2)
                {
                    return new ProcessResult(
                        2, string.Empty, "The network connection could not be found.", TimeSpan.Zero);
                }

                return new ProcessResult(
                    0,
                    request.FileName == "diskpart.exe" ? DiskpartVerifyEcho : string.Empty,
                    string.Empty,
                    TimeSpan.Zero);
            });

        var usbDriverDir = Path.Combine(workspace.Root, "usb-driver");
        Directory.CreateDirectory(usbDriverDir);
        File.WriteAllText(Path.Combine(usbDriverDir, "usb3.inf"), "x");
        var request = Request(FindTemplatesRoot(), mediaRoot, unattendPath: unattendPath) with
        {
            DriverDirs = [usbDriverDir],
            DriverPackages = [@"Z:\kb\kb2990941.msu"]
        };
        var report = await CreateExecutor(runner, rootExists: _ => false)
            .RunAsync(request, RealOptions());

        report.Blocked.Should().BeFalse();
        report.ExitCode.Should().Be(0);
        report.Steps.Single(step => step.StepId == "D09b.drivers").Outcome.Should().Be(StageStepOutcome.Executed);
        report.Steps.Single(step => step.StepId == "D09c.packages").Outcome.Should().Be(StageStepOutcome.Executed);
        requests.Select(item => item.FileName).Should().Equal(
            "ipconfig.exe", "wpeinit.exe", "net.exe", "net.exe", "diskpart.exe", "diskpart.exe", "diskpart.exe",
            "dism.exe", "dism.exe", "dism.exe", "bcdboot.exe", "dism.exe");
        var dismRequests = requests.Where(item => item.FileName == "dism.exe").ToList();
        dismRequests[0].Arguments.Should().Contain("/Apply-Image");
        dismRequests[1].Arguments.Should().Contain("/Add-Driver").And.Contain("/Driver:" + usbDriverDir);
        dismRequests[2].Arguments.Should().Contain("/Add-Package")
            .And.Contain(@"/PackagePath:Z:\kb\kb2990941.msu");
    }

    private static void WriteWin7Wim(string path)
    {
        var header = new byte[0xD0];
        System.Text.Encoding.ASCII.GetBytes("MSWIM\0\0\0").CopyTo(header, 0);
        var xml = System.Text.Encoding.Unicode.GetBytes(
            "<WIM><IMAGE INDEX=\"1\"><WINDOWS><VERSION><MAJOR>6</MAJOR><MINOR>1</MINOR>"
            + "<BUILD>7601</BUILD></VERSION></WINDOWS></IMAGE></WIM>");
        File.WriteAllBytes(path, [.. header, .. new byte[1024], .. xml]);
    }

    private static string FindTemplatesRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "templates", "diskpart");
            if (File.Exists(Path.Combine(candidate, "assign-letters.tpl")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 templates/diskpart 目录。");
    }
}

/// <summary>使用同一临时脚本路径的真实执行测试串行化，避免并行互相占用。</summary>
[CollectionDefinition("StageExecutorSerial", DisableParallelization = true)]
public sealed class StageExecutorSerialGroup
{
}
