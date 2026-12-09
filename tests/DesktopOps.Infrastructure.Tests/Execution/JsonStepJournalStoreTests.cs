using DesktopOps.Core.Execution;
using DesktopOps.Infrastructure.Execution;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Execution;

public sealed class JsonStepJournalStoreTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task SaveStepAsync_Persists_And_Loads()
    {
        var store = new JsonStepJournalStore(_workspace.CreateDirectory("state"));
        var entry = new StepJournalEntry(
            "m1",
            StepStatus.Succeeded,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            1,
            "done");

        await store.SaveStepAsync("plan1", entry);

        var journal = await store.LoadAsync("plan1");
        journal.Should().NotBeNull();
        journal!.PlanId.Should().Be("plan1");
        journal.Steps["m1"].Status.Should().Be(StepStatus.Succeeded);
        journal.Steps["m1"].Attempts.Should().Be(1);
        journal.Steps["m1"].Message.Should().Be("done");
    }

    [Fact]
    public async Task SaveStepAsync_Merges_Entries()
    {
        var store = new JsonStepJournalStore(_workspace.CreateDirectory("state"));

        await store.SaveStepAsync("plan1", Entry("a", StepStatus.Succeeded));
        await store.SaveStepAsync("plan1", Entry("b", StepStatus.Failed));

        var journal = await store.LoadAsync("plan1");
        journal!.Steps.Keys.Should().BeEquivalentTo(["a", "b"]);
    }

    [Fact]
    public async Task LoadAsync_Returns_Null_For_Corrupt_File()
    {
        var directory = _workspace.CreateDirectory("state");
        await File.WriteAllTextAsync(Path.Combine(directory, "broken.json"), "{not json");
        var store = new JsonStepJournalStore(directory);

        (await store.LoadAsync("broken")).Should().BeNull();
    }

    [Fact]
    public async Task LoadAsync_Returns_Null_When_Missing()
    {
        var store = new JsonStepJournalStore(_workspace.CreateDirectory("state"));

        (await store.LoadAsync("missing")).Should().BeNull();
    }

    [Fact]
    public void GetJournalPath_Honors_File_Name_Override()
    {
        var store = new JsonStepJournalStore(_workspace.Root, "custom.json");

        store.GetJournalPath("plan1").Should()
            .Be(Path.Combine(Path.GetFullPath(_workspace.Root), "custom.json"));
    }

    [Fact]
    public void Constructor_Rejects_Invalid_File_Name()
    {
        var act = () => new JsonStepJournalStore(_workspace.Root, "..\\evil.json");

        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("a/b")]
    public void GetJournalPath_Rejects_Invalid_PlanId(string planId)
    {
        var store = new JsonStepJournalStore(_workspace.Root);

        var act = () => store.GetJournalPath(planId);

        act.Should().Throw<ArgumentException>();
    }

    private static StepJournalEntry Entry(string id, StepStatus status)
        => new(id, status, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1, null);
}
