using System.Text.Json;
using DesktopOps.Core.Unattend;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Pe.Guided;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Pe.Guided;

public sealed class PeGuidedPlanValidatorTests
{
    private static PeGuidedPlan ManualPlan() => new()
    {
        Mode = PeGuidedMode.Manual,
        DiskNumber = 0,
        WindowsPartitionNumber = 3,
        EspPartitionNumber = 1,
        WindowsCapacityGb = 63,
        Discriminator = "WINDOWS",
        InstallIndex = 2
    };

    [Fact]
    public void Manual_Plan_Is_Valid()
    {
        PeGuidedPlanValidator.Validate(ManualPlan()).Should().BeEmpty();
        PeGuidedPlanValidator.TryBuildExpectedToken(ManualPlan()).Should().Be("DEPLOY-R-0-3-WINDOWS-63");
    }

    [Fact]
    public void Auto_Plan_Requires_Matching_Tokens()
    {
        using var key = new BcdApprovalTestKey();
        var plan = ManualPlan() with { Mode = PeGuidedMode.Auto };

        PeGuidedPlanValidator.Validate(plan)
            .Should().Contain(error => error.Contains("固化四要素主确认串"));

        var legacy = plan with { ConfirmToken = "DEPLOY-R-0-3-WINDOWS-63", BcdToken = "BCD-OVERWRITE-OK" };
        PeGuidedPlanValidator.Validate(legacy)
            .Should().Contain(error => error.Contains("已废弃"));

        var good = BcdApprovalTestFactory.SignedV1(
            plan with { ConfirmToken = "DEPLOY-R-0-3-WINDOWS-63" }, key);
        PeGuidedPlanValidator.Validate(good).Should().BeEmpty();

        var mismatched = good with { ConfirmToken = "DEPLOY-R-0-3-WINDOWS-99" };
        PeGuidedPlanValidator.Validate(mismatched)
            .Should().Contain(error => error.Contains("与计划参数不匹配"));
    }

    [Fact]
    public void Manual_Or_Probe_Must_Not_Carry_Tokens_Or_Reboot()
    {
        var withToken = ManualPlan() with { ConfirmToken = "DEPLOY-R-0-3-WINDOWS-63" };
        PeGuidedPlanValidator.Validate(withToken)
            .Should().Contain(error => error.Contains("不得固化确认串"));

        var withReboot = ManualPlan() with { RebootOnSuccess = true };
        PeGuidedPlanValidator.Validate(withReboot)
            .Should().Contain(error => error.Contains("仅 auto 模式"));

        var probe = ManualPlan() with { Mode = PeGuidedMode.Probe };
        PeGuidedPlanValidator.Validate(probe).Should().BeEmpty();
    }

    [Fact]
    public void Structural_Errors_Are_Rejected()
    {
        PeGuidedPlanValidator.Validate(ManualPlan() with { Discriminator = "A-B" })
            .Should().Contain(error => error.Contains("判别串非法"));

        PeGuidedPlanValidator.Validate(ManualPlan() with { WindowsLabel = "TOO-LONG-LABEL" })
            .Should().Contain(error => error.Contains("卷标"));

        PeGuidedPlanValidator.Validate(ManualPlan() with { ShareUnc = @"\\host\share" })
            .Should().Contain(error => error.Contains("成对"));

        PeGuidedPlanValidator.Validate(ManualPlan() with { BootMode = DeployBootMode.Uefi, EspPartitionNumber = null })
            .Should().Contain(error => error.Contains("UEFI"));
    }
}

public sealed class PeGuidedPlanStoreTests
{
    private static PeGuidedPlan Plan() => new()
    {
        Mode = PeGuidedMode.Auto,
        DiskNumber = 0,
        WindowsPartitionNumber = 3,
        EspPartitionNumber = 1,
        WindowsCapacityGb = 63,
        Discriminator = "WINDOWS",
        InstallIndex = 2,
        ConfirmToken = "DEPLOY-R-0-3-WINDOWS-63",
        RebootOnSuccess = true
    };

    [Fact]
    public void Save_And_Load_RoundTrip()
    {
        using var workspace = new TestWorkspace();
        var plan = Plan();
        var path = PeGuidedPlanStore.Save(plan, workspace.Root);

        var json = File.ReadAllText(path);
        json.Should().Contain("\"mode\": \"auto\"").And.Contain(PeGuidedPlanValidator.PlanKind);

        var loaded = PeGuidedPlanStore.TryLoad(path, out var error);
        error.Should().BeNull();
        loaded.Should().BeEquivalentTo(plan);
    }

    [Fact]
    public void Load_Corrupt_File_Returns_Null_With_Error()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("deploy-plan.json", "{ not json");

