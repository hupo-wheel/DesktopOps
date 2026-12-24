using DesktopOps.Core.Cleanup;

namespace DesktopOps.Infrastructure.Cleanup;

/// <summary>尚未接入清理引擎时的系统清理占位实现，不触碰任何磁盘或注册表。</summary>
public sealed class UnconfiguredSystemCleanupService : ISystemCleanupService
{
    private const string UnavailableMessage = "对接接口已预留，尚未接入系统清理引擎；后续接入后仍遵循先只读扫描、人工确认后执行。";

    public Task<CleanupScanResult> ScanAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new CleanupScanResult(false, UnavailableMessage, Array.Empty<CleanupCategoryItem>()));
    }

    public Task<CleanupExecutionResult> ExecuteAsync(
        CleanupRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new CleanupExecutionResult(
            false,
            request.DryRun,
            "系统清理对接接口尚未接入，本次未执行任何清理操作。",
            Array.Empty<CleanupItemResult>()));
    }
}
