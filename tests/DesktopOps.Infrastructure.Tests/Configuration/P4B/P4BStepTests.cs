using DesktopOps.Core.Execution;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Remote;
using DesktopOps.Infrastructure.Configuration.P4B;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Configuration.P4B;

public sealed class P4BStepTests
{
    [Fact]
    public async Task Redline_Real_Without_Approval_Skips_And_Never_Calls()
    {
        var executor = new FakeExecutor { JsonToReturn = OutputJson(verified: true) };
        var step = CreateStep(executor, requiresApproval: true, approvals: []);

        var result = await step.ExecuteAsync(CreateContext(dryRun: false), null, CancellationToken.None);

        result.Status.Should().Be(StepStatus.Skipped);
        result.Message.Should().Contain("--approve");
        executor.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Redline_DryRun_Executes_And_Reports_Plan()
    {
        var executor = new FakeExecutor { JsonToReturn = OutputJson(verified: true) };
        var step = CreateStep(executor, requiresApproval: true, approvals: []);

        var result = await step.ExecuteAsync(CreateContext(dryRun: true), null, CancellationToken.None);

        result.Status.Should().Be(StepStatus.Succeeded);
        result.Message.Should().Contain("dry-run");
        executor.Requests.Should().ContainSingle().Which.Name.Should().Be("B21-timezone");
    }

    [Fact]
    public async Task Approved_Real_Unverified_Fails()
    {
        var executor = new FakeExecutor { JsonToReturn = OutputJson(verified: false) };
        var step = CreateStep(executor, requiresApproval: true, approvals: ["B21"]);

        var result = await step.ExecuteAsync(CreateContext(dryRun: false), null, CancellationToken.None);

        result.Status.Should().Be(StepStatus.Failed);
        result.Message.Should().Contain("回读验证未通过");
    }

    [Fact]
    public async Task Null_Script_Skips()
    {
        var executor = new FakeExecutor();
        var step = new P4BRemoteStep(
            "B72-optional-features",
            "特性",
            null,
            executor,
            _ => null,
            requiresApproval: false,
            approvals: []);

        var result = await step.ExecuteAsync(CreateContext(dryRun: false), null, CancellationToken.None);

        result.Status.Should().Be(StepStatus.Skipped);
        executor.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Success_Message_Includes_Change_And_Skip_Counts()
    {
        var executor = new FakeExecutor { JsonToReturn = OutputJson(verified: true) };
        var step = CreateStep(executor, requiresApproval: false, approvals: []);

        var result = await step.ExecuteAsync(CreateContext(dryRun: false), null, CancellationToken.None);

        result.Status.Should().Be(StepStatus.Succeeded);
        result.Message.Should().Contain("2 项变更").And.Contain("1 项跳过");
        result.Data.Should().ContainKey("output");
    }

    [Fact]
    public async Task Failed_Transport_Reports_Target_And_ExitCode()
    {
        var executor = new FakeExecutor { Succeeded = false };
        var step = CreateStep(executor, requiresApproval: false, approvals: []);

        var result = await step.ExecuteAsync(CreateContext(dryRun: false), null, CancellationToken.None);

        result.Status.Should().Be(StepStatus.Failed);
        result.Message.Should().Contain("10.0.0.9:5985").And.Contain("退出码 1");
    }

    [Fact]
    public void IsApproved_Supports_Prefix()
    {
        P4BRemoteStep.IsApproved("B11-secedit-apply", ["B11"]).Should().BeTrue();
        P4BRemoteStep.IsApproved("B80-sample-pkg", ["B80-"]).Should().BeTrue();
        P4BRemoteStep.IsApproved("B20-region", ["B11"]).Should().BeFalse();
        P4BRemoteStep.IsApproved("B11-secedit-apply", ["B1"]).Should().BeFalse();
    }

    private static P4BRemoteStep CreateStep(
        FakeExecutor executor,
        bool requiresApproval,
        IReadOnlyCollection<string> approvals)
        => new(
            "B21-timezone",
            "时区",
            null,
            executor,
            _ => P4BScripts.BuildTimezoneApply("China Standard Time", dryRun: true),
            requiresApproval,
            approvals);

    private static StepContext CreateContext(bool dryRun)
        => new(
            Guid.NewGuid(),
            "test",
            dryRun,
            new StructuredLogger([new InMemoryLogSink()]));

    private static string OutputJson(bool verified)
        => """
        {"stepId":"B21-timezone","dryRun":false,"changes":[{"target":"timezone","current":"UTC","desired":"CST","action":"set"},{"target":"w32time","current":"auto","desired":"automatic","action":"set"}],"skipped":[{"target":"x","reason":"already"}],"verified":VERIFIED,"wouldChange":true,"rebootRequired":false,"details":null}
        """.Replace("VERIFIED", verified ? "true" : "false", StringComparison.Ordinal);

    private sealed class FakeExecutor : IRemoteExecutor
    {
        public RemoteTarget Target { get; } = new("10.0.0.9");

        public List<RemoteRequest> Requests { get; } = [];

        public string? JsonToReturn { get; init; }

        public bool Succeeded { get; init; } = true;

        public Task<RemoteResult> RunAsync(RemoteRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(new RemoteResult(
                Succeeded,
                Succeeded ? 0 : 1,
                Succeeded ? JsonToReturn : null,
                string.Empty,
                Succeeded ? string.Empty : "boom",
                TimeSpan.FromMilliseconds(5),
                1,
                Succeeded ? null : "boom"));
        }
    }
}
