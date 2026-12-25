namespace DesktopOps.Core.Tools;

/// <summary>重装后小工具的风险等级。</summary>
public enum ToolRiskLevel
{
    Low,
    Medium,
    High
}

/// <summary>小工具目录条目（由 manifests/tools/*.yaml 声明）。</summary>
/// <param name="Id">跨清单唯一的工具标识。</param>
/// <param name="Name">显示名称。</param>
/// <param name="Description">功能说明。</param>
/// <param name="Kind">处理器类型（与 IToolHandler.Kind 对应）。</param>
/// <param name="RiskLevel">风险等级。</param>
/// <param name="RequiresConfirmation">是否必须显式二次确认。</param>
/// <param name="SupportsDryRun">是否支持只读预演。</param>
/// <param name="Group">界面分组。</param>
/// <param name="RecoveryNote">回滚/恢复说明。</param>
public sealed record ToolDescriptor(
    string Id,
    string Name,
    string Description,
    string Kind,
    ToolRiskLevel RiskLevel,
    bool RequiresConfirmation,
    bool SupportsDryRun,
    string Group = "",
    string? RecoveryNote = null)
{
    /// <summary>kind=python 时脚本相对路径（相对 manifests/tools/scripts）。</summary>
    public string Script { get; init; } = string.Empty;

    /// <summary>传给工具或脚本的参数。</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>执行超时（分钟，1..240）。</summary>
    public int TimeoutMinutes { get; init; } = 10;
}

/// <summary>小工具目录查询结果。</summary>
/// <param name="Available">清单是否可用。</param>
/// <param name="Message">状态说明。</param>
/// <param name="Items">清单中声明的工具。</param>
public sealed record ToolCatalogResult(
    bool Available,
    string Message,
    IReadOnlyList<ToolDescriptor> Items);

/// <summary>一次小工具执行请求；默认 dry-run，需二次确认的工具必须显式 Confirmed。</summary>
/// <param name="ToolId">工具标识。</param>
/// <param name="DryRun">true 时只预演，不做任何系统变更。</param>
/// <param name="Confirmed">用户是否已对需二次确认的工具明确确认。</param>
public sealed record ToolExecutionRequest(
    string ToolId,
    bool DryRun = true,
    bool Confirmed = false);

/// <summary>单个小工具的执行结果。</summary>
/// <param name="Succeeded">是否成功。</param>
/// <param name="DryRun">是否为预演结果。</param>
/// <param name="Message">结果说明。</param>
public sealed record ToolExecutionResult(bool Succeeded, bool DryRun, string Message);

/// <summary>小工具目录提供程序接口（预留）。</summary>
public interface IToolCatalogProvider
{
    /// <summary>读取小工具目录；清单缺失或非法时返回 Available=false，不抛出。</summary>
    Task<ToolCatalogResult> GetCatalogAsync(CancellationToken cancellationToken = default);
}

/// <summary>小工具执行服务接口（预留）：列出清单中的工具，并按 kind 分派给已注册的处理器。</summary>
public interface IToolService
{
    /// <summary>读取小工具目录。</summary>
    Task<ToolCatalogResult> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>执行或预演指定小工具。</summary>
    Task<ToolExecutionResult> ExecuteAsync(
        ToolExecutionRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 小工具处理器扩展点（预留）：按清单中的 kind 注册实现。
/// 处理器必须支持 dry-run；涉及外部命令必须经 IProcessRunner，破坏性操作须二次确认并提供回滚说明。
/// </summary>
public interface IToolHandler
{
    /// <summary>处理的工具类型，与清单条目的 kind 一致。</summary>
    string Kind { get; }

    /// <summary>执行或预演单个小工具。</summary>
    Task<ToolExecutionResult> ExecuteAsync(
        ToolDescriptor tool,
        ToolExecutionRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken);
}