        var loaded = PeGuidedPlanStore.TryLoad(path, out var error);
        loaded.Should().BeNull();
        error.Should().Contain("解析失败");
    }

    [Fact]
    public void FindPlanFile_Prefers_Explicit_And_Enumerates_Roots()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\A\deploy-plan.json",
            @"D:\B\deploy-plan.json"
        };
        bool Exists(string path) => existing.Contains(path);

        PeGuidedPlanStore.FindPlanFile(@"C:\A\deploy-plan.json", null, null, Exists)
            .Should().Be(@"C:\A\deploy-plan.json");
        PeGuidedPlanStore.FindPlanFile(null, @"D:\B", null, Exists)
            .Should().Be(@"D:\B\deploy-plan.json");
        PeGuidedPlanStore.FindPlanFile(null, null, [@"C:\Nothing", @"D:\B"], Exists)
            .Should().Be(@"D:\B\deploy-plan.json");
        PeGuidedPlanStore.FindPlanFile(null, null, [@"C:\Nothing"], Exists).Should().BeNull();
    }

    [Fact]
    public void FindPlanFile_Prefers_Newest_Plan_Across_Staging_Roots()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"F:\DesktopOpsPE\deploy-plan.json",
            @"C:\DesktopOpsPE\deploy-plan.json"
        };
        bool Exists(string path) => existing.Contains(path);
        var writes = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase)
        {
            // 介质卷容灾副本按可用空间降序排在系统盘之前，但它是签名回写之前的旧副本。
            [@"F:\DesktopOpsPE\deploy-plan.json"] = new(2027, 1, 2, 1, 24, 1, DateTimeKind.Utc),
            [@"C:\DesktopOpsPE\deploy-plan.json"] = new(2027, 1, 2, 1, 24, 2, DateTimeKind.Utc)
        };
        DateTime LastWrite(string path) => writes[path];

        PeGuidedPlanStore.FindPlanFile(
                null, null, [@"F:\DesktopOpsPE", @"C:\DesktopOpsPE"], Exists, LastWrite)
            .Should().Be(@"C:\DesktopOpsPE\deploy-plan.json");

        // 写入时间不可得（全为 MinValue）时退回枚举顺序首个命中，保持原有兜底行为。
        PeGuidedPlanStore.FindPlanFile(
                null, null, [@"F:\DesktopOpsPE", @"C:\DesktopOpsPE"], Exists, _ => DateTime.MinValue)
            .Should().Be(@"F:\DesktopOpsPE\deploy-plan.json");

        // 容灾副本比系统盘副本更新（重新 prepare 只刷到介质卷的极端情形）时跟随最新一份。
        writes[@"F:\DesktopOpsPE\deploy-plan.json"] = new(2027, 1, 2, 2, 0, 0, DateTimeKind.Utc);
        PeGuidedPlanStore.FindPlanFile(
                null, null, [@"F:\DesktopOpsPE", @"C:\DesktopOpsPE"], Exists, LastWrite)
            .Should().Be(@"F:\DesktopOpsPE\deploy-plan.json");
    }
}

public sealed class PeGuidedOrchestratorTests
{
    private const string ExpectedToken = "DEPLOY-R-0-3-WINDOWS-63";

    private sealed class FakeProbe(bool isPe, bool elevated) : IEnvironmentProbe
    {
        public Task<bool> IsWinPeAsync(CancellationToken cancellationToken = default) => Task.FromResult(isPe);

        public Task<bool> IsElevatedAsync(CancellationToken cancellationToken = default) => Task.FromResult(elevated);

        public Task<DeployBootMode?> GetFirmwareBootModeAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<DeployBootMode?>(DeployBootMode.Uefi);
    }

    private sealed class DeployCapture
    {
        public int Calls { get; private set; }

        public DeployStageRequest? Request { get; private set; }

        public StageExecutionOptions? Options { get; private set; }

        public Action<DeployStageRequest>? OnRun { get; set; }

        public Task<StageReport> Run(
            DeployStageRequest request,
            StageExecutionOptions options,
            CancellationToken cancellationToken)
        {
            Calls++;
            Request = request;
            Options = options;
            OnRun?.Invoke(request);
            var report = new StageReport(
                "deploy",
                "p4c-stage-deploy-test" + (options.DryRun ? "-dryrun" : "-exec"),
                options.DryRun,
                DateTimeOffset.UtcNow,
                [],
                false,
                [],
                StageExitCodes.Ok);
            return Task.FromResult(report);
        }
    }

