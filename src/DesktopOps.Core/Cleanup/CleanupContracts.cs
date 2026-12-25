namespace DesktopOps.Core.Cleanup;

/// <summary>系统清理项的风险等级。</summary>
public enum CleanupRiskLevel
{
    Low,
    Medium,
    High
}

/// <summary>系统清理类别项。</summary>
public sealed record CleanupCategoryItem(
    string Id,
    string Name,
    string Description,
    CleanupRiskLevel RiskLevel,
    bool RequiresConfirmation,
    long EstimatedBytes,
    string GroupId = "",
    string GroupName = "",
    bool DefaultSelected = false,
    string? RecoveryNote = null);

/// <summary>系统清理扫描结果。</summary>
public sealed record CleanupScanResult(
    bool Available,
    string Message,
    IReadOnlyList<CleanupCategoryItem> Items);

/// <summary>系统清理执行请求；默认 dry-run，只有人工确认后才可关闭。需二次确认的项必须出现在 ConfirmedCategoryIds 中。</summary>
public sealed record CleanupRequest(
    IReadOnlyList<string> CategoryIds,
    bool DryRun = true,
    IReadOnlyList<string>? ConfirmedCategoryIds = null);

/// <summary>单个清理类别的执行结果。</summary>
public sealed record CleanupItemResult(string CategoryId, bool Succeeded, string Message, long FreedBytes = 0);

/// <summary>系统清理执行结果。</summary>
public sealed record CleanupExecutionResult(
    bool Succeeded,
    bool DryRun,
    string Message,
    IReadOnlyList<CleanupItemResult> Items);

/// <summary>预留的系统清理接口；扫描必须只读，实际执行需显式确认。</summary>
public interface ISystemCleanupService
{
    /// <summary>只读扫描可清理项与预计空间。</summary>
    Task<CleanupScanResult> ScanAsync(CancellationToken cancellationToken = default);

    /// <summary>执行清理或 dry-run，支持取消与进度回调。</summary>
    Task<CleanupExecutionResult> ExecuteAsync(
        CleanupRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}
