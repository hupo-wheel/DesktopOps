using DesktopOps.Core.Execution;
using DesktopOps.Core.Logging;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Execution;

public sealed class ExecutionOrchestratorTests
{
    [Fact]
    public async Task Runs_Steps_In_Order_And_Completes()
    {
        var order = new List<string>();
        var steps = new IStep[]
        {
            FakeStep.Succeed("prepare", () => order.Add("prepare")),
            FakeStep.Succeed("apply", () => order.Add("apply"))
        };
        var sink = new InMemoryLogSink();
        var orchestrator = new ExecutionOrchestrator(steps, new StructuredLogger([sink]));
        var progress = new CollectingProgress<RunProgress>();

        var result = await orchestrator.RunAsync(new ExecutionRequest("smoke"), progress);

        result.State.Should().Be(ExecutionState.Completed);
        result.Succeeded.Should().BeTrue();
        result.Steps.Select(step => step.Step.Id).Should().Equal("prepare", "apply");
        order.Should().Equal("prepare", "apply");
        result.Steps.Should().OnlyContain(step => step.Result.IsSuccess);
        progress.Items.Should().NotBeEmpty();
        sink.Snapshot().Should().Contain(entry => entry.Message == "run.completed");
        sink.Snapshot().Count(entry => entry.Message == "step.started").Should().Be(2);
    }

    [Fact]
    public async Task Stops_After_Failure_By_Default()
    {
        var first = FakeStep.Fail("first");
        var second = FakeStep.Succeed("second");
        var orchestrator = CreateOrchestrator(first, second);

        var result = await orchestrator.RunAsync(new ExecutionRequest("failure"));

        result.State.Should().Be(ExecutionState.Failed);
        result.Steps.Should().ContainSingle();
        first.InvocationCount.Should().Be(1);
        second.InvocationCount.Should().Be(0);
    }

    [Fact]
    public async Task Continues_After_Failure_When_Configured()
    {
        var first = FakeStep.Fail("first");
        var second = FakeStep.Succeed("second");
        var orchestrator = CreateOrchestrator(
            new ExecutionOptions(StopOnFailure: false),
            first,
            second);

        var result = await orchestrator.RunAsync(new ExecutionRequest("continue"));

        result.State.Should().Be(ExecutionState.Failed);
        result.Steps.Select(step => step.Step.Id).Should().Equal("first", "second");
        second.InvocationCount.Should().Be(1);
    }

    [Fact]
    public async Task Propagates_DryRun_To_Step_Context()
    {
        StepContext? captured = null;
        var step = new FakeStep("plan", (context, _, _) =>
        {
            captured = context;
            return Task.FromResult(StepResult.Success("plan", "planned"));
        });
        var orchestrator = CreateOrchestrator(step);

        var result = await orchestrator.RunAsync(new ExecutionRequest("dry-run", DryRun: true));

        result.DryRun.Should().BeTrue();
        captured.Should().NotBeNull();
        captured!.DryRun.Should().BeTrue();
        captured.RunName.Should().Be("dry-run");
    }

    [Fact]
    public async Task Converts_Step_Exception_To_Failed_Result()
    {
        var step = new FakeStep("explode", (_, _, _) => throw new InvalidOperationException("boom"));
        var orchestrator = CreateOrchestrator(step);

        var result = await orchestrator.RunAsync(new ExecutionRequest("exception"));

        result.State.Should().Be(ExecutionState.Failed);
        result.Steps.Should().ContainSingle();
        result.Steps[0].Result.Exception.Should().BeOfType<InvalidOperationException>();
        result.Steps[0].Result.Message.Should().Be("boom");
    }

    [Fact]
    public async Task Reports_Step_Progress()
    {
        var step = new FakeStep("copy", (_, progress, _) =>
        {
            progress?.Report(new StepProgress("copy", 25, "quarter"));
            progress?.Report(new StepProgress("copy", 75, "three quarters"));
            return Task.FromResult(StepResult.Success("copy", "done"));
        });
        var runProgress = new CollectingProgress<RunProgress>();
        var orchestrator = CreateOrchestrator(step);

        await orchestrator.RunAsync(new ExecutionRequest("progress"), runProgress);

        runProgress.Items.Should().Contain(item =>
            item.CurrentStepId == "copy" && item.CurrentStepPercent == 25 && item.Message == "quarter");
        runProgress.Items.Should().Contain(item =>
            item.CurrentStepId == "copy" && item.CurrentStepPercent == 75);
    }

    [Fact]
    public async Task Marks_Run_Cancelled_When_Step_Observes_Cancellation()
    {
        using var cts = new CancellationTokenSource();
        var step = new FakeStep("wait", async (_, _, cancellationToken) =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return StepResult.Success("wait");
        });
        var orchestrator = CreateOrchestrator(step);

        var result = await orchestrator.RunAsync(new ExecutionRequest("cancel"), cancellationToken: cts.Token);

        result.State.Should().Be(ExecutionState.Cancelled);
        result.Steps.Should().ContainSingle();
        result.Steps[0].Result.Status.Should().Be(StepStatus.Cancelled);
    }

    [Fact]
    public async Task Marks_Run_Cancelled_When_Step_Returns_Cancelled()
    {
        var step = new FakeStep("stop", (_, _, _) => Task.FromResult(StepResult.Cancel("stop", "stopped")));
        var orchestrator = CreateOrchestrator(step);

        var result = await orchestrator.RunAsync(new ExecutionRequest("return-cancel"));

        result.State.Should().Be(ExecutionState.Cancelled);
        result.Steps.Should().ContainSingle();
    }

    [Fact]
    public async Task Rejects_Mismatched_Step_Result_Id()
    {
        var step = new FakeStep("expected", (_, _, _) => Task.FromResult(StepResult.Success("other", "wrong")));
        var orchestrator = CreateOrchestrator(step);

        var result = await orchestrator.RunAsync(new ExecutionRequest("mismatch"));

        result.State.Should().Be(ExecutionState.Failed);
        result.Steps[0].Result.Message.Should().Contain("不匹配");
    }

    [Fact]
    public void Rejects_Duplicate_Step_Ids()
    {
        var steps = new IStep[] { FakeStep.Succeed("duplicate"), FakeStep.Succeed("duplicate") };

        var action = () => _ = new ExecutionOrchestrator(steps, new StructuredLogger([]));

        action.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task Skipped_Step_Does_Not_Fail_Run()
    {
        var step = new FakeStep("skip", (_, _, _) => Task.FromResult(StepResult.Skip("skip", "not applicable")));
        var orchestrator = CreateOrchestrator(step);

        var result = await orchestrator.RunAsync(new ExecutionRequest("skip"));

        result.State.Should().Be(ExecutionState.Completed);
        result.Steps[0].Result.Status.Should().Be(StepStatus.Skipped);
    }

    private static ExecutionOrchestrator CreateOrchestrator(params IStep[] steps)
        => new(steps, new StructuredLogger([]));

    private static ExecutionOrchestrator CreateOrchestrator(ExecutionOptions options, params IStep[] steps)
        => new(steps, new StructuredLogger([]), options);
}