    private static PeGuidedPlan ManualPlan() => new()
    {
        Mode = PeGuidedMode.Manual,
        DiskNumber = 0,
        WindowsPartitionNumber = 3,
        EspPartitionNumber = 1,
        WindowsCapacityGb = 63,
        Discriminator = "WINDOWS",
        InstallIndex = 2,
        GeneratedAtUtc = new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.Zero)
    };

    private static readonly BcdApprovalTestKey ApprovalKey = new();

    private static PeGuidedPlan AutoPlan() => BcdApprovalTestFactory.SignedV1(
        ManualPlan() with
        {
            Mode = PeGuidedMode.Auto,
            ConfirmToken = ExpectedToken,
            RebootOnSuccess = true
        },
        ApprovalKey);

    private static string TokenFor(PeGuidedPlan plan) =>
        BcdApprovalTestFactory.SignedV1(plan, ApprovalKey).BcdToken!;

    private static string TokenFor(DeploymentPlan plan) =>
        BcdApprovalTestFactory.SignV2Token(plan, ApprovalKey);

    private static PeGuidedInteraction Interact(params string?[] lines)
    {
        var queue = new Queue<string?>(lines);
        return new(() => queue.Count > 0 ? queue.Dequeue() : null, _ => { });
    }

    private static string PrepareStaging(TestWorkspace workspace, PeGuidedPlan plan)
    {
        var templates = workspace.CreateDirectory(Path.Combine("templates", "diskpart"));
        File.WriteAllText(Path.Combine(templates, "assign-letters.tpl"), "dummy");
        PeGuidedPlanStore.Save(plan, workspace.Root);
        ApprovalKey.WriteTrustFile(workspace.Root);
        return workspace.Root;
    }

    [Fact]
    public async Task Real_Run_Routes_Step_Progress_To_Presenter_And_Finishes_At_100()
    {
        var workspace = new TestWorkspace();
        try
        {
            var staging = PrepareStaging(workspace, ManualPlan());
            var lines = new List<string>();
            var presenter = new PeGuidedProgressPresenter(lines.Add, () => 80, interactive: false);
            var capture = new DeployCapture();
            capture.OnRun = _ =>
            {
                capture.Options!.StepStarted!("G01.preflight-pe", "环境校验（MiniNT 注册表）");
                capture.Options.StepCompleted!(new StageStepResult(
                    "G01.preflight-pe", "环境校验（MiniNT 注册表）", "cmd", StageStepOutcome.Executed));
                capture.Options.StepStarted!("D09.apply-image", "应用 install 映像（DISM /Apply-Image）");
                capture.Options.StepCompleted!(new StageStepResult(
                    "D09.apply-image", "应用 install 映像（DISM /Apply-Image）", "cmd", StageStepOutcome.Executed));
            };
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object,
                new FakeProbe(isPe: true, elevated: true),
                capture.Run,
                progress: presenter);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging },
                Interact(ExpectedToken, TokenFor(ManualPlan())));

            outcome.Succeeded.Should().BeTrue();
            lines.Should().Contain(line => line.Contains("[完成]") && line.Contains("G01.preflight-pe"));
            lines.Should().Contain(line => line.Contains("[完成]") && line.Contains("D09.apply-image"));
            lines.Should().Contain(line => line.Contains("部署链执行完成"));
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task NonPe_Environment_Is_Rejected()
    {
        var workspace = new TestWorkspace();
        try
        {
            var staging = PrepareStaging(workspace, ManualPlan());
            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: false, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging }, Interact());

            outcome.ExitCode.Should().Be(StageExitCodes.NotPe);
            outcome.Succeeded.Should().BeFalse();
            capture.Calls.Should().Be(0);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Probe_Plan_Runs_DryRun_And_Writes_Result()
    {
        var workspace = new TestWorkspace();
        try
        {
            var staging = PrepareStaging(workspace, ManualPlan() with { Mode = PeGuidedMode.Probe });
            var capture = new DeployCapture();
            var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
            var orchestrator = new PeGuidedOrchestrator(
                runner.Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging }, Interact());

            outcome.Succeeded.Should().BeTrue();
            outcome.ExitCode.Should().Be(StageExitCodes.Ok);
            outcome.RebootIssued.Should().BeFalse();
            capture.Calls.Should().Be(1);
            capture.Options!.DryRun.Should().BeTrue();
            capture.Options.AllowMutatingOperations.Should().BeFalse();
            capture.Request!.TemplatesRoot.Should().Be(Path.Combine(staging, "templates", "diskpart"));

            var resultPath = Path.Combine(staging, PeGuidedPlanStore.ResultFileName);
            File.Exists(resultPath).Should().BeTrue();
            using var document = JsonDocument.Parse(File.ReadAllText(resultPath));
            document.RootElement.GetProperty("kind").GetString()
                .Should().Be(PeGuidedResultArtifact.ResultKind);
            document.RootElement.GetProperty("report").GetProperty("dryRun").GetBoolean().Should().BeTrue();
            runner.VerifyNoOtherCalls();
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Manual_Mode_Fails_After_Three_Token_Mismatches()
    {
        var workspace = new TestWorkspace();
        try
        {
            var staging = PrepareStaging(workspace, ManualPlan());
            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging },
                Interact("WRONG", "WRONG", "WRONG", "WRONG", "WRONG", "WRONG"));

            outcome.ExitCode.Should().Be(StageExitCodes.Guard);
            outcome.Summary.Should().Contain("确认串校验失败");
            capture.Calls.Should().Be(0);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Manual_Mode_Passes_Typed_Tokens_To_Chain()
    {
        var workspace = new TestWorkspace();
        try
        {
            var staging = PrepareStaging(workspace, ManualPlan());
            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var token = TokenFor(ManualPlan());
            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging },
                Interact(ExpectedToken, token));

            outcome.Succeeded.Should().BeTrue();
            capture.Calls.Should().Be(1);
            capture.Options!.AllowMutatingOperations.Should().BeTrue();
            capture.Options.DryRun.Should().BeFalse();
            capture.Request!.ConfirmToken.Should().Be(ExpectedToken);
            capture.Request.BcdToken.Should().Be(token);
            outcome.RebootIssued.Should().BeFalse();
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Auto_Plan_Requires_Auto_Flag()
    {
        var workspace = new TestWorkspace();
        try
        {
            var staging = PrepareStaging(workspace, AutoPlan());
            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging, AutoFlag = false }, Interact());

            outcome.ExitCode.Should().Be(StageExitCodes.Guard);
            outcome.Summary.Should().Contain("--auto");
            capture.Calls.Should().Be(0);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Auto_Plan_With_Flag_Executes_And_Reboots()
    {
        var workspace = new TestWorkspace();
        try
        {
            var staging = PrepareStaging(workspace, AutoPlan());
            var capture = new DeployCapture();
            var runner = new Mock<IProcessRunner>();
            runner.Setup(item => item.RunAsync(
                    It.Is<ProcessRequest>(request => request.FileName == "shutdown.exe"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
            runner.Setup(item => item.RunAsync(
                    It.Is<ProcessRequest>(request => request.FileName == "powershell.exe"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ProcessResult(1, string.Empty, "no storage module", TimeSpan.Zero));

            var orchestrator = new PeGuidedOrchestrator(
                runner.Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging, AutoFlag = true }, Interact());

            outcome.Succeeded.Should().BeTrue();
            outcome.RebootIssued.Should().BeTrue();
            capture.Calls.Should().Be(1);
            capture.Request!.ConfirmToken.Should().Be(ExpectedToken);
            runner.Verify(item => item.RunAsync(
                It.Is<ProcessRequest>(request => request.FileName == "shutdown.exe"),
                It.IsAny<CancellationToken>()), Times.Once);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Auto_Plan_With_Legacy_Static_Token_Is_Rejected()
    {
        var workspace = new TestWorkspace();
        try
        {
            var legacy = BcdApprovalTestFactory.SignedV1(
                ManualPlan() with
                {
                    Mode = PeGuidedMode.Auto,
                    ConfirmToken = ExpectedToken,
                    RebootOnSuccess = true
                },
                ApprovalKey) with
            {
                BcdToken = "BCD-OVERWRITE-OK"
            };
            var staging = PrepareStaging(workspace, legacy);
            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging, AutoFlag = true }, Interact());

            outcome.Succeeded.Should().BeFalse();
            outcome.ExitCode.Should().Be(StageExitCodes.Guard);
            outcome.Summary.Should().Contain("计划校验失败");
            outcome.Errors.Should().Contain(error => error.Contains("已废弃"));
            capture.Calls.Should().Be(0);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Auto_Plan_With_Envelope_Signed_By_Untrusted_Key_Is_Rejected()
    {
        var workspace = new TestWorkspace();
        try
        {
            using var otherKey = new BcdApprovalTestKey();
            var plan = BcdApprovalTestFactory.SignedV1(
                ManualPlan() with
                {
                    Mode = PeGuidedMode.Auto,
                    ConfirmToken = ExpectedToken,
                    RebootOnSuccess = true
                },
                otherKey);
            var staging = PrepareStaging(workspace, plan);
            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging, AutoFlag = true }, Interact());

            outcome.Succeeded.Should().BeFalse();
            outcome.ExitCode.Should().Be(StageExitCodes.Guard);
            outcome.Summary.Should().Contain("BCD 签名授权信封校验失败");
            outcome.Errors.Should().Contain(error => error.Contains("keyId"));
            capture.Calls.Should().Be(0);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Auto_Plan_With_Expired_Envelope_Is_Rejected()
    {
        var workspace = new TestWorkspace();
        try
        {
            var plan = BcdApprovalTestFactory.SignedV1(
                ManualPlan() with
                {
                    Mode = PeGuidedMode.Auto,
                    ConfirmToken = ExpectedToken,
                    RebootOnSuccess = true
                },
                ApprovalKey,
                DateTimeOffset.UtcNow.AddMinutes(-30));
            var staging = PrepareStaging(workspace, plan);
            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging, AutoFlag = true }, Interact());

            outcome.Succeeded.Should().BeFalse();
            outcome.ExitCode.Should().Be(StageExitCodes.Guard);
            outcome.Summary.Should().Contain("BCD 签名授权信封校验失败");
            outcome.Errors.Should().Contain(error => error.Contains("过期"));
            capture.Calls.Should().Be(0);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Auto_Plan_With_Envelope_Bound_To_Other_Plan_Is_Rejected()
    {
        var workspace = new TestWorkspace();
        try
        {
            var unsigned = ManualPlan() with
            {
                Mode = PeGuidedMode.Auto,
                ConfirmToken = ExpectedToken,
                RebootOnSuccess = true
            };
            var otherContext = BcdApprovalPlanBinding.CreateV1Context(unsigned with { WindowsCapacityGb = 64 });
            var plan = unsigned with { BcdToken = ApprovalKey.Sign(otherContext, DateTimeOffset.UtcNow) };
            var staging = PrepareStaging(workspace, plan);
            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging, AutoFlag = true }, Interact());

            outcome.Succeeded.Should().BeFalse();
            outcome.ExitCode.Should().Be(StageExitCodes.Guard);
            outcome.Errors.Should().Contain(error => error.Contains("计划哈希"));
            capture.Calls.Should().Be(0);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Auto_Plan_Missing_Trust_Anchor_Is_Rejected()
    {
        var workspace = new TestWorkspace();
        try
        {
            var templates = workspace.CreateDirectory(Path.Combine("templates", "diskpart"));
            File.WriteAllText(Path.Combine(templates, "assign-letters.tpl"), "dummy");
            PeGuidedPlanStore.Save(AutoPlan(), workspace.Root);
            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = workspace.Root, AutoFlag = true }, Interact());

            outcome.Succeeded.Should().BeFalse();
            outcome.ExitCode.Should().Be(StageExitCodes.Guard);
            outcome.Summary.Should().Contain("信任公钥");
            capture.Calls.Should().Be(0);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Manual_Prompt_Does_Not_Display_Legacy_Static_Token()
    {
        var workspace = new TestWorkspace();
        try
        {
            var staging = PrepareStaging(workspace, ManualPlan());
            var transcript = new List<string>();
            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);
            var lines = new Queue<string?>([ExpectedToken, TokenFor(ManualPlan())]);
            var interaction = new PeGuidedInteraction(
                () => lines.Count > 0 ? lines.Dequeue() : null,
                transcript.Add);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging }, interaction);

            outcome.Succeeded.Should().BeTrue();
            transcript.Should().NotContain(line => line.Contains("BCD-OVERWRITE-OK"));
            transcript.Should().Contain(line => line.Contains("BCDSIG-v1"));
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Manual_Mode_Rejects_Legacy_Static_Token_At_Prompt()
    {
        var workspace = new TestWorkspace();
        try
        {
            var staging = PrepareStaging(workspace, ManualPlan());
            var transcript = new List<string>();
            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);
            var lines = new Queue<string?>(
            [
                ExpectedToken, "BCD-OVERWRITE-OK",
                ExpectedToken, "BCD-OVERWRITE-OK",
                ExpectedToken, "BCD-OVERWRITE-OK"
            ]);
            var interaction = new PeGuidedInteraction(
                () => lines.Count > 0 ? lines.Dequeue() : null,
                transcript.Add);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging }, interaction);

            outcome.Succeeded.Should().BeFalse();
            outcome.ExitCode.Should().Be(StageExitCodes.Guard);
            outcome.Summary.Should().Contain("确认串校验失败");
            transcript.Should().Contain(line => line.Contains("已废弃"));
            capture.Calls.Should().Be(0);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Auto_Plan_Clears_Esp_BootSequence_Before_Reboot()
    {
        var workspace = new TestWorkspace();
        try
        {
            var staging = PrepareStaging(workspace, AutoPlan());
            var capture = new DeployCapture();
            var runner = new Mock<IProcessRunner>();
            runner.Setup(item => item.RunAsync(
                    It.Is<ProcessRequest>(request => request.FileName == "bcdedit.exe"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
            runner.Setup(item => item.RunAsync(
                    It.Is<ProcessRequest>(request => request.FileName == "shutdown.exe"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
            runner.Setup(item => item.RunAsync(
                    It.Is<ProcessRequest>(request => request.FileName == "powershell.exe"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ProcessResult(1, string.Empty, "no storage module", TimeSpan.Zero));

            var orchestrator = new PeGuidedOrchestrator(
                runner.Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging, AutoFlag = true }, Interact());

            outcome.Succeeded.Should().BeTrue();
            runner.Verify(item => item.RunAsync(
                It.Is<ProcessRequest>(request =>
                    request.FileName == "bcdedit.exe"
                    && request.Arguments.Contains("/deletevalue")
                    && request.Arguments.Contains("bootsequence")),
                It.IsAny<CancellationToken>()), Times.Once);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Share_Is_Mounted_Before_Chain_Runs()
    {
        var workspace = new TestWorkspace();
        try
        {
            var plan = ManualPlan() with { ShareUnc = @"\\172.16.20.1\VM_Share", ShareLetter = "Z:", MediaRoot = @"Z:\win10" };
            var staging = PrepareStaging(workspace, plan);
            var capture = new DeployCapture();
            var calls = new List<string>();
            ProcessRequest? mountRequest = null;
            var runner = new Mock<IProcessRunner>();
            runner.Setup(item => item.RunAsync(
                    It.Is<ProcessRequest>(request => request.FileName == "net.exe"),
                    It.IsAny<CancellationToken>()))
                .Callback<ProcessRequest, CancellationToken>((request, _) =>
                {
                    mountRequest = request;
                    calls.Add("net");
                })
                .ReturnsAsync(new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
            runner.Setup(item => item.RunAsync(
                    It.Is<ProcessRequest>(request => request.FileName == "powershell.exe"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ProcessResult(1, string.Empty, "no storage module", TimeSpan.Zero));

            var orchestrator = new PeGuidedOrchestrator(
                runner.Object, new FakeProbe(isPe: true, elevated: true),
                (request, options, token) =>
                {
                    calls.Add("deploy");
                    return capture.Run(request, options, token);
                });

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging },
                Interact(ExpectedToken, TokenFor(plan)));

            outcome.Succeeded.Should().BeTrue();
            calls.Should().Equal("net", "deploy");
            mountRequest!.Arguments.Should().Equal("use", "Z:", @"\\172.16.20.1\VM_Share", "/persistent:no");
            mountRequest.Arguments.Should().NotContain("/user:guest");
            capture.Request!.ShareUnc.Should().Be(@"\\172.16.20.1\VM_Share");
            capture.Request.MediaRoot.Should().Be(@"Z:\win10");
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Force_Bypasses_Existing_Result_Marker()
    {
        var workspace = new TestWorkspace();
        try
        {
            var staging = PrepareStaging(workspace, ManualPlan());
            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging, Force = true },
                Interact(ExpectedToken, TokenFor(ManualPlan())));

            outcome.Succeeded.Should().BeTrue();
            capture.Calls.Should().Be(1);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Existing_Result_In_Plan_Directory_Blocks_Without_Process()
    {
        var workspace = new TestWorkspace();
        try
        {
            var staging = PrepareStaging(workspace, ManualPlan());
            File.WriteAllText(Path.Combine(staging, PeGuidedPlanStore.ResultFileName), "{}");
            var capture = new DeployCapture();
            var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
            var orchestrator = new PeGuidedOrchestrator(
                runner.Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = staging },
                Interact());

            outcome.Succeeded.Should().BeFalse();
            outcome.ExitCode.Should().Be(StageExitCodes.Guard);
            outcome.Summary.Should().Contain("已存在部署结果标记");
            capture.Calls.Should().Be(0);
            runner.VerifyNoOtherCalls();
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Prepare_Writes_Plan_And_Templates_Rejecting_Invalid()
    {
        var workspace = new TestWorkspace();
        try
        {
            var source = workspace.CreateDirectory("src-templates");
            File.WriteAllText(Path.Combine(source, "assign-letters.tpl"), "a");
            File.WriteAllText(Path.Combine(source, "verify-layout.tpl"), "b");
            var staging = Path.Combine(workspace.Root, "staging");
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true));

            var outcome = await orchestrator.PrepareAsync(new PeGuidedPrepareRequest
            {
                StagingDirectory = staging,
                TemplatesRoot = source,
                Plan = ManualPlan()
            });

            outcome.Succeeded.Should().BeTrue();
            outcome.CopiedTemplates.Should().Be(2);
            File.Exists(outcome.PlanFile).Should().BeTrue();
            File.Exists(Path.Combine(staging, "templates", "diskpart", "assign-letters.tpl")).Should().BeTrue();

            var invalid = await orchestrator.PrepareAsync(new PeGuidedPrepareRequest
            {
                StagingDirectory = Path.Combine(workspace.Root, "staging2"),
                TemplatesRoot = source,
                Plan = ManualPlan() with { Mode = PeGuidedMode.Auto }
            });
            invalid.Succeeded.Should().BeFalse();
            invalid.Errors.Should().Contain(error => error.Contains("固化四要素主确认串"));
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task V2_Plan_Downgrades_And_Carries_UnattendSourcePath()
    {
        var workspace = new TestWorkspace();
        try
        {
            var templates = workspace.CreateDirectory(Path.Combine("templates", "diskpart"));
            File.WriteAllText(Path.Combine(templates, "assign-letters.tpl"), "dummy");
            workspace.CreateFile("unattend.xml", "<unattend/>");
            var v2 = new DeploymentPlan
            {
                JobId = "job-1",
                Mode = DeploymentPlanMode.Probe,
                DiskNumber = 0,
                WindowsPartitionNumber = 3,
                EspPartitionNumber = 1,
                WindowsCapacityGb = 63,
                InstallIndex = 2,
                BootMode = DeployBootMode.Uefi,
                Unattend = new DeploymentUnattend("unattend.xml", null, false),
                Cleanup = DeploymentCleanupDefaults.CreateDefault()
            };
            DeploymentPlanStore.Save(v2, workspace.Root);

            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = workspace.Root }, Interact());

            outcome.Succeeded.Should().BeTrue();
            outcome.ExitCode.Should().Be(StageExitCodes.Ok);
            capture.Calls.Should().Be(1);
            capture.Request!.UnattendSourcePath.Should().Be(Path.Combine(workspace.Root, "unattend.xml"));
            capture.Request!.JobId.Should().Be("job-1");
            capture.Request!.FirstLogonCleanup.Should().NotBeNull();
            capture.Request!.FirstLogonCleanup!.FirstLogon.Should().NotBeEmpty();
        }
        finally
        {
            workspace.Dispose();
        }
    }

    private static DeploymentPlan V2Plan(DeploymentPlanMode mode)
    {
        var auto = mode == DeploymentPlanMode.Auto;
        var v1Mode = mode switch
        {
            DeploymentPlanMode.Auto => PeGuidedMode.Auto,
            DeploymentPlanMode.Probe => PeGuidedMode.Probe,
            _ => PeGuidedMode.Manual
        };
        var plan = DeploymentPlanFactory.Build(new DeploymentPlanInput
        {
            Base = new PeGuidedPlanInput
            {
                Mode = v1Mode,
                DiskNumber = 0,
                WindowsPartitionNumber = 3,
                EspPartitionNumber = 1,
                WindowsPartitionSizeBytes = 63L * 1024 * 1024 * 1024,
                WindowsVolumeLabel = "WINDOWS",
                InstallIndex = 2,
                BootMode = DeployBootMode.Uefi,
                ConfirmToken = auto ? "DEPLOY-R-0-3-WINDOWS-63" : null
            },
            JobId = "job-v2-auth",
            Boot = new DeploymentBoot("DesktopOps PE 部署", true, true)
        });
        return auto ? BcdApprovalTestFactory.SignedV2(plan, ApprovalKey) : plan;
    }

    [Fact]
    public async Task V2_Auto_Plan_Without_Authorization_Is_Rejected()
    {
        var workspace = new TestWorkspace();
        try
        {
            var templates = workspace.CreateDirectory(Path.Combine("templates", "diskpart"));
            File.WriteAllText(Path.Combine(templates, "assign-letters.tpl"), "dummy");
            DeploymentPlanStore.Save(V2Plan(DeploymentPlanMode.Auto), workspace.Root);
            ApprovalKey.WriteTrustFile(workspace.Root);

            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = workspace.Root, AutoFlag = true }, Interact());

            outcome.Succeeded.Should().BeFalse();
            outcome.ExitCode.Should().Be(StageExitCodes.Guard);
            outcome.Errors.Should().Contain(error => error.Contains("授权"));
            capture.Calls.Should().Be(0);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task V2_Auto_Plan_With_Authorization_Executes()
    {
        var workspace = new TestWorkspace();
        try
        {
            var templates = workspace.CreateDirectory(Path.Combine("templates", "diskpart"));
            File.WriteAllText(Path.Combine(templates, "assign-letters.tpl"), "dummy");
            var authorized = DeploymentPlanHasher.Authorize(
                V2Plan(DeploymentPlanMode.Auto), AuthorizationSource.ExpertFinal, DateTimeOffset.UtcNow);
            DeploymentPlanStore.Save(authorized, workspace.Root);
            ApprovalKey.WriteTrustFile(workspace.Root);

            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = workspace.Root, AutoFlag = true }, Interact());

            outcome.Succeeded.Should().BeTrue();
            capture.Calls.Should().Be(1);
            capture.Request!.JobId.Should().Be("job-v2-auth");
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task V2_Manual_Plan_Preloads_Unattend_Content_Before_Formatting()
    {
        var workspace = new TestWorkspace();
        try
        {
            var templates = workspace.CreateDirectory(Path.Combine("templates", "diskpart"));
            File.WriteAllText(Path.Combine(templates, "assign-letters.tpl"), "dummy");
            var unattendPath = workspace.CreateFile("unattend.xml", "<unattend>staged</unattend>");
            var plan = DeploymentPlanHasher.WithComputedHash(V2Plan(DeploymentPlanMode.Manual) with
            {
                Unattend = new DeploymentUnattend("unattend.xml", null, true)
            });
            DeploymentPlanStore.Save(plan, workspace.Root);
            ApprovalKey.WriteTrustFile(workspace.Root);

            var capture = new DeployCapture
            {
                // 模拟 D08 格式化目标分区：暂存目录里的 unattend.xml 在部署链执行期间被清除。
                OnRun = _ => File.Delete(unattendPath)
            };
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = workspace.Root },
                Interact(ExpectedToken, TokenFor(plan)));

            outcome.Succeeded.Should().BeTrue();
            capture.Calls.Should().Be(1);
            capture.Request!.UnattendContent.Should().Be("<unattend>staged</unattend>");
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task V2_Manual_Plan_Preloads_External_FirstLogon_Scripts_Before_Formatting()
    {
        var workspace = new TestWorkspace();
        try
        {
            var templates = workspace.CreateDirectory(Path.Combine("templates", "diskpart"));
            File.WriteAllText(Path.Combine(templates, "assign-letters.tpl"), "dummy");
            workspace.CreateFile("unattend.xml", "<unattend>staged</unattend>");
            var scriptPath = workspace.CreateFile(
                Path.Combine(PeGuidedOrchestrator.FirstLogonScriptsDirectoryName, "desktopops-firstlogon-001.ps1"),
                "Write-Output 'from-script'");
            var plan = DeploymentPlanHasher.WithComputedHash(V2Plan(DeploymentPlanMode.Manual) with
            {
                Unattend = new DeploymentUnattend("unattend.xml", null, true)
            });
            DeploymentPlanStore.Save(plan, workspace.Root);
            ApprovalKey.WriteTrustFile(workspace.Root);

            var capture = new DeployCapture
            {
                OnRun = _ =>
                {
                    File.Delete(scriptPath);
                    File.Delete(Path.Combine(workspace.Root, "unattend.xml"));
                }
            };
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = workspace.Root },
                Interact(ExpectedToken, TokenFor(plan)));

            outcome.Succeeded.Should().BeTrue();
            capture.Calls.Should().Be(1);
            capture.Request!.FirstLogonScripts.Should().ContainSingle()
                .Which.FileName.Should().Be("desktopops-firstlogon-001.ps1");
            capture.Request!.FirstLogonScripts.Single().Content.Should().Be("Write-Output 'from-script'");
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task V2_Manual_Plan_Missing_Unattend_Source_Is_Blocked_Before_Deploy()
    {
        var workspace = new TestWorkspace();
        try
        {
            var templates = workspace.CreateDirectory(Path.Combine("templates", "diskpart"));
            File.WriteAllText(Path.Combine(templates, "assign-letters.tpl"), "dummy");
            var plan = DeploymentPlanHasher.WithComputedHash(V2Plan(DeploymentPlanMode.Manual) with
            {
                Unattend = new DeploymentUnattend("unattend.xml", null, true)
            });
            DeploymentPlanStore.Save(plan, workspace.Root);
            ApprovalKey.WriteTrustFile(workspace.Root);

            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = workspace.Root },
                Interact(ExpectedToken, TokenFor(plan)));

            outcome.Succeeded.Should().BeFalse();
            outcome.ExitCode.Should().Be(StageExitCodes.Guard);
            outcome.Errors.Should().Contain(error => error.Contains("unattend 源文件不存在"));
            capture.Calls.Should().Be(0);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task V2_Tampered_Plan_After_Authorization_Is_Rejected()
    {
        var workspace = new TestWorkspace();
        try
        {
            var templates = workspace.CreateDirectory(Path.Combine("templates", "diskpart"));
            File.WriteAllText(Path.Combine(templates, "assign-letters.tpl"), "dummy");
            var authorized = DeploymentPlanHasher.Authorize(
                V2Plan(DeploymentPlanMode.Auto), AuthorizationSource.ExpertFinal, DateTimeOffset.UtcNow);
            DeploymentPlanStore.Save(authorized with { WindowsLabel = "TAMPERED" }, workspace.Root);

            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = workspace.Root, AutoFlag = true }, Interact());

            outcome.Succeeded.Should().BeFalse();
            outcome.ExitCode.Should().Be(StageExitCodes.Guard);
            outcome.Errors.Should().Contain(error => error.Contains("哈希不匹配"));
            capture.Calls.Should().Be(0);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task V2_Staging_Check_Blocks_When_Expected_File_Missing()
    {
        var workspace = new TestWorkspace();
        try
        {
            var templates = workspace.CreateDirectory(Path.Combine("templates", "diskpart"));
            File.WriteAllText(Path.Combine(templates, "assign-letters.tpl"), "dummy");
            var plan = DeploymentPlanHasher.WithComputedHash(V2Plan(DeploymentPlanMode.Manual) with
            {
                Staging = new DeploymentStaging(workspace.Root,
                [
                    new DeploymentExpectedFile(DeploymentPlanStore.PlanFileName, null, 0),
                    new DeploymentExpectedFile("templates\\diskpart\\assign-letters.tpl", null, 5),
                    new DeploymentExpectedFile("templates\\diskpart\\missing.tpl", null, 0)
                ])
            });
            DeploymentPlanStore.Save(plan, workspace.Root);

            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = workspace.Root },
                Interact());

            outcome.Succeeded.Should().BeFalse();
            outcome.ExitCode.Should().Be(StageExitCodes.Guard);
            outcome.Summary.Should().Contain("暂存目录自检失败");
            outcome.Errors.Should().Contain(error => error.Contains("缺少暂存文件"));
            capture.Calls.Should().Be(0);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task V2_Staging_Check_Blocks_When_Size_Mismatches()
    {
        var workspace = new TestWorkspace();
        try
        {
            var templates = workspace.CreateDirectory(Path.Combine("templates", "diskpart"));
            File.WriteAllText(Path.Combine(templates, "assign-letters.tpl"), "dummy");
            var plan = DeploymentPlanHasher.WithComputedHash(V2Plan(DeploymentPlanMode.Manual) with
            {
                Staging = new DeploymentStaging(workspace.Root,
                [
                    new DeploymentExpectedFile("templates\\diskpart\\assign-letters.tpl", null, 999)
                ])
            });
            DeploymentPlanStore.Save(plan, workspace.Root);

            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = workspace.Root },
                Interact());

            outcome.Succeeded.Should().BeFalse();
            outcome.ExitCode.Should().Be(StageExitCodes.Guard);
            outcome.Errors.Should().Contain(error => error.Contains("大小不一致"));
            capture.Calls.Should().Be(0);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task V2_Staging_Check_Passes_When_Expected_Files_Match()
    {
        var workspace = new TestWorkspace();
        try
        {
            var templates = workspace.CreateDirectory(Path.Combine("templates", "diskpart"));
            File.WriteAllText(Path.Combine(templates, "assign-letters.tpl"), "dummy");
            var plan = DeploymentPlanHasher.WithComputedHash(V2Plan(DeploymentPlanMode.Manual) with
            {
                Staging = new DeploymentStaging(workspace.Root,
                [
                    new DeploymentExpectedFile(DeploymentPlanStore.PlanFileName, null, 0),
                    new DeploymentExpectedFile("templates\\diskpart\\assign-letters.tpl", null, 5)
                ])
            });
            DeploymentPlanStore.Save(plan, workspace.Root);
            ApprovalKey.WriteTrustFile(workspace.Root);

            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = workspace.Root },
                Interact(ExpectedToken, TokenFor(plan)));

            outcome.Succeeded.Should().BeTrue();
            capture.Calls.Should().Be(1);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task V2_Plan_AuthorizationMismatch_IsRejected()
    {
        var workspace = new TestWorkspace();
        try
        {
            var templates = workspace.CreateDirectory(Path.Combine("templates", "diskpart"));
            File.WriteAllText(Path.Combine(templates, "assign-letters.tpl"), "dummy");
            var v2 = new DeploymentPlan
            {
                JobId = "job-1",
                Mode = DeploymentPlanMode.Probe,
                DiskNumber = 0,
                WindowsPartitionNumber = 3,
                EspPartitionNumber = 1,
                WindowsCapacityGb = 63,
                InstallIndex = 2,
                BootMode = DeployBootMode.Uefi,
                PlanSha256 = "a".PadLeft(64, 'a'),
                Authorization = new DeploymentAuthorization(
                    AuthorizationSource.NoviceStep3, DateTimeOffset.UtcNow, "b".PadLeft(64, 'b'), null, "nonce")
            };
            DeploymentPlanStore.Save(v2, workspace.Root);

            var capture = new DeployCapture();
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true), capture.Run);

            var outcome = await orchestrator.RunAsync(
                new PeGuidedRunRequest { StagingDirectory = workspace.Root }, Interact());

            outcome.Succeeded.Should().BeFalse();
            outcome.ExitCode.Should().Be(StageExitCodes.Guard);
            outcome.Errors.Should().Contain(error => error.Contains("授权"));
            capture.Calls.Should().Be(0);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task PrepareV2_Writes_Plan_Unattend_And_Templates()
    {
        var workspace = new TestWorkspace();
        try
        {
            var source = workspace.CreateDirectory("src-templates");
            File.WriteAllText(Path.Combine(source, "assign-letters.tpl"), "a");
            var staging = Path.Combine(workspace.Root, "staging");
            var plan = DeploymentPlanFactory.Build(new DeploymentPlanInput
            {
                Base = new PeGuidedPlanInput
                {
                    Mode = PeGuidedMode.Manual,
                    DiskNumber = 0,
                    WindowsPartitionNumber = 3,
                    EspPartitionNumber = 1,
                    WindowsPartitionSizeBytes = 63L * 1024 * 1024 * 1024,
                    InstallIndex = 2
                },
                JobId = "job-1",
                Unattend = new DeploymentUnattend("unattend.xml", null, true)
            });
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true));

            var outcome = await orchestrator.PrepareDeploymentPlanAsync(new DeploymentPlanPrepareRequest
            {
                StagingDirectory = staging,
                TemplatesRoot = source,
                Plan = plan,
                UnattendContent = "<unattend>custom</unattend>"
            });

            outcome.Succeeded.Should().BeTrue();
            outcome.CopiedTemplates.Should().Be(1);
            File.Exists(outcome.PlanFile).Should().BeTrue();
            File.Exists(Path.Combine(staging, "unattend.xml")).Should().BeTrue();
            File.ReadAllText(Path.Combine(staging, "unattend.xml")).Should().Be("<unattend>custom</unattend>");
            File.Exists(Path.Combine(staging, "templates", "diskpart", "assign-letters.tpl")).Should().BeTrue();

            var json = File.ReadAllText(outcome.PlanFile);
            json.Should().Contain("\"schemaVersion\": 2");
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task PrepareV2_Writes_External_FirstLogon_Scripts()
    {
        var workspace = new TestWorkspace();
        try
        {
            var source = workspace.CreateDirectory("src-templates");
            File.WriteAllText(Path.Combine(source, "assign-letters.tpl"), "a");
            var staging = Path.Combine(workspace.Root, "staging");
            var plan = DeploymentPlanFactory.Build(new DeploymentPlanInput
            {
                Base = new PeGuidedPlanInput
                {
                    Mode = PeGuidedMode.Manual,
                    DiskNumber = 0,
                    WindowsPartitionNumber = 3,
                    EspPartitionNumber = 1,
                    WindowsPartitionSizeBytes = 63L * 1024 * 1024 * 1024,
                    InstallIndex = 2
                },
                JobId = "job-scripts",
                Unattend = new DeploymentUnattend("unattend.xml", null, true)
            });
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true));

            var outcome = await orchestrator.PrepareDeploymentPlanAsync(new DeploymentPlanPrepareRequest
            {
                StagingDirectory = staging,
                TemplatesRoot = source,
                Plan = plan,
                UnattendContent = "<unattend>custom</unattend>",
                FirstLogonScripts = [new FirstLogonScriptFile("desktopops-firstlogon-001.ps1", "Write-Output '中文'")]
            });

            outcome.Succeeded.Should().BeTrue();
            var scriptPath = Path.Combine(staging, PeGuidedOrchestrator.FirstLogonScriptsDirectoryName, "desktopops-firstlogon-001.ps1");
            File.Exists(scriptPath).Should().BeTrue();
            File.ReadAllText(scriptPath).Should().Be("Write-Output '中文'");
            (await File.ReadAllBytesAsync(scriptPath)).Take(3).Should().Equal(0xEF, 0xBB, 0xBF);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task PrepareV2_Rejects_Invalid_Plan()
    {
        var workspace = new TestWorkspace();
        try
        {
            var source = workspace.CreateDirectory("src-templates");
            File.WriteAllText(Path.Combine(source, "assign-letters.tpl"), "a");
            var orchestrator = new PeGuidedOrchestrator(
                new Mock<IProcessRunner>().Object, new FakeProbe(isPe: true, elevated: true));

            var outcome = await orchestrator.PrepareDeploymentPlanAsync(new DeploymentPlanPrepareRequest
            {
                StagingDirectory = Path.Combine(workspace.Root, "staging"),
                TemplatesRoot = source,
                Plan = new DeploymentPlan { JobId = "  " },
                UnattendContent = null
            });

            outcome.Succeeded.Should().BeFalse();
            outcome.Errors.Should().Contain(error => error.Contains("jobId"));
        }
        finally
        {
            workspace.Dispose();
        }
    }
}
