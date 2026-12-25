using DesktopOps.Core.Tools;

namespace DesktopOps.Infrastructure.Tools;

/// <summary>
/// kind=link 的小工具处理器：只打开清单声明的 HTTPS 页面（如致美化、OldNewExplorer 官方页），
/// 不下载、不移植、不修改系统。
/// </summary>
public sealed class LinkToolHandler : IToolHandler, IToolStatusHandler
{
    /// <summary>处理器类型标识。</summary>
    public const string HandlerKind = "link";

    private readonly IUrlLauncher _launcher;
    private readonly IToolSystemProbe _probe;

    /// <summary>创建处理器。</summary>
    public LinkToolHandler(IUrlLauncher launcher, IToolSystemProbe probe)
    {
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
    }

    /// <inheritdoc />
    public string Kind => HandlerKind;

    /// <inheritdoc />
    public Task<ToolStatus> GetStatusAsync(ToolDescriptor tool, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.Equals(tool.Detect, "oldnewexplorer", StringComparison.Ordinal))
        {
            return Task.FromResult(_probe.IsOldNewExplorerInstalled()
                ? new ToolStatus(ToolStatusKind.Installed, "已检测到 OldNewExplorer 已安装。")
                : new ToolStatus(ToolStatusKind.NotInstalled, "未检测到 OldNewExplorer，可打开官方页面手动安装。"));
        }

        return Task.FromResult(new ToolStatus(ToolStatusKind.Ready, "在线资源，点击打开官方页面。"));
    }

    /// <inheritdoc />
    public async Task<ToolExecutionResult> ExecuteAsync(
        ToolDescriptor tool,
        ToolExecutionRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(request);
        if (!Uri.TryCreate(tool.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return new ToolExecutionResult(false, request.DryRun, "链接小工具缺少合法的 HTTPS 地址。");
        }

        if (request.DryRun)
        {
            progress?.Report(1);
            return new ToolExecutionResult(true, true, "预演：将打开官方页面 " + uri.AbsoluteUri + "（未实际打开）。");
        }

        var opened = await _launcher.OpenAsync(uri, cancellationToken).ConfigureAwait(false);
        progress?.Report(1);
        return opened
            ? new ToolExecutionResult(true, false, "已打开官方页面：" + uri.AbsoluteUri)
            : new ToolExecutionResult(false, false, "未能打开官方页面，请手动访问：" + uri.AbsoluteUri);
    }
}
