using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Software;

namespace DesktopOps.Infrastructure.Tools;

/// <summary>
/// kind=download-install 的小工具处理器：经加权选路下载固定版本安装包并校验 SHA256，
/// 再经 IProcessRunner 运行安装程序（参数为空时以交互向导方式运行），安装结束后自动探测状态。
/// </summary>
public sealed class DownloadInstallToolHandler : IToolHandler, IToolStatusHandler
{
    /// <summary>处理器类型标识。</summary>
    public const string HandlerKind = "download-install";

    private readonly IToolArtifactDownloader _downloader;
    private readonly IProcessRunner _processRunner;
    private readonly IToolSystemProbe _probe;

    /// <summary>创建处理器。</summary>
    public DownloadInstallToolHandler(
        IToolArtifactDownloader downloader,
        IProcessRunner processRunner,
        IToolSystemProbe probe)
    {
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
    }

    /// <inheritdoc />
    public string Kind => HandlerKind;

    /// <inheritdoc />
    public Task<ToolStatus> GetStatusAsync(ToolDescriptor tool, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(tool.Detect switch
        {
            "uxtheme-patched" => BuildUxThemeStatus(_probe.GetUxThemePatchState()),
            "mactype" => _probe.IsMacTypeInstalled()
                ? new ToolStatus(ToolStatusKind.Installed, "已安装 MacType（检测到程序文件或卸载项）。")
                : new ToolStatus(ToolStatusKind.NotInstalled, "未检测到 MacType。"),
            "oldnewexplorer" => _probe.IsOldNewExplorerInstalled()
                ? new ToolStatus(ToolStatusKind.Installed, "已安装 OldNewExplorer。")
                : new ToolStatus(ToolStatusKind.NotInstalled, "未检测到 OldNewExplorer。"),
            _ => new ToolStatus(ToolStatusKind.Unknown, string.Empty)
        });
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
        if (!Uri.TryCreate(tool.DownloadUrl, UriKind.Absolute, out var downloadUri)
            || downloadUri.Scheme != Uri.UriSchemeHttps)
        {
            return new ToolExecutionResult(false, request.DryRun, "安装包下载地址非法（必须为 HTTPS）。");
        }

        if (string.IsNullOrWhiteSpace(tool.Sha256) || string.IsNullOrWhiteSpace(tool.FileName))
        {
            return new ToolExecutionResult(false, request.DryRun, "安装包清单缺少 sha256 或 fileName。");
        }

        var before = await GetStatusAsync(tool, cancellationToken).ConfigureAwait(false);
        if (before.Kind == ToolStatusKind.Installed)
        {
            progress?.Report(1);
            return new ToolExecutionResult(true, request.DryRun, before.Message + " 无需重复安装。");
        }

        if (request.DryRun)
        {
            progress?.Report(1);
            var mode = tool.InstallArgs.Count == 0 ? "交互安装向导" : "安装参数 " + string.Join(' ', tool.InstallArgs);
            return new ToolExecutionResult(
                true,
                true,
                $"预演：将从 {downloadUri.Host} 下载 {tool.FileName}（SHA256 校验）并以{mode}运行安装程序，安装后自动探测状态；未实际下载或安装。");
        }

        // 下载占进度 0..70，安装占 70..95，探测占 95..100。
        var downloadProgress = progress is null
            ? null
            : new Progress<double>(value => progress.Report(Math.Clamp(value * 0.7, 0, 70)));
        ToolDownloadOutcome outcome;
        try
        {
            outcome = await _downloader.DownloadAsync(
                new ToolDownloadRequest(
                    tool.Id,
                    tool.Name,
                    downloadUri.AbsoluteUri,
                    tool.FileName,
                    tool.Sha256,
                    ToPolicy(tool.RoutePolicy)),
                downloadProgress,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ToolDownloadException exception)
        {
            return new ToolExecutionResult(false, false, "下载失败：" + exception.Message);
        }

        progress?.Report(75);
        var interactive = tool.InstallArgs.Count == 0;
        var installMessage = interactive
            ? $"{tool.Name} 安装向导已启动：请按提示一直点击“下一步”，并在出现许可协议时选择“我同意此许可协议”；安装完成后关闭向导，本工具将自动探测结果。"
            : $"正在使用安装参数运行 {tool.FileName}…";
        ProcessResult processResult;
        try
        {
            processResult = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = outcome.FilePath,
                    Arguments = tool.InstallArgs,
                    WorkingDirectory = Path.GetDirectoryName(outcome.FilePath),
                    Timeout = TimeSpan.FromMinutes(tool.TimeoutMinutes)
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new ToolExecutionResult(false, false, "启动安装程序失败：" + exception.Message);
        }

        if (processResult.TimedOut)
        {
            return new ToolExecutionResult(false, false, $"安装程序超时（{tool.TimeoutMinutes} 分钟）已终止。");
        }

        if (processResult.ExitCode != 0 && processResult.ExitCode != 3010)
        {
            return new ToolExecutionResult(
                false,
                false,
                $"安装程序退出码 {processResult.ExitCode}（若在向导中取消安装，可重新执行）。\n{installMessage}");
        }

        progress?.Report(95);
        var after = await GetStatusAsync(tool, cancellationToken).ConfigureAwait(false);
        progress?.Report(1);
        var verification = tool.Detect == "uxtheme-patched"
            ? "请重启电脑后第三方主题才会生效；如需恢复，先切回默认主题再卸载 UltraUXThemePatcher。"
            : string.Empty;
        if (after.Kind == ToolStatusKind.Installed)
        {
            var detail = tool.Detect == "uxtheme-patched"
                ? "安装结束，自动探测结果：" + after.Message
                : "安装结束，自动探测到已安装：" + after.Message;
            return new ToolExecutionResult(true, false, Join(detail, verification));
        }

        var failure = tool.Detect == "uxtheme-patched"
            ? "安装程序已结束，但未探测到主题文件正确破解（uxtheme.dll 未被修改）。请确认已同意许可协议并完成全部向导步骤后重试。"
            : "安装程序已结束，但未探测到程序已安装。请确认完成了安装向导。";
        return new ToolExecutionResult(false, false, Join(failure, after.Message));
    }

    private static RoutePolicySection? ToPolicy(ToolRoutePolicy? policy)
        => policy is null
            ? null
            : new RoutePolicySection
            {
                GithubMirrors = policy.GithubMirrors
                    .Select(mirror => new GitHubMirrorDefinition { Id = mirror.Id, Prefix = mirror.Prefix })
                    .ToList()
            };

    private static ToolStatus BuildUxThemeStatus(UxThemePatchState state)
        => state.Patched
            ? new ToolStatus(ToolStatusKind.Installed, "已检测到主题文件已破解（" + state.Detail + "）。")
            : new ToolStatus(ToolStatusKind.NotInstalled, "主题文件尚未破解（" + state.Detail + "）。");

    private static string Join(string first, string second)
        => string.IsNullOrWhiteSpace(second) ? first : first + "\n" + second;
}
