using DesktopOps.Core.Execution;
using DesktopOps.Core.Logging;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Execution;

public sealed class JournaledExecutionRunnerTests
{
    private readonly InMemoryJournalStore _store = new();

    [Fact]
    public async Task RunAsync_Skips_Completed_Steps_On_Rerun()
    {
        _store.Put("plan1", Entry("m1", StepStatus.Succeeded, attempts: 1));
        var runner = new JournaledExecutionRunner(_store);
        var steps = new IStep[]
        {
            new FakeStep("m1", () => throw new InvalidOperationException("不应被执行")),
            new FakeStep("m2", () => StepResult.Success("m2"))
        };

        var result = await runner.RunAsync("plan1", steps, CreateContext());

        result.Succeeded.Should().BeTrue();
        result.SkippedStepIds.Should().Equal("m1");
        result.Executed.Should().ContainSingle(step => step.StepId == "m2");
        _store.Get("plan1")["m2"].Status.Should().Be(StepStatus.Succeeded);
    }

    [Fact]
    public async Task RunAsync_Stops_On_Failure_And_Records_Journal()
    {
        var runner = new JournaledExecutionRunner(_store);
        var steps = new IStep[]
        {
            new FakeStep("a", () => StepResult.Success("a")),
            new FakeStep("b", () => StepResult.Failure("b", "模拟失败")),
            new FakeStep("c", () => StepResult.Success("c"))
        };

        var result = await runner.RunAsync("plan1", steps, CreateContext());

        result.Succeeded.Should().BeFalse();
        result.FailedStepId.Should().Be("b");
        result.Executed.Should().HaveCount(2);
        _store.Get("plan1").Should().ContainKey("a");
        _store.Get("plan1")["b"].Status.Should().Be(StepStatus.Failed);
        _store.Get("plan1").Should().NotContainKey("c");
    }

    [Fact]
    public async Task RunAsync_Increments_Attempts_On_Rerun()
    {
        _store.Put("plan1", Entry("b", StepStatus.Failed, attempts: 1));
        var runner = new JournaledExecutionRunner(_store);
        var steps = new IStep[] { new FakeStep("b", () => StepResult.Success("b")) };

        var result = await runner.RunAsync("plan1", steps, CreateContext());

        result.Succeeded.Should().BeTrue();
        _store.Get("plan1")["b"].Status.Should().Be(StepStatus.Succeeded);
        _store.Get("plan1")["b"].Attempts.Should().Be(2);
    }

    [Fact]
    public async Task RunAsync_Converts_Step_Exception_To_Failure()
    {
        var runner = new JournaledExecutionRunner(_store);
        var steps = new IStep[]
        {
            new FakeStep("x", () => throw new InvalidOperationException("boom"))
        };

        var result = await runner.RunAsync("plan1", steps, CreateContext());

        result.Succeeded.Should().BeFalse();
        result.FailedStepId.Should().Be("x");
        result.Executed.Should().ContainSingle();
        result.Executed[0].Status.Should().Be(StepStatus.Failed);
        result.Executed[0].Message.Should().Contain("boom");
        _store.Get("plan1")["x"].Status.Should().Be(StepStatus.Failed);
    }

    [Fact]
    public async Task RunAsync_Rejects_Duplicate_Step_Ids()
    {
        var runner = new JournaledExecutionRunner(_store);
        var steps = new IStep[]
        {
            new FakeStep("m1", () => StepResult.Success("m1")),
            new FakeStep("m1", () => StepResult.Success("m1"))
        };

        var act = () => runner.RunAsync("plan1", steps, CreateContext());

        await act.Should().ThrowAsync<ArgumentException>();
    }

    private static StepContext CreateContext()
        => new(Guid.NewGuid(), "P4A-Tests", dryRun: false, new StructuredLogger([new InMemoryLogSink()]));

    private static StepJournalEntry Entry(string id, StepStatus status, int attempts)
        => new(id, status, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, attempts, null);

    private sealed class FakeStep(string id, Func<StepResult> execute) : IStep
    {
        public string Id => id;

        public string DisplayName => id;

        public string? Description => null;

        public Task<StepResult> ExecuteAsync(
            StepContext context,
            IProgress<StepProgress>? progress,
            CancellationToken cancellationToken)
            => Task.FromResult(execute());
    }

    private sealed class InMemoryJournalStore : IStepJournalStore
    {
        private readonly Dictionary<string, Dictionary<string, StepJournalEntry>> _journals =
            new(StringComparer.Ordinal);

        public Dictionary<string, StepJournalEntry> Get(string planId)
        {
            if (!_journals.TryGetValue(planId, out var steps))
            {
                steps = new Dictionary<string, StepJournalEntry>(StringComparer.Ordinal);
                _journals[planId] = steps;
            }

            return steps;
        }

        public void Put(string planId, StepJournalEntry entry) => Get(planId)[entry.StepId] = entry;

        public Task<ExecutionJournal?> LoadAsync(
            string planId,
            CancellationToken cancellationToken = default)
            => Task.FromResult(_journals.TryGetValue(planId, out var steps)
                ? new ExecutionJournal(
                    planId,
                    new Dictionary<string, StepJournalEntry>(steps, StringComparer.Ordinal))
                : (ExecutionJournal?)null);

        public Task SaveStepAsync(
            string planId,
            StepJournalEntry entry,
            CancellationToken cancellationToken = default)
        {
            Put(planId, entry);
            return Task.CompletedTask;
        }
    }
}
