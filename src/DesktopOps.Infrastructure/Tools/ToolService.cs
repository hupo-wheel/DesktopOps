using System.Globalization;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Tools;

namespace DesktopOps.Infrastructure.Tools;

/// <summary>
/// 清单驱动的小工具服务：加载 manifests/tools/*.yaml 并按 kind 分派给已注册的 IToolHandler。
/// 当前仅预留目录与扩展点，未注册处理器时执行请求会明确失败而不会做任何系统变更。
/// </summary>
public sealed class ToolService : IToolService, IToolCatalogProvider
{
    private readonly Func<IReadOnlyList<ToolCatalog>> _catalogFactory;
    private readonly Dictionary<string, IToolHandler> _handlers;
    private readonly IStructuredLogger? _logger;
    private IReadOnlyList<ToolCatalog>? _catalogs;
    private string? _loadError;

    /// <summary>使用惰性清单工厂创建服务。</summary>
    /// <param name="catalogFactory">小工具清单工厂。</param>
    /// <param name="handlers">已注册的小工具处理器（按 Kind 分派）。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public ToolService(
        Func<IReadOnlyList<ToolCatalog>> catalogFactory,
        IEnumerable<IToolHandler>? handlers = null,
        IStructuredLogger? logger = null)
    {
        _catalogFactory = catalogFactory ?? throw new ArgumentNullException(nameof(catalogFactory));
        _handlers = (handlers ?? []).ToDictionary(handler => handler.Kind, StringComparer.OrdinalIgnoreCase);
        _logger = logger;
    }

    /// <summary>从清单目录加载并创建服务。</summary>
    /// <param name="manifestsDirectory">manifests/tools 目录。</param>
    /// <param name="handlers">已注册的小工具处理器（按 Kind 分派）。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    /// <returns>小工具服务。</returns>
    public static ToolService LoadFromDirectory(
        string manifestsDirectory,
        IEnumerable<IToolHandler>? handlers = null,
        IStructuredLogger? logger = null)
        => new(() => ToolCatalogLoader.LoadDirectory(manifestsDirectory), handlers, logger);

    /// <inheritdoc />
    public Task<ToolCatalogResult> GetCatalogAsync(CancellationToken cancellationToken = default)
        => ListAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<ToolCatalogResult> ListAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var catalogs = EnsureCatalogs();
        if (catalogs is null)
        {
            var message = "小工具清单加载失败：" + _loadError;
            await LogAsync(LogLevel.Warning, "tools.list-failed", null, new Dictionary<string, object?>
            {
                ["error"] = _loadError
            }).ConfigureAwait(false);
            return new ToolCatalogResult(false, message, []);
        }

        var items = catalogs
            .SelectMany(catalog => catalog.Tools.Select(item => (Tool: item, Policy: catalog.RoutePolicy)))
            .Select(entry => ToDescriptor(entry.Tool, entry.Policy))
            .ToList();
        await LogAsync(LogLevel.Information, "tools.listed", null, new Dictionary<string, object?>
        {
            ["toolCount"] = items.Count
        }).ConfigureAwait(false);
        var summary = items.Count == 0
            ? "小工具目录已加载：当前未配置具体工具。"
            : string.Create(CultureInfo.CurrentCulture, $"小工具目录已加载：共 {items.Count} 项。");
        return new ToolCatalogResult(true, summary, items);
    }

    /// <inheritdoc />
    public async Task<ToolStatus> GetStatusAsync(string toolId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(toolId))
        {
            return new ToolStatus(ToolStatusKind.Unknown, "未指定小工具 id。");
        }

        var catalogs = EnsureCatalogs();
        if (catalogs is null)
        {
            return new ToolStatus(ToolStatusKind.Error, "小工具清单加载失败：" + _loadError);
        }

        var tool = catalogs
            .SelectMany(catalog => catalog.Tools.Select(item => (Tool: item, Policy: catalog.RoutePolicy)))
            .Select(entry => ToDescriptor(entry.Tool, entry.Policy))
            .FirstOrDefault(item => string.Equals(item.Id, toolId, StringComparison.Ordinal));
        if (tool is null)
        {
            return new ToolStatus(ToolStatusKind.Unknown, "未找到小工具：" + toolId);
        }

        if (!_handlers.TryGetValue(tool.Kind, out var handler) || handler is not IToolStatusHandler statusHandler)
        {
            return new ToolStatus(ToolStatusKind.Unknown, string.Empty);
        }

        try
        {
            var status = await statusHandler.GetStatusAsync(tool, cancellationToken).ConfigureAwait(false);
            return status ?? new ToolStatus(ToolStatusKind.Unknown, string.Empty);
        }
