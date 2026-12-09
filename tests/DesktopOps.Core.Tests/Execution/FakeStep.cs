using DesktopOps.Core.Execution;

namespace DesktopOps.Core.Tests.Execution;

internal sealed class FakeStep : IStep
{
    private readonly Func<StepContext, IProgress<StepProgress>?, CancellationToken, Task<StepResult>> _execute;

    public FakeStep(
        string id,
        Func<StepContext, IProgress<StepProgress>?, CancellationToken, Task<StepResult>> execute,
        string? displayName = null)
    {
        Id = id;
        _execute = execute;
        DisplayName = displayName ?? id;
    }

    public string Id { get; }

    public string DisplayName { get; }

    public string? Description => null;

    public int InvocationCount { get; private set; }

    public StepContext? LastContext { get; private set; }

    public Task<StepResult> ExecuteAsync(
        StepContext context,
        IProgress<StepProgress>? progress,
        CancellationToken cancellationToken)
    {
        InvocationCount++;
        LastContext = context;
        return _execute(context, progress, cancellationToken);
    }

    public static FakeStep Succeed(string id, Action? onExecute = null)
        => new(id, (_, _, _) =>
        {
            onExecute?.Invoke();
            return Task.FromResult(StepResult.Success(id, "ok"));
        });

    public static FakeStep Fail(string id)
        => new(id, (_, _, _) => Task.FromResult(StepResult.Failure(id, "failed")));
}
