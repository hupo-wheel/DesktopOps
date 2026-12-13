using DesktopOps.Infrastructure.Dism;

namespace DesktopOps.Infrastructure.Tests.Pe;

internal sealed class FakeDismService : IDismService
{
    public List<bool> UnmountCommitCalls { get; } = [];

    public bool FailMount { get; set; }

    public bool FailCommit { get; set; }

    public Task<WimInfo> GetWimInfoAsync(
        string wimPath,
        int? imageIndex = null,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    public Task<DismOperationResult> AddDriverAsync(
        string mountedImagePath,
        string driverPath,
        bool recurse,
        DismExecutionOptions options,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    public Task<DismOperationResult> AddPackageAsync(
        string mountedImagePath,
        string packagePath,
        DismExecutionOptions options,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    public Task<DismOperationResult> MountImageAsync(
        string wimPath,
        int imageIndex,
        string mountDirectory,
        DismExecutionOptions options,
        CancellationToken cancellationToken = default)
        => Task.FromResult(CreateResult("Mount-Image", succeeded: !FailMount));

    public Task<DismOperationResult> UnmountImageAsync(
        string mountDirectory,
        bool commit,
        DismExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        UnmountCommitCalls.Add(commit);
        return Task.FromResult(CreateResult("Unmount-Image", succeeded: !(FailCommit && commit)));
    }

    private static DismOperationResult CreateResult(string operation, bool succeeded)
        => new(
            operation,
            operation,
            Executed: true,
            Succeeded: succeeded,
            Blocked: false,
            DryRun: false,
            ExitCode: succeeded ? 0 : 1,
            StandardOutput: string.Empty,
            StandardError: string.Empty,
            Message: succeeded ? "ok" : "fail");
}