#pragma warning disable CA1031 // 状态探测故障转为未知状态，不阻断列表加载
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return new ToolStatus(ToolStatusKind.Error, "状态探测失败：" + exception.Message);
        }
    }

    /// <inheritdoc />
    public async Task<ToolExecutionResult> ExecuteAsync(
        ToolExecutionRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.ToolId))
        {
            return new ToolExecutionResult(false, request.DryRun, "未指定小工具 id。");
        }

        var catalogs = EnsureCatalogs();
        if (catalogs is null)
        {
            return new ToolExecutionResult(false, request.DryRun, "小工具清单加载失败：" + _loadError);
        }

        var allItems = catalogs
            .SelectMany(catalog => catalog.Tools.Select(item => (Tool: item, Policy: catalog.RoutePolicy)))
            .Select(entry => ToDescriptor(entry.Tool, entry.Policy))
            .ToList();
        var tool = allItems.FirstOrDefault(item => string.Equals(item.Id, request.ToolId, StringComparison.Ordinal));
        if (tool is null)
        {
            return new ToolExecutionResult(false, request.DryRun, "未找到小工具：" + request.ToolId);
        }

        if (tool.RequiresConfirmation && !request.Confirmed)
        {
            await LogAsync(LogLevel.Warning, "tools.rejected", tool.Id, new Dictionary<string, object?>
            {
                ["reason"] = "confirmation-required",
                ["dryRun"] = request.DryRun
            }).ConfigureAwait(false);
            return new ToolExecutionResult(false, request.DryRun, "小工具 " + tool.Id + " 需要显式二次确认后才能执行。");
        }

        if (!_handlers.TryGetValue(tool.Kind, out var handler))
        {
            await LogAsync(LogLevel.Warning, "tools.rejected", tool.Id, new Dictionary<string, object?>
            {
                ["reason"] = "handler-not-registered",
                ["kind"] = tool.Kind
            }).ConfigureAwait(false);
            return new ToolExecutionResult(false, request.DryRun, "尚未注册小工具处理器：" + tool.Kind + "（接口已预留，待接入具体实现）。");
        }

        ToolExecutionResult result;
        try
        {
            result = await handler.ExecuteAsync(tool, request, progress, cancellationToken).ConfigureAwait(false);
            result ??= new ToolExecutionResult(false, request.DryRun, "小工具处理器返回了空结果。");
        }
#pragma warning disable CA1031 // 处理器故障需要转成失败结果，不能穿透到界面
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            result = new ToolExecutionResult(false, request.DryRun, "小工具执行失败：" + exception.Message);
        }

        await LogAsync(
            result.Succeeded ? LogLevel.Information : LogLevel.Warning,
            "tools.executed",
            tool.Id,
            new Dictionary<string, object?>
            {
                ["kind"] = tool.Kind,
                ["dryRun"] = result.DryRun,
                ["succeeded"] = result.Succeeded,
                ["message"] = result.Message
            }).ConfigureAwait(false);
        return result;
    }

    private IReadOnlyList<ToolCatalog>? EnsureCatalogs()
    {
        if (_catalogs is not null)
        {
            return _catalogs;
        }

        if (_loadError is not null)
        {
            return null;
        }

        try
        {
            _catalogs = _catalogFactory();
        }
        catch (Exception exception) when (
            exception is ToolCatalogException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            _loadError = exception.Message;
        }

        return _catalogs;
    }

    private static ToolDescriptor ToDescriptor(ToolManifestItem item, Software.RoutePolicySection? routePolicy)
        => new(
            item.Id!,
            item.Name!,
            item.Description!,
            item.Kind!,
            ParseRiskLevel(item.RiskLevel!),
            item.RequiresConfirmation,
            item.SupportsDryRun,
            item.Group ?? string.Empty,
            item.Recovery)
        {
            Script = item.Script ?? string.Empty,
            Arguments = item.Args ?? [],
            TimeoutMinutes = item.TimeoutMinutes,
            Source = item.Source ?? string.Empty,
            License = item.License ?? string.Empty,
            Version = item.Version ?? string.Empty,
            HomepageUrl = item.Homepage ?? string.Empty,
            Url = item.Url ?? string.Empty,
            DownloadUrl = item.DownloadUrl ?? string.Empty,
            Sha256 = item.Sha256 ?? string.Empty,
            FileName = item.FileName ?? string.Empty,
            InstallArgs = item.InstallArgs ?? [],
            Detect = item.Detect ?? string.Empty,
            ConflictsWith = item.ConflictsWith ?? [],
            ActionLabel = item.ActionLabel ?? string.Empty,
            RoutePolicy = routePolicy is null
                ? null
                : new ToolRoutePolicy(
                    (routePolicy.GithubMirrors ?? []).Select(mirror => new ToolMirror(mirror.Id ?? string.Empty, mirror.Prefix ?? string.Empty)).ToList())
        };

    private static ToolRiskLevel ParseRiskLevel(string riskLevel) => riskLevel switch
    {
        "low" => ToolRiskLevel.Low,
        "medium" => ToolRiskLevel.Medium,
        "high" => ToolRiskLevel.High,
        _ => throw new InvalidOperationException("未知的小工具风险等级：" + riskLevel)
    };

    private Task LogAsync(LogLevel level, string message, string? toolId, Dictionary<string, object?> properties)
        => _logger is null
            ? Task.CompletedTask
            : _logger.LogAsync(LogEntry.Create(level, message, toolId, properties), CancellationToken.None);
}
