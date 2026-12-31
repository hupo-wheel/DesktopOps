using System.ComponentModel;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Software;
using DesktopOps.Infrastructure.Processes;
using Microsoft.Win32;
using Win32Registry = Microsoft.Win32.Registry;

namespace DesktopOps.Infrastructure.Software;

/// <summary>软件安装执行引擎：先下载（选路/校验），再经 IProcessRunner 调用安装器；支持 dry-run。</summary>
public sealed class SoftwareInstallService : ISoftwareInstallService
{
    private readonly string _manifestPath;
    private readonly ISoftwarePackageDownloader _downloader;
    private readonly IProcessRunner _processRunner;
    private readonly string _toolsDirectory;
    private readonly string _inboxDirectory;
    private readonly IReadOnlyList<string>? _desktopDirectories;
    private readonly IDownloadRouteSelector? _routeSelector;
    private readonly string? _scoopShimProbePath;
    private readonly string? _scoopRootDirectory;
    private readonly string? _userBinDirectory;
    private readonly Action<string> _userPathAppender;
    private readonly string? _pythonExecutablePath;
    private readonly string? _pwshProfileDirectory;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建安装服务。</summary>
    public SoftwareInstallService(
        string manifestPath,
        ISoftwarePackageDownloader downloader,
        IProcessRunner processRunner,
        string toolsDirectory,
        IStructuredLogger? logger = null,
        string? inboxDirectory = null,
        IReadOnlyList<string>? desktopDirectories = null,
        IDownloadRouteSelector? routeSelector = null,
        string? scoopShimProbePath = null,
        string? scoopRootDirectory = null,
        string? userBinDirectory = null,
        Action<string>? userPathAppender = null,
        string? pythonExecutablePath = null,
        string? pwshProfileDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        ArgumentNullException.ThrowIfNull(downloader);
        ArgumentNullException.ThrowIfNull(processRunner);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolsDirectory);
        _manifestPath = manifestPath;
        _downloader = downloader;
        _processRunner = processRunner;
        _toolsDirectory = Path.GetFullPath(toolsDirectory);
        var defaultRoot = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        _inboxDirectory = Path.GetFullPath(string.IsNullOrWhiteSpace(inboxDirectory)
            ? Path.Combine(string.IsNullOrWhiteSpace(defaultRoot) ? Path.GetTempPath() : defaultRoot, "DesktopOps", "inbox")
            : inboxDirectory);
        _desktopDirectories = desktopDirectories;
        _routeSelector = routeSelector;
        _scoopShimProbePath = scoopShimProbePath;
        _scoopRootDirectory = scoopRootDirectory;
        _userBinDirectory = string.IsNullOrWhiteSpace(userBinDirectory) ? null : Path.GetFullPath(userBinDirectory);
        _userPathAppender = userPathAppender ?? AppendUserPath;
        _pythonExecutablePath = string.IsNullOrWhiteSpace(pythonExecutablePath) ? null : Path.GetFullPath(pythonExecutablePath);
        _pwshProfileDirectory = string.IsNullOrWhiteSpace(pwshProfileDirectory) ? null : Path.GetFullPath(pwshProfileDirectory);
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<SoftwareInstallResult> InstallAsync(
        SoftwareInstallRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var adapter = progress is null
            ? null
            : new Progress<SoftwareInstallProgress>(value =>
            {
                if (value.Percent is { } percent)
                {
                    progress.Report(percent / 100d);
                }
            });
        return await InstallSelectionAsync(
            new SoftwareSelectionRequest([request.PackageId], DryRun: false),
            adapter,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<SoftwareInstallResult> InstallSelectionAsync(
        SoftwareSelectionRequest request,
        IProgress<SoftwareInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SoftwareCatalogIndex index;
        try
        {
            index = SoftwareCatalogIndex.Load(_manifestPath);
        }
        catch (Exception exception) when (exception is SoftwareCatalogException or IOException or UnauthorizedAccessException)
        {
            return new SoftwareInstallResult(false, "软件清单加载失败：" + exception.Message) { DryRun = request.DryRun };
        }

        var plan = SoftwarePlanner.BuildPlan(index, request);
        if (!plan.Valid)
        {
            return new SoftwareInstallResult(false, plan.Message) { DryRun = request.DryRun };
        }

        if (request.DryRun)
        {
            var drySteps = plan.Steps
                .Select(step =>
                {
                    var postInstall = SoftwareCatalogIndex.DescribePostInstall(index.ById[step.PackageId].PostInstall);
                    var message = $"[dry-run] {step.PhaseName} / {step.Action} / {step.SourceSummary}";
                    if (postInstall.Length > 0)
                    {
                        message += $" / 装后：{postInstall}";
                    }

                    return new SoftwareStepResult(
                        step.PackageId,
                        step.Name,
                        Succeeded: true,
                        Skipped: true,
                        RebootRequired: false,
                        message);
                })
                .ToArray();
            return new SoftwareInstallResult(true, plan.Message)
            {
                DryRun = true,
                Steps = drySteps
            };
        }

        var steps = new List<SoftwareStepResult>(plan.Steps.Count);
        var rebootRequired = false;
        var overallSucceeded = true;
        var failureMessage = string.Empty;
        var manualNotes = new List<string>();
        await LogAsync(LogLevel.Information, "software.install.started", new Dictionary<string, object?>
        {
            ["selected"] = plan.SelectedIds,
            ["stepCount"] = plan.Steps.Count
        }).ConfigureAwait(false);

        foreach (var step in plan.Steps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = index.ById[step.PackageId];
            progress?.Report(new SoftwareInstallProgress(step.PackageId, step.Name, "开始", 0, $"{step.PhaseName}：{step.SourceSummary}"));
            try
            {
                var result = await ExecuteStepAsync(
                    item,
                    index.Document.RoutePolicy,
                    request.UserProvidedFiles,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                steps.Add(result);
                if (result.RebootRequired)
                {
                    rebootRequired = true;
                }

                if (!result.Succeeded)
                {
                    overallSucceeded = false;
                    failureMessage = $"“{step.Name}”失败：{result.Message}";
                    break;
                }

                if (!string.IsNullOrWhiteSpace(step.Note) && result.Skipped)
                {
                    manualNotes.Add($"{step.Name}：{step.Note}");
                }
            }
            catch (OperationCanceledException)
            {
                await LogAsync(LogLevel.Warning, "software.install.cancelled", new Dictionary<string, object?>
                {
                    ["packageId"] = step.PackageId
                }).ConfigureAwait(false);
                throw;
            }
            catch (Exception exception) when (
                exception is SoftwareDownloadException
                    or IOException
                    or UnauthorizedAccessException
                    or InvalidOperationException
                    or Win32Exception)
            {
                overallSucceeded = false;
                failureMessage = $"“{step.Name}”失败：{exception.Message}";
                steps.Add(new SoftwareStepResult(step.PackageId, step.Name, false, false, false, exception.Message));
                break;
            }
        }

        var message = overallSucceeded
            ? steps.Count == 0
                ? "未安装任何软件。"
                : $"已完成 {steps.Count} 个软件步骤。"
            : failureMessage;
        if (manualNotes.Count > 0)
        {
            message += " 需人工确认：" + string.Join("；", manualNotes);
        }

        if (rebootRequired)
        {
            message += " 部分安装器返回 3010，建议重启后生效（不会自动重启）。";
        }

        await LogAsync(overallSucceeded ? LogLevel.Information : LogLevel.Warning, "software.install.finished", new Dictionary<string, object?>
        {
            ["succeeded"] = overallSucceeded,
            ["stepCount"] = steps.Count,
            ["rebootRequired"] = rebootRequired
        }).ConfigureAwait(false);
        return new SoftwareInstallResult(overallSucceeded, message)
        {
            Steps = steps,
            DryRun = false,
            RebootRequired = rebootRequired
        };
    }

    /// <inheritdoc />
    public async Task<SoftwareDownloadResult> DownloadPackageAsync(
        string packageId,
        string? userProvidedFile = null,
        IProgress<SoftwareInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        SoftwareCatalogIndex index;
        try
        {
            index = SoftwareCatalogIndex.Load(_manifestPath);
        }
        catch (Exception exception) when (exception is SoftwareCatalogException or IOException or UnauthorizedAccessException)
        {
            return new SoftwareDownloadResult(false, "软件清单加载失败：" + exception.Message) { PackageId = packageId };
        }

        if (!index.ById.TryGetValue(packageId, out var item))
        {
            return new SoftwareDownloadResult(false, "未知的软件标识：" + packageId) { PackageId = packageId };
        }

        var name = item.Name!;
        var downloadKind = item.Download?.Type?.ToLowerInvariant() ?? "manual";
        try
        {
            if (downloadKind is "githubrelease" or "direct" or "api")
            {
                var outcome = await _downloader.DownloadAsync(item, index.Document.RoutePolicy, progress, cancellationToken)
                    .ConfigureAwait(false);
                return new SoftwareDownloadResult(true, outcome.Message)
                {
                    PackageId = packageId,
                    Name = name,
                    FilePath = outcome.FilePath
                };
            }

            if (downloadKind == "local")
            {
                IReadOnlyDictionary<string, string>? provided = string.IsNullOrWhiteSpace(userProvidedFile)
                    ? null
                    : new Dictionary<string, string>(StringComparer.Ordinal) { [packageId] = userProvidedFile! };
                var path = ResolveLocalPackage(item, provided);
                progress?.Report(new SoftwareInstallProgress(packageId, name, "本地安装包", 100, $"使用本地安装包：{path}"));
                return new SoftwareDownloadResult(true, "已选择本地安装包。")
                {
                    PackageId = packageId,
                    Name = name,
                    FilePath = path
                };
            }

            if (downloadKind == "manual")
            {
                var url = item.Download?.Url;
                var message = string.IsNullOrWhiteSpace(url)
                    ? "需从官方入口手动下载并安装。"
                    : $"需从官方入口手动下载并安装：{url}";
                progress?.Report(new SoftwareInstallProgress(packageId, name, "人工步骤", null, message));
                return new SoftwareDownloadResult(true, message)
                {
                    PackageId = packageId,
                    Name = name,
                    Manual = true,
                    ManualUrl = url,
                    Skipped = true
                };
            }

            progress?.Report(new SoftwareInstallProgress(packageId, name, "就绪", 100, "该软件通过 winget/官方命令安装，点击“安装”按钮执行。"));
            return new SoftwareDownloadResult(true, "无需预下载，点击“安装”按钮执行。")
            {
                PackageId = packageId,
                Name = name,
                Skipped = true
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is SoftwareDownloadException
                or IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or FormatException
                or JsonException
                or Win32Exception)
        {
            return new SoftwareDownloadResult(false, exception.Message)
            {
                PackageId = packageId,
                Name = name
            };
        }
    }

    /// <inheritdoc />
    public async Task<SoftwareStepResult> InstallPackageAsync(
        string packageId,
        string? downloadedPath = null,
        IProgress<SoftwareInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        SoftwareCatalogIndex index;
        try
        {
            index = SoftwareCatalogIndex.Load(_manifestPath);
        }
        catch (Exception exception) when (exception is SoftwareCatalogException or IOException or UnauthorizedAccessException)
        {
            return new SoftwareStepResult(packageId, packageId, false, false, false, "软件清单加载失败：" + exception.Message);
        }

        if (!index.ById.TryGetValue(packageId, out var item))
        {
            return new SoftwareStepResult(packageId, packageId, false, false, false, "未知的软件标识：" + packageId);
        }

        progress?.Report(new SoftwareInstallProgress(packageId, item.Name!, "准备安装", null, "正在准备执行安装…"));
        try
        {
            return await ExecuteStepAsync(
                item,
                index.Document.RoutePolicy,
                userProvidedFiles: null,
                progress,
                cancellationToken,
                preDownloadedPath: downloadedPath,
                userConfirmed: true).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is SoftwareDownloadException
                or IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or FormatException
                or JsonException
                or Win32Exception)
        {
            return new SoftwareStepResult(packageId, item.Name!, false, false, false, exception.Message);
        }
    }

    private async Task<SoftwareStepResult> ExecuteStepAsync(
        SoftwareItemDefinition item,
        RoutePolicySection? routePolicy,
        IReadOnlyDictionary<string, string>? userProvidedFiles,
        IProgress<SoftwareInstallProgress>? progress,
        CancellationToken cancellationToken,
        string? preDownloadedPath = null,
        bool userConfirmed = false)
    {
        var result = await ExecuteStepCoreAsync(
            item,
            routePolicy,
            userProvidedFiles,
            progress,
            cancellationToken,
            preDownloadedPath,
            userConfirmed).ConfigureAwait(false);
        if (!result.Succeeded || result.Skipped
            || item.PostInstall is not { } postInstall
            || (postInstall.DesktopShortcutRenames.Count == 0 && postInstall.SourceMirrors.Count == 0 && postInstall.PwshCompletion is null))
        {
            return result;
        }

        if (postInstall.DesktopShortcutRenames.Count > 0)
        {
            var outcomes = _desktopDirectories is null
                ? DesktopShortcutRenamer.Apply(postInstall.DesktopShortcutRenames)
                : DesktopShortcutRenamer.Apply(postInstall.DesktopShortcutRenames, _desktopDirectories);
            var renamed = outcomes
                .Where(outcome => outcome.Renamed && !string.IsNullOrWhiteSpace(outcome.DestinationPath))
                .Select(outcome => Path.GetFileName(outcome.DestinationPath!))
                .ToArray();
            var failed = outcomes.Where(outcome => !outcome.Renamed).ToArray();
            if (failed.Length > 0)
            {
                await LogAsync(LogLevel.Warning, "software.install.postInstallFailed", new Dictionary<string, object?>
                {
                    ["packageId"] = item.Id,
                    ["errors"] = failed.Select(outcome => outcome.Error).ToArray()
                }).ConfigureAwait(false);
                return result with
                {
                    Message = result.Message + " 桌面快捷方式重命名失败："
                        + string.Join("；", failed.Select(outcome => Path.GetFileName(outcome.SourcePath) + "（" + outcome.Error + "）"))
                };
            }

            if (renamed.Length > 0)
            {
                progress?.Report(new SoftwareInstallProgress(item.Id!, item.Name!, "收尾", 100, "已重命名桌面快捷方式：" + string.Join("、", renamed)));
                await LogAsync(LogLevel.Information, "software.install.postInstallRenamed", new Dictionary<string, object?>
                {
                    ["packageId"] = item.Id,
                    ["shortcuts"] = renamed
                }).ConfigureAwait(false);
                result = result with
                {
                    Message = result.Message + " 桌面快捷方式已重命名为：" + string.Join("、", renamed) + "。"
                };
            }
        }

        if (postInstall.SourceMirrors.Count > 0)
        {
            result = await ApplySourceMirrorsAsync(item, routePolicy, postInstall, progress, result, cancellationToken)
                .ConfigureAwait(false);
        }

        if (postInstall.PwshCompletion is { } pwshCompletion)
        {
            try
            {
                var shellInstaller = new ShellCompletionPostInstaller(_processRunner, _pwshProfileDirectory, _pythonExecutablePath, _logger);
                var outcome = await shellInstaller.ApplyAsync(pwshCompletion, cancellationToken).ConfigureAwait(false);
                progress?.Report(new SoftwareInstallProgress(item.Id!, item.Name!, "补全", 100, outcome.Message));
                result = result with
                {
                    Message = result.Message + " PowerShell 补全：" + outcome.Message + "。"
                };
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                await LogAsync(LogLevel.Warning, "software.install.pwshCompletionFailed", new Dictionary<string, object?>
                {
                    ["packageId"] = item.Id,
                    ["error"] = exception.Message
                }).ConfigureAwait(false);
                result = result with { Message = result.Message + " PowerShell 补全配置失败（不影响安装）：" + exception.Message };
            }
        }

        return result;
    }

    private async Task<SoftwareStepResult> ApplySourceMirrorsAsync(
        SoftwareItemDefinition item,
        RoutePolicySection? routePolicy,
        PostInstallDefinition postInstall,
        IProgress<SoftwareInstallProgress>? progress,
        SoftwareStepResult result,
        CancellationToken cancellationToken)
    {
        if (_routeSelector is null)
        {
            return result with { Message = result.Message + " 未配置选路器，跳过国内源配置。" };
        }

        try
        {
            var selector = new SourceMirrorSelector(routePolicy, _routeSelector);
            var installer = new SourceMirrorPostInstaller(_processRunner, selector, _scoopRootDirectory, _logger, _pythonExecutablePath);
            var outcomes = await installer.ApplyAsync(postInstall.SourceMirrors, cancellationToken).ConfigureAwait(false);
            var messageList = outcomes.Select(outcome => outcome.Message).Where(message => message.Length > 0).ToList();
            if (postInstall.SourceMirrors.Any(mirror => !string.IsNullOrWhiteSpace(mirror.PipConfigKey))
                && GetPipIndexOverrideHint() is { Length: > 0 } overrideHint)
            {
                messageList.Add(overrideHint);
            }

            var messages = messageList.ToArray();
            if (outcomes.Any(outcome => outcome.FellBackToOfficial))
            {
                await LogAsync(LogLevel.Warning, "software.install.sourceMirrorFallback", new Dictionary<string, object?>
                {
                    ["packageId"] = item.Id,
                    ["messages"] = messages
                }).ConfigureAwait(false);
            }

            progress?.Report(new SoftwareInstallProgress(item.Id!, item.Name!, "配源", 100, string.Join("；", messages)));
            return result with
            {
                Message = messages.Length == 0
                    ? result.Message
                    : result.Message + " 软件源镜像：" + string.Join("；", messages) + "。"
            };
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            await LogAsync(LogLevel.Warning, "software.install.sourceMirrorFailed", new Dictionary<string, object?>
            {
                ["packageId"] = item.Id,
                ["error"] = exception.Message
            }).ConfigureAwait(false);
            return result with { Message = result.Message + " 国内源配置失败（不影响安装）：" + exception.Message };
        }
    }

    private async Task<SoftwareStepResult> ExecuteStepCoreAsync(
        SoftwareItemDefinition item,
        RoutePolicySection? routePolicy,
        IReadOnlyDictionary<string, string>? userProvidedFiles,
        IProgress<SoftwareInstallProgress>? progress,
        CancellationToken cancellationToken,
        string? preDownloadedPath = null,
        bool userConfirmed = false)
    {
        var installKind = item.Install?.Kind?.ToLowerInvariant() ?? "manual";
        var downloadKind = item.Download?.Type?.ToLowerInvariant() ?? "manual";
        var name = item.Name!;
        var id = item.Id!;
        if (item.Install?.TimeoutMinutes is < 1 or > 240)
        {
            return new SoftwareStepResult(
                id,
                name,
                Succeeded: false,
                Skipped: false,
                RebootRequired: false,
                $"items.install.timeoutMinutes 必须在 1-240：{item.Install.TimeoutMinutes}");
        }

        var timeout = TimeSpan.FromMinutes(item.Install?.TimeoutMinutes ?? 30);
        var successCodes = item.Install?.SuccessExitCodes ?? [0];

        if (installKind == "manual" || downloadKind == "manual" || (installKind == "interactive" && !userConfirmed))
        {
            var url = item.Download?.Url;
            var message = installKind == "interactive"
                ? "需用户交互确认后手动执行（不静默运行）。"
                : string.IsNullOrWhiteSpace(url)
                    ? "需从官方入口手动下载并安装。"
                    : $"需从官方入口手动下载并安装：{url}";
            if (!string.IsNullOrWhiteSpace(item.Note))
            {
                message += " " + item.Note;
            }

            progress?.Report(new SoftwareInstallProgress(id, name, "人工步骤", null, message));
            return new SoftwareStepResult(id, name, Succeeded: true, Skipped: true, RebootRequired: false, message);
        }

        if (downloadKind == "winget" || installKind == "winget")
        {
            try
            {
                var (routed, fallbackReason) = await TryInstallWingetWithRoutingAsync(
                    item, routePolicy, timeout, successCodes, progress, cancellationToken).ConfigureAwait(false);
                if (routed is not null)
                {
                    return routed;
                }

                var packageId = item.Download?.PackageId ?? throw new InvalidOperationException("缺少 winget 包标识。");
                var arguments = new List<string>
                {
                    "install", "--id", packageId, "-e",
                    "--accept-package-agreements", "--source", "winget", "--accept-source-agreements", "--disable-interactivity"
                };
                if (!string.IsNullOrWhiteSpace(item.Install?.Args))
                {
                    arguments.AddRange(SplitArguments(item.Install!.Args!));
                }

                arguments.AddRange(item.Install?.Arguments ?? []);
                progress?.Report(new SoftwareInstallProgress(id, name, "安装", 0, $"winget 安装 {packageId}…"));
                var result = await _processRunner.RunAsync(
                    new ProcessRequest
                    {
                        FileName = "winget",
                        Arguments = arguments,
                        Timeout = timeout
                    },
                    cancellationToken).ConfigureAwait(false);
                var stepResult = ToResult(item, result, successCodes);
                if (!stepResult.Succeeded && !string.IsNullOrWhiteSpace(fallbackReason))
                {
                    return stepResult with { Message = $"路由直装未执行（{fallbackReason}），回退 winget install：{stepResult.Message}" };
                }

                return stepResult;
            }
            catch (Win32Exception exception)
            {
                return new SoftwareStepResult(
                    id,
                    name,
                    false,
                    false,
                    false,
                    $"无法启动 winget.exe（{exception.Message}）：系统 App Installer 可能为不含 winget 命令行的旧版，请升级 App Installer 后重试，或改用官方直链安装包。");
            }
        }

        if (installKind == "scoop")
        {
            return await ExecuteScoopAsync(item, routePolicy, timeout, successCodes, progress, preDownloadedPath, cancellationToken)
                .ConfigureAwait(false);
        }

        if (installKind == "uvtool")
        {
            return await ExecuteUvToolAsync(item, routePolicy, timeout, successCodes, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        if (installKind == "pip")
        {
            return await ExecutePipAsync(item, routePolicy, timeout, successCodes, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        if (downloadKind == "command" || installKind == "command")
        {
            return await ExecuteCommandAsync(item, routePolicy, timeout, successCodes, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        string? localFile = null;
        if (downloadKind == "local")
        {
            localFile = ResolveLocalPackage(item, userProvidedFiles);
            progress?.Report(new SoftwareInstallProgress(id, name, "本地安装包", null, $"使用本地安装包：{localFile}"));
        }

        SoftwareDownloadOutcome outcome;
        if (!string.IsNullOrWhiteSpace(preDownloadedPath))
        {
            var fullPath = Path.GetFullPath(preDownloadedPath);
            var info = new FileInfo(fullPath);
            if (!info.Exists || info.Length == 0)
            {
                throw new SoftwareDownloadException($"已下载的安装包不存在或为空：{fullPath}");
            }

            outcome = new SoftwareDownloadOutcome(id, fullPath, "使用已下载的安装包。", "pre-downloaded", false);
        }
        else if (localFile is not null)
        {
            outcome = new SoftwareDownloadOutcome(id, localFile, "使用本地收件箱安装包。", "local", false);
        }
        else
        {
            outcome = await _downloader.DownloadAsync(item, routePolicy, progress, cancellationToken).ConfigureAwait(false);
        }

        if (installKind == "manualimport")
        {
            var message = $"请手工导入：{outcome.FilePath}";
            if (!string.IsNullOrWhiteSpace(item.Note))
            {
                message += " " + item.Note;
            }

            progress?.Report(new SoftwareInstallProgress(id, name, "手工导入", 100, message));
            return new SoftwareStepResult(id, name, Succeeded: true, Skipped: true, RebootRequired: false, message);
        }

        if (installKind == "msix")
        {
            var escapedPath = outcome.FilePath.Replace("'", "''", StringComparison.Ordinal);
            var msixArguments = new List<string>
            {
                "-NoProfile",
                "-NonInteractive",
                "-ExecutionPolicy",
                "Bypass",
                "-Command",
                $"Add-AppxPackage -Path '{escapedPath}' -ForceApplicationShutdown"
            };
            progress?.Report(new SoftwareInstallProgress(id, name, "安装", 0, $"正在静默安装 MSIX 包：{outcome.FilePath}"));
            var msixResult = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "powershell.exe",
                    Arguments = msixArguments,
                    WorkingDirectory = Path.GetDirectoryName(outcome.FilePath),
                    Timeout = timeout
                },
                cancellationToken).ConfigureAwait(false);
            var msixStep = ToResult(item, msixResult, successCodes);
            return msixStep with { Message = "已静默安装 MSIX 包（不自动启动）：" + msixStep.Message };
        }

        if (installKind == "manualdownload")
        {
            progress?.Report(new SoftwareInstallProgress(id, name, "安装", 0, $"已自动下载，正在启动安装器：{outcome.FilePath}"));
            var manualArguments = new List<string>();
            if (!string.IsNullOrWhiteSpace(item.Install?.Args))
            {
                manualArguments.AddRange(SplitArguments(item.Install!.Args!));
            }

            manualArguments.AddRange(item.Install?.Arguments ?? []);
            var manualResult = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = outcome.FilePath,
                    Arguments = manualArguments,
                    WorkingDirectory = Path.GetDirectoryName(outcome.FilePath),
                    Timeout = timeout
                },
                cancellationToken).ConfigureAwait(false);
            var manualStep = ToResult(item, manualResult, successCodes);
            return manualStep with { Message = "已自动下载并等待手动完成安装：" + manualStep.Message };
        }

        if (installKind == "powershellbundle")
        {
            return await ExecutePowerShellBundleAsync(
                item, outcome.FilePath, timeout, successCodes, progress, cancellationToken).ConfigureAwait(false);
        }

        progress?.Report(new SoftwareInstallProgress(id, name, "安装", 0, $"开始安装：{outcome.FilePath}"));
        if (installKind == "zip")
        {
            return await ExtractZipAsync(item, outcome.FilePath, timeout, successCodes, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        if (installKind == "userbinzip")
        {
            return ExtractUserBinZip(item, outcome.FilePath, progress);
        }

        ProcessResult processResult;
        if (installKind == "msi")
        {
            var arguments = new List<string> { "/i", outcome.FilePath };
            var silent = string.IsNullOrWhiteSpace(item.Install?.Args) ? "/qn /norestart" : item.Install!.Args!;
            arguments.AddRange(SplitArguments(silent));
            arguments.AddRange(item.Install?.Arguments ?? []);
            processResult = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "msiexec.exe",
                    Arguments = arguments,
                    WorkingDirectory = Path.GetDirectoryName(outcome.FilePath),
                    Timeout = timeout
                },
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var arguments = new List<string>();
            if (!string.IsNullOrWhiteSpace(item.Install?.Args))
            {
                arguments.AddRange(SplitArguments(item.Install!.Args!));
            }

            arguments.AddRange(item.Install?.Arguments ?? []);
            processResult = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = outcome.FilePath,
                    Arguments = arguments,
                    WorkingDirectory = Path.GetDirectoryName(outcome.FilePath),
                    Timeout = timeout
                },
                cancellationToken).ConfigureAwait(false);
        }

        var installed = ToResult(item, processResult, successCodes);
        if (installed.Succeeded && !string.IsNullOrWhiteSpace(item.Note))
        {
            return installed with { Message = installed.Message + " " + item.Note };
        }

        return installed;
    }

    private async Task<SoftwareStepResult> ExecuteUvToolAsync(
        SoftwareItemDefinition item,
        RoutePolicySection? routePolicy,
        TimeSpan timeout,
        IReadOnlyList<int> successCodes,
        IProgress<SoftwareInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var id = item.Id!;
        var name = item.Name!;
        var args = new List<string>(item.Download!.Args.Count > 0 ? item.Download.Args : (item.Install?.Arguments ?? []));
        var mirrorNote = string.Empty;
        if (_routeSelector is not null && item.Install?.SourceMirrorGroups.Count > 0)
        {
            try
            {
                var selector = new SourceMirrorSelector(routePolicy, _routeSelector);
                var groupId = item.Install.SourceMirrorGroups[0];
                var choice = await selector.SelectAsync(groupId, cancellationToken).ConfigureAwait(false);
                args.Add("--default-index");
                args.Add(choice.Best.Url!);
                mirrorNote = $" 默认索引：{choice.Best.Id ?? groupId}" + (choice.FellBackToOfficial ? "（" + choice.Reason + "）" : string.Empty);
                if (choice.FellBackToOfficial)
                {
                    await LogAsync(LogLevel.Warning, "software.install.sourceMirrorFallback", new Dictionary<string, object?>
                    {
                        ["packageId"] = id,
                        ["group"] = groupId,
                        ["reason"] = choice.Reason
                    }).ConfigureAwait(false);
                }
            }
            catch (InvalidOperationException exception)
            {
                mirrorNote = " 索引镜像选优跳过：" + exception.Message;
            }
        }

        var uvExecutable = ResolveUvExecutable();
        progress?.Report(new SoftwareInstallProgress(id, name, "执行", 0, $"uv {string.Join(' ', args)}"));
        ProcessResult result;
        try
        {
            result = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = uvExecutable,
                    Arguments = args,
                    Timeout = timeout
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return new SoftwareStepResult(
                id,
                name,
                false,
                false,
                false,
                "未找到 uv 可执行文件（请先安装 P6 开发工具的 uv 条目，或确认 uv 在 PATH / %USERPROFILE%\\.local\\bin）：" + exception.Message);
        }

        var step = ToResult(item, result, successCodes);
        if (!step.Succeeded)
        {
            return step;
        }

        var toolName = ExtractUvToolName(args);
        if (toolName is null)
        {
            await EnsureUvToolBinOnUserPathAsync(cancellationToken).ConfigureAwait(false);
            return step;
        }

        try
        {
            var list = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = uvExecutable,
                    Arguments = ["tool", "list"],
                    Timeout = TimeSpan.FromMinutes(1)
                },
                cancellationToken).ConfigureAwait(false);
            if (list.ExitCode != 0)
            {
                return step with { Message = step.Message + " （uv tool list 校验未执行，退出码 " + list.ExitCode + "）" };
            }

            if (!UvToolListContains(list.StandardOutput, toolName))
            {
                return new SoftwareStepResult(
                    id,
                    name,
                    false,
                    false,
                    false,
                    $"uv tool install 退出码 0，但 uv tool list 未发现工具 {toolName}。");
            }

            await EnsureUvToolBinOnUserPathAsync(cancellationToken).ConfigureAwait(false);
            return step with { Message = step.Message + $" 已通过 uv tool list 验证：{toolName}。" + mirrorNote };
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            return step with { Message = step.Message + " （uv tool list 校验未执行：" + exception.Message + "）" };
        }
    }

    private static string? ExtractUvToolName(List<string> args)
        => args.Count >= 3
            && string.Equals(args[0], "tool", StringComparison.OrdinalIgnoreCase)
            && string.Equals(args[1], "install", StringComparison.OrdinalIgnoreCase)
            ? args[2]
            : null;

    internal static bool UvToolListContains(string? output, string toolName)
    {
        if (string.IsNullOrWhiteSpace(output) || string.IsNullOrWhiteSpace(toolName))
        {
            return false;
        }

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var line = rawLine.TrimStart('-', ' ').Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var firstToken = line.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries)[0];
            if (string.Equals(firstToken, toolName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private string ResolveUvExecutable()
        => SoftwareExecutableResolver.ResolveUvExecutable(_pythonExecutablePath, _userBinDirectory);

    private async Task EnsureUvToolBinOnUserPathAsync(CancellationToken cancellationToken)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(userProfile))
        {
            return;
        }

        var toolBin = Path.Combine(userProfile, ".local", "bin");
        try
        {
            _userPathAppender(toolBin);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            await LogAsync(LogLevel.Warning, "software.install.toolPathAppendFailed", new Dictionary<string, object?>
            {
                ["directory"] = toolBin,
                ["error"] = exception.Message
            }).ConfigureAwait(false);
        }
    }

    /// <summary>解析命令可执行文件（当前进程 PATH → 注册表刷新后的机器/用户 PATH，解决装完 Python 后当前进程 PATH 过旧）。</summary>
    private string ResolveExecutablePath(string command)
        => SoftwareExecutableResolver.ResolveExecutablePath(command, _pythonExecutablePath);

    private string ResolvePythonExecutable()
        => SoftwareExecutableResolver.ResolvePythonExecutable(_pythonExecutablePath);

    private async Task<SoftwareStepResult> ExecutePipAsync(
        SoftwareItemDefinition item,
        RoutePolicySection? routePolicy,
        TimeSpan timeout,
        IReadOnlyList<int> successCodes,
        IProgress<SoftwareInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var id = item.Id!;
        var name = item.Name!;
        var download = item.Download!;
        var command = download.Command ?? throw new InvalidOperationException("缺少命令。");
        var args = download.Args.Count > 0 ? download.Args : (item.Install?.Arguments ?? []);
        var mirrorNotes = new List<string>();
        if (_routeSelector is not null && item.Install?.SourceMirrorGroups.Count > 0)
        {
            try
            {
                var selector = new SourceMirrorSelector(routePolicy, _routeSelector);
                var installer = new SourceMirrorPostInstaller(_processRunner, selector, _scoopRootDirectory, _logger, _pythonExecutablePath);
                var entries = item.Install.SourceMirrorGroups
                    .Select(group => new SourceMirrorPostInstallDefinition { Group = group, PipConfigKey = "global.index-url" })
                    .ToList();
                progress?.Report(new SoftwareInstallProgress(id, name, "配源", 0, "pip 索引测速选优中…"));
                var outcomes = await installer.ApplyAsync(entries, cancellationToken).ConfigureAwait(false);
                mirrorNotes.AddRange(outcomes.Select(outcome => outcome.Message).Where(message => message.Length > 0));
                if (outcomes.Any(outcome => outcome.FellBackToOfficial))
                {
                    await LogAsync(LogLevel.Warning, "software.install.sourceMirrorFallback", new Dictionary<string, object?>
                    {
                        ["packageId"] = id,
                        ["messages"] = mirrorNotes.ToArray()
                    }).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
            {
                await LogAsync(LogLevel.Warning, "software.install.sourceMirrorFailed", new Dictionary<string, object?>
                {
                    ["packageId"] = id,
                    ["error"] = exception.Message
                }).ConfigureAwait(false);
                mirrorNotes.Add("pip 源配置失败（不影响安装）：" + exception.Message);
            }
        }
        else if (item.Install?.SourceMirrorGroups.Count > 0)
        {
            mirrorNotes.Add("未配置选路器，跳过 pip 源配置");
        }

        progress?.Report(new SoftwareInstallProgress(id, name, "执行", 0, $"{command} {string.Join(' ', args)}"));
        var result = await _processRunner.RunAsync(
            new ProcessRequest
            {
                FileName = ResolveExecutablePath(command),
                Arguments = args,
                Timeout = timeout
            },
            cancellationToken).ConfigureAwait(false);
        var step = ToResult(item, result, successCodes);
        if (mirrorNotes.Count > 0)
        {
            step = step with { Message = step.Message + " 软件源镜像：" + string.Join("；", mirrorNotes) + "。" };
        }

        if (step.Succeeded && GetPipIndexOverrideHint() is { Length: > 0 } overrideHint)
        {
            step = step with { Message = step.Message + " " + overrideHint };
        }

        return step;
    }

    private static string GetPipIndexOverrideHint()
        => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PIP_INDEX_URL"))
            ? string.Empty
            : "检测到环境变量 PIP_INDEX_URL，pip 会优先采用该环境变量而非本次写入的配置。";

    private async Task<SoftwareStepResult> ExecuteCommandAsync(
        SoftwareItemDefinition item,
        RoutePolicySection? routePolicy,
        TimeSpan timeout,
        IReadOnlyList<int> successCodes,
        IProgress<SoftwareInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var download = item.Download!;
        var command = download.Command ?? throw new InvalidOperationException("缺少命令。");
        var args = download.Args.Count > 0 ? download.Args : (item.Install?.Arguments ?? []);
        progress?.Report(new SoftwareInstallProgress(item.Id!, item.Name!, "执行", 0, $"{command} {string.Join(' ', args)}"));
        ProcessResult result;
        try
        {
            result = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = ResolveExecutablePath(command),
                    Arguments = args,
                    Timeout = timeout
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            (exception is Win32Exception or InvalidOperationException)
            && !string.IsNullOrWhiteSpace(download.FallbackCommand))
        {
            var fallback = download.FallbackCommand!;
            var fallbackArgs = download.FallbackArgs.Count > 0 ? download.FallbackArgs : args;
            await LogAsync(LogLevel.Warning, "software.install.commandFallback", new Dictionary<string, object?>
            {
                ["packageId"] = item.Id,
                ["from"] = command,
                ["to"] = fallback,
                ["error"] = exception.Message
            }).ConfigureAwait(false);
            result = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = ResolveExecutablePath(fallback),
                    Arguments = fallbackArgs,
                    Timeout = timeout
                },
                cancellationToken).ConfigureAwait(false);
        }

        return ToResult(item, result, successCodes);
    }

    private async Task<SoftwareStepResult> ExecuteScoopAsync(
        SoftwareItemDefinition item,
        RoutePolicySection? routePolicy,
        TimeSpan timeout,
        IReadOnlyList<int> successCodes,
        IProgress<SoftwareInstallProgress>? progress,
        string? preDownloadedPath,
        CancellationToken cancellationToken)
    {
        var id = item.Id!;
        var name = item.Name!;
        var scoopRoot = string.IsNullOrWhiteSpace(_scoopRootDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop")
            : _scoopRootDirectory!;
        var shimProbe = string.IsNullOrWhiteSpace(_scoopShimProbePath)
            ? Path.Combine(scoopRoot, "shims", "scoop.cmd")
            : _scoopShimProbePath!;
        if (File.Exists(shimProbe))
        {
            progress?.Report(new SoftwareInstallProgress(id, name, "跳过安装", 100, "检测到已安装的 Scoop，跳过安装并继续配置国内源。"));
            return new SoftwareStepResult(id, name, Succeeded: true, Skipped: false, RebootRequired: false, "Scoop 已安装，跳过安装（幂等）。");
        }

        var installScriptPath = preDownloadedPath;
        if (string.IsNullOrWhiteSpace(installScriptPath))
        {
            var outcome = await _downloader.DownloadAsync(item, routePolicy, progress, cancellationToken).ConfigureAwait(false);
            installScriptPath = outcome.FilePath;
        }

        var groups = item.Install?.SourceMirrorGroups ?? [];
        var selector = _routeSelector is null ? null : new SourceMirrorSelector(routePolicy, _routeSelector);
        var choices = new List<MirrorGroupChoice>();
        foreach (var groupId in groups)
        {
            choices.Add(await SelectMirrorGroupAsync(selector, routePolicy, groupId, cancellationToken).ConfigureAwait(false));
        }

        var scoopChoice = choices.Count > 0 ? choices[0] : null;
        var bucketChoice = choices.Count > 1 ? choices[1] : null;
        var gitAvailable = await IsGitAvailableAsync(cancellationToken).ConfigureAwait(false);
        var scoopBest = PickEffectiveCandidate(scoopChoice, gitAvailable);
        var bucketBest = PickEffectiveCandidate(bucketChoice, gitAvailable);
        const string officialScoopGit = "https://github.com/ScoopInstaller/Scoop.git";
        const string officialScoopZip = "https://github.com/ScoopInstaller/Scoop/archive/master.zip";
        const string officialMainGit = "https://github.com/ScoopInstaller/Main.git";
        const string officialMainZip = "https://github.com/ScoopInstaller/Main/archive/master.zip";
        var packageGit = scoopBest?.Url ?? officialScoopGit;
        var packageZip = string.IsNullOrWhiteSpace(scoopBest?.ZipUrl) ? officialScoopZip : scoopBest!.ZipUrl!;
        var mainBucketGit = bucketBest?.Url ?? officialMainGit;
        var mainBucketZip = string.IsNullOrWhiteSpace(bucketBest?.ZipUrl) ? officialMainZip : bucketBest!.ZipUrl!;
        var scoopWinner = scoopBest?.Id ?? "official";
        var bucketWinner = bucketBest?.Id ?? "official";
        var bootstrapPath = ExtractScoopBootstrapScript();
        var arguments = new List<string>
        {
            "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", bootstrapPath,
            "-InstallScript", Path.GetFullPath(installScriptPath!),
            "-ScoopDir", scoopRoot,
            "-PackageGitRepo", packageGit,
            "-PackageZipUrl", packageZip,
            "-MainBucketGitRepo", mainBucketGit,
            "-MainBucketZipUrl", mainBucketZip
        };
        var transportNote = gitAvailable ? string.Empty : "（未检测到 git，按 zip 镜像安装）";
        progress?.Report(new SoftwareInstallProgress(id, name, "选路", null, $"镜像实测选优：本体 {scoopWinner}、main bucket {bucketWinner}{transportNote}"));
        progress?.Report(new SoftwareInstallProgress(id, name, "安装", 0, "正在执行官方 install.ps1（已注入选优镜像源）…"));
        await LogAsync(LogLevel.Information, "software.install.scoopBootstrap", new Dictionary<string, object?>
        {
            ["packageId"] = id,
            ["scoopSource"] = scoopWinner,
            ["mainBucket"] = bucketWinner
        }).ConfigureAwait(false);
        ProcessResult result;
        try
        {
            result = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "powershell.exe",
                    Arguments = arguments,
                    Timeout = timeout
                },
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteBootstrapFile(bootstrapPath);
        }

        var step = ToResult(item, result, successCodes);
        return step.Succeeded
            ? step with { Message = step.Message + $" 镜像源：本体 {scoopWinner}、main bucket {bucketWinner}。" }
            : step;
    }

    private static async Task<MirrorGroupChoice> SelectMirrorGroupAsync(        SourceMirrorSelector? selector,
        RoutePolicySection? routePolicy,
        string groupId,
        CancellationToken cancellationToken)
    {
        if (selector is not null)
        {
            try
            {
                return await selector.SelectAsync(groupId, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
            }
        }

        var group = routePolicy?.SourceMirrorGroups.FirstOrDefault(g => string.Equals(g.Id, groupId, StringComparison.Ordinal));
        if (group is null || group.Candidates.Count == 0)
        {
            throw new InvalidOperationException("未找到软件源镜像组：" + groupId);
        }

        var official = SourceMirrorSelector.GetOfficialCandidate(group);
        return MirrorGroupChoice.OfficialFallback(
            groupId,
            official,
            [official],
            "未配置选路器，直接使用官方源。",
            new HashSet<string>(StringComparer.Ordinal) { official.Id! });
    }

    /// <summary>按本机是否有 git 选出生效候选：无 git 时官方 install.ps1 走 zip 分支，优先取健康且带 zipUrl 的候选，再回退官方 zip。</summary>
    private static SourceMirrorCandidateDefinition? PickEffectiveCandidate(MirrorGroupChoice? choice, bool gitAvailable)
    {
        if (choice is null)
        {
            return null;
        }

        if (gitAvailable || !string.IsNullOrWhiteSpace(choice.Best.ZipUrl))
        {
            return choice.Best;
        }

        var healthyZip = choice.Ranked.FirstOrDefault(candidate =>
            choice.HealthyCandidateIds.Contains(candidate.Id!)
            && !string.IsNullOrWhiteSpace(candidate.ZipUrl));
        if (healthyZip is not null)
        {
            return healthyZip;
        }

        var officialZip = choice.Ranked.FirstOrDefault(candidate =>
            candidate.Official == true
            && !string.IsNullOrWhiteSpace(candidate.ZipUrl));
        if (officialZip is not null)
        {
            return officialZip;
        }

        return choice.Ranked.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate.ZipUrl)) ?? choice.Best;
    }

    private async Task<bool> IsGitAvailableAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "git",
                    Arguments = ["--version"],
                    Timeout = TimeSpan.FromSeconds(15)
                },
                cancellationToken).ConfigureAwait(false);
            return !result.TimedOut && result.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    private static string ExtractScoopBootstrapScript()
    {
        var directory = Path.Combine(Path.GetTempPath(), "DesktopOps");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "install-scoop-" + Guid.NewGuid().ToString("N") + ".ps1");
        var assembly = typeof(SoftwareInstallService).Assembly;
        using var stream = assembly.GetManifestResourceStream("DesktopOps.Infrastructure.Software.Scripts.install-scoop.ps1")
            ?? throw new InvalidOperationException("缺少内置脚本资源：install-scoop.ps1");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        if (!hasBom)
        {
            // Windows PowerShell 5.1 会把无 BOM 的 .ps1 按 ANSI 代码页解析，脚本内的中文注释会破坏语法；统一写 UTF-8 BOM。
            file.Write([0xEF, 0xBB, 0xBF]);
        }

        file.Write(bytes);
        return path;
    }

    private static void TryDeleteBootstrapFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>把便携 zip 解压到当前用户 bin 目录（默认 %USERPROFILE%\.local\bin）并写入用户 PATH。</summary>
    private SoftwareStepResult ExtractUserBinZip(
        SoftwareItemDefinition item,
        string archivePath,
        IProgress<SoftwareInstallProgress>? progress)
    {
        var id = item.Id!;
        var name = item.Name!;
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var target = _userBinDirectory ?? Path.Combine(userProfile, ".local", "bin");
        var targetFull = Path.GetFullPath(target);
        progress?.Report(new SoftwareInstallProgress(id, name, "解压", 0, $"解压到 {targetFull}…"));

        using var archive = ZipFile.OpenRead(archivePath);
        var fileEntries = archive.Entries.Where(entry => !string.IsNullOrEmpty(entry.Name)).ToList();
        if (fileEntries.Count == 0)
        {
            return new SoftwareStepResult(id, name, false, false, false, "压缩包为空，无法解压。");
        }

        var relativeNames = fileEntries.Select(entry => entry.FullName.Replace('\\', '/')).ToList();
        var stripRoot = relativeNames.All(relative => relative.Contains('/'))
            && relativeNames.Select(relative => relative[..relative.IndexOf('/')]).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;
        Directory.CreateDirectory(targetFull);
        var targetParent = Path.GetDirectoryName(targetFull)!;
        var token = Guid.NewGuid().ToString("N");
        var stagingFull = Path.Combine(targetParent, ".desktopops-userbin-staging-" + token);
        var backupFull = Path.Combine(targetParent, ".desktopops-userbin-backup-" + token);
        var prefix = targetFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var stagingPrefix = stagingFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var applied = new List<(string Destination, string? Backup)>();
        try
        {
            Directory.CreateDirectory(stagingFull);
            var entries = new List<(string StagedPath, string Destination)>();
            var extracted = 0;
            foreach (var entry in fileEntries)
            {
                var relative = entry.FullName.Replace('\\', '/');
                if (stripRoot)
                {
                    relative = relative[(relative.IndexOf('/') + 1)..];
                }

                if (string.IsNullOrWhiteSpace(relative))
                {
                    continue;
                }

                var destination = Path.GetFullPath(Path.Combine(targetFull, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!destination.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("压缩包条目越界：" + entry.FullName);
                }

                var staged = Path.GetFullPath(Path.Combine(stagingFull, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!staged.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("压缩包条目越界：" + entry.FullName);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
                entry.ExtractToFile(staged, overwrite: true);
                entries.Add((staged, destination));
                extracted++;
            }

            if (extracted == 0)
            {
                return new SoftwareStepResult(id, name, false, false, false, "压缩包内未找到可解压文件。");
            }

            Directory.CreateDirectory(backupFull);
            foreach (var (staged, destination) in entries)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                string? backup = null;
                if (File.Exists(destination))
                {
                    if (IsReparsePoint(destination))
                    {
                        throw new InvalidOperationException("目标文件是重解析点，拒绝覆盖：" + destination);
                    }

                    backup = Path.Combine(backupFull, applied.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    File.Move(destination, backup);
                }

                try
                {
                    File.Move(staged, destination);
                }
                catch
                {
                    if (backup is not null && File.Exists(backup) && !File.Exists(destination))
                    {
                        File.Move(backup, destination);
                    }

                    throw;
                }

                applied.Add((destination, backup));
            }

            _userPathAppender(targetFull);
            var currentPath = Environment.GetEnvironmentVariable("Path") ?? string.Empty;
            var segments = currentPath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (!segments.Any(segment => string.Equals(segment.TrimEnd('\\'), targetFull.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
            {
                Environment.SetEnvironmentVariable("Path", currentPath.Length == 0 ? targetFull : currentPath.TrimEnd(';') + ";" + targetFull);
            }

            return new SoftwareStepResult(id, name, true, false, false, $"已解压 {extracted} 个文件到 {targetFull}，并写入用户 PATH。");
        }
        catch
        {
            foreach (var (destination, backup) in applied.AsEnumerable().Reverse())
            {
                try
                {
                    if (File.Exists(destination))
                    {
                        File.Delete(destination);
                    }

                    if (backup is not null && File.Exists(backup))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        File.Move(backup, destination);
                    }
                }
                catch (Exception restoreException) when (restoreException is IOException or UnauthorizedAccessException)
                {
                }
            }

            throw;
        }
        finally
        {
            TryDeleteDirectory(stagingFull);
            TryDeleteDirectory(backupFull);
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>把目录追加到 HKCU\Environment\Path（保留原值类型，已存在时不重复写入）。</summary>
    private static void AppendUserPath(string directory)
    {
        var normalized = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        using var key = Win32Registry.CurrentUser.CreateSubKey("Environment");
        var current = key.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? string.Empty;
        var segments = current.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Any(segment => string.Equals(segment.TrimEnd('\\'), normalized, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var kind = RegistryValueKind.ExpandString;
        try
        {
            if (key.GetValueKind("Path") == RegistryValueKind.String)
            {
                kind = RegistryValueKind.String;
            }
        }
        catch (IOException)
        {
            // Path 尚不存在时按 REG_EXPAND_SZ 创建。
        }

        var updated = segments.Length == 0 ? normalized : current.TrimEnd(';') + ";" + normalized;
        key.SetValue("Path", updated, kind);
    }

    private async Task<(SoftwareStepResult? Result, string? FallbackReason)> TryInstallWingetWithRoutingAsync(
        SoftwareItemDefinition item,
        RoutePolicySection? routePolicy,
        TimeSpan timeout,
        IReadOnlyList<int> successCodes,
        IProgress<SoftwareInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        async Task<(SoftwareStepResult? Result, string? FallbackReason)> FallbackAsync(string reason, int? exitCode = null, bool? timedOut = null)
        {
            var properties = new Dictionary<string, object?>
            {
                ["packageId"] = item.Id,
                ["reason"] = reason
            };
            if (exitCode is not null)
            {
                properties["exitCode"] = exitCode.Value;
            }

            if (timedOut is not null)
            {
                properties["timedOut"] = timedOut.Value;
            }

            await LogAsync(LogLevel.Warning, "software.install.wingetRoutingFallback", properties).ConfigureAwait(false);
            return (null, reason);
        }

        var packageId = item.Download?.PackageId;
        if (string.IsNullOrWhiteSpace(packageId) || routePolicy is null || routePolicy.Mirrors.Count == 0)
        {
            return await FallbackAsync("路由策略或包标识不可用").ConfigureAwait(false);
        }

        progress?.Report(new SoftwareInstallProgress(item.Id!, item.Name!, "选路", null, $"查询 winget 元数据：{packageId}…"));
        ProcessResult show;
        try
        {
            show = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "winget",
                    Arguments = ["show", "--id", packageId!, "-e", "--source", "winget", "--accept-source-agreements", "--disable-interactivity"],
                    Timeout = TimeSpan.FromSeconds(45)
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return await FallbackAsync("winget 启动失败：" + exception.Message).ConfigureAwait(false);
        }

        if (show.TimedOut || show.ExitCode != 0)
        {
            var showSummary = FormatProcessOutputSummary(show);
            var reason = show.TimedOut
                ? "winget show 查询超时"
                : $"winget show 退出码 {show.ExitCode}" + (showSummary.Length > 0 ? "：" + showSummary : string.Empty);
            return await FallbackAsync(reason, show.ExitCode, show.TimedOut).ConfigureAwait(false);
        }

        var url = ParseWingetShowField(show.StandardOutput, "Installer Url");
        var installerType = ParseWingetShowField(show.StandardOutput, "Installer Type");
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
        {
            return await FallbackAsync("winget show 未提供有效 HTTPS Installer Url").ConfigureAwait(false);
        }

        var silent = BuildSilentInstallerArguments(installerType);
        if (silent is null)
        {
            return await FallbackAsync($"未知安装器类型（{installerType}）的静默参数，回退 winget install").ConfigureAwait(false);
        }

        var installerSha = ParseWingetShowField(show.StandardOutput, "Installer SHA256");
        if (string.IsNullOrWhiteSpace(installerSha) || installerSha.Length != 64 || !installerSha.All(Uri.IsHexDigit))
        {
            return await FallbackAsync("winget show 未提供有效 Installer SHA256").ConfigureAwait(false);
        }

        var fileName = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
        if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            fileName = item.Id + (silent.Value.Msi ? ".msi" : ".exe");
        }

        var synthetic = new SoftwareItemDefinition
        {
            Id = item.Id,
            Name = item.Name,
            Download = new DownloadDefinition
            {
                Type = "direct",
                Url = url,
                FileName = fileName,
                Sha256 = installerSha
            }
        };
        SoftwareDownloadOutcome outcome;
        try
        {
            outcome = await _downloader.DownloadAsync(synthetic, routePolicy, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is SoftwareDownloadException or IOException or UnauthorizedAccessException)
        {
            return await FallbackAsync("路由下载安装包失败：" + exception.Message).ConfigureAwait(false);
        }

        progress?.Report(new SoftwareInstallProgress(item.Id!, item.Name!, "安装", 0, $"静默安装 {fileName}…"));
        ProcessResult processResult;
        if (silent.Value.Msi)
        {
            var msiArguments = new List<string> { "/i", outcome.FilePath };
            msiArguments.AddRange(silent.Value.Arguments);
            processResult = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "msiexec.exe",
                    Arguments = msiArguments,
                    WorkingDirectory = Path.GetDirectoryName(outcome.FilePath),
                    Timeout = timeout
                },
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            processResult = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = outcome.FilePath,
                    Arguments = silent.Value.Arguments,
                    WorkingDirectory = Path.GetDirectoryName(outcome.FilePath),
                    Timeout = timeout
                },
                cancellationToken).ConfigureAwait(false);
        }

        var result = ToResult(item, processResult, successCodes);
        return (result with { Message = result.Message + "（winget 元数据 + BGP 选路下载）" }, null);
    }

    private async Task<SoftwareStepResult> ExecutePowerShellBundleAsync(
        SoftwareItemDefinition item,
        string archivePath,
        TimeSpan timeout,
        IReadOnlyList<int> successCodes,
        IProgress<SoftwareInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var target = Path.Combine(_toolsDirectory, item.Id!);
        progress?.Report(new SoftwareInstallProgress(item.Id!, item.Name!, "解压", 0, $"解压到 {target}…"));
        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }

        Directory.CreateDirectory(target);
        ZipFile.ExtractToDirectory(archivePath, target, overwriteFiles: true);
        var root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        foreach (var script in item.Install!.Scripts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var scriptPath = Path.GetFullPath(Path.Combine(target, script.File!));
            if (!scriptPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(scriptPath))
            {
                return new SoftwareStepResult(item.Id!, item.Name!, false, false, false, "整合包内缺少脚本：" + script.File);
            }

            var arguments = new List<string>
            {
                "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath
            };
            arguments.AddRange(script.Args);
            progress?.Report(new SoftwareInstallProgress(item.Id!, item.Name!, "安装", null, "执行脚本：" + script.File));
            var result = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "powershell.exe",
                    Arguments = arguments,
                    WorkingDirectory = target,
                    Timeout = timeout
                },
                cancellationToken).ConfigureAwait(false);
            if (result.TimedOut)
            {
                return new SoftwareStepResult(item.Id!, item.Name!, false, false, false, $"脚本超时：{script.File}");
            }

            if (!successCodes.Contains(result.ExitCode))
            {
                var detail = string.IsNullOrWhiteSpace(result.StandardError) ? string.Empty : "：" + result.StandardError.Trim();
                return new SoftwareStepResult(item.Id!, item.Name!, false, false, false, $"脚本 {script.File} 退出码 {result.ExitCode}{detail}");
            }
        }

        return new SoftwareStepResult(item.Id!, item.Name!, true, false, false,
            $"已执行 {item.Install!.Scripts.Count} 个安装脚本（{string.Join(" → ", item.Install.Scripts.Select(script => script.File))}）。");
    }

    private static (bool Msi, List<string> Arguments)? BuildSilentInstallerArguments(string? installerType)
    {
        switch (installerType?.Trim().ToLowerInvariant())
        {
            case "msi":
            case "wix":
                return (true, ["/qn", "/norestart"]);
            case "nullsoft":
            case "nsis":
                return (false, ["/S"]);
            case "inno":
                return (false, ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"]);
            case "burn":
            case "wixburn":
                return (false, ["/quiet", "/norestart"]);
            default:
                return null;
        }
    }

    private static string? ParseWingetShowField(string output, string field)
    {
        if (string.IsNullOrWhiteSpace(output) || string.IsNullOrWhiteSpace(field))
        {
            return null;
        }

        var match = Regex.Match(
            output,
            "^\\s*" + Regex.Escape(field) + "\\s*:\\s*(.+?)\\s*$",
            RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    private string ResolveLocalPackage(
        SoftwareItemDefinition item,
        IReadOnlyDictionary<string, string>? userProvidedFiles)
    {
        if (userProvidedFiles is not null
            && userProvidedFiles.TryGetValue(item.Id!, out var providedPath)
            && !string.IsNullOrWhiteSpace(providedPath))
        {
            var fullPath = Path.GetFullPath(providedPath);
            var providedInfo = new FileInfo(fullPath);
            if (!providedInfo.Exists || providedInfo.Length == 0)
            {
                throw new SoftwareDownloadException($"指定的“{item.Name}”安装包不存在或为空：{fullPath}");
            }

            return fullPath;
        }

        var download = item.Download!;
        var regex = new Regex(
            download.FileNameRegex ?? ".*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!Directory.Exists(_inboxDirectory))
        {
            throw new SoftwareDownloadException(
                $"未找到本地收件箱：{_inboxDirectory}。请将官方/授权安装包放入该目录后重试；本程序不内置、不自动下载该安装包。");
        }

        var match = Directory
            .EnumerateFiles(_inboxDirectory, "*", SearchOption.AllDirectories)
            .Where(path => regex.IsMatch(Path.GetFileName(path)))
            .Select(path => new FileInfo(path))
            .Where(info => info.Length > 0)
            .OrderByDescending(info => info.LastWriteTimeUtc)
            .FirstOrDefault();
        if (match is null)
        {
            throw new SoftwareDownloadException(
                $"本地收件箱 {_inboxDirectory} 中未找到匹配“{download.FileNameRegex}”的安装包。请放入官方/授权安装包后重试；本程序不内置、不自动下载该安装包。");
        }

        return match.FullName;
    }

    private async Task<SoftwareStepResult> ExtractZipAsync(
        SoftwareItemDefinition item,
        string archivePath,
        TimeSpan timeout,
        IReadOnlyList<int> successCodes,
        IProgress<SoftwareInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var target = Path.GetFullPath(Path.Combine(_toolsDirectory, item.Id!));
        progress?.Report(new SoftwareInstallProgress(item.Id!, item.Name!, "解压", 0, $"解压到 {target}…"));
        if (Directory.Exists(target) && IsReparsePoint(target))
        {
            throw new InvalidOperationException("工具目录是重解析点，拒绝覆盖：" + target);
        }

        var parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        var token = Guid.NewGuid().ToString("N");
        var staging = Path.Combine(parent, "." + item.Id + ".staging-" + token);
        var backup = Path.Combine(parent, "." + item.Id + ".backup-" + token);
        var movedOld = false;
        var movedNew = false;
        try
        {
            Directory.CreateDirectory(staging);
            ZipFile.ExtractToDirectory(archivePath, staging, overwriteFiles: true);
            if (Directory.Exists(target))
            {
                Directory.Move(target, backup);
                movedOld = true;
            }

            try
            {
                Directory.Move(staging, target);
                movedNew = true;
            }
            catch
            {
                if (movedOld && Directory.Exists(backup) && !Directory.Exists(target))
                {
                    Directory.Move(backup, target);
                }

                throw;
            }

        }
        finally
        {
            TryDeleteDirectory(staging);
            if (movedNew)
            {
                TryDeleteDirectory(backup);
            }
        }

        if (string.IsNullOrWhiteSpace(item.Install?.EntryFile))
        {
            return new SoftwareStepResult(item.Id!, item.Name!, true, false, false, $"已解压到 {target}；请将该目录加入 PATH 后使用。");
        }

        var targetRoot = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        var entryPath = Path.GetFullPath(Path.Combine(target, item.Install.EntryFile));
        if (!entryPath.StartsWith(targetRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(entryPath))
        {
            return new SoftwareStepResult(item.Id!, item.Name!, false, false, false, "压缩包内缺少声明的安装程序：" + item.Install.EntryFile);
        }

        var entryArguments = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.Install.Args))
        {
            entryArguments.AddRange(SplitArguments(item.Install.Args));
        }

        entryArguments.AddRange(item.Install.Arguments);
        progress?.Report(new SoftwareInstallProgress(item.Id!, item.Name!, "安装", 0, $"运行包内安装程序 {item.Install.EntryFile}…"));
        var entryProcess = await _processRunner.RunAsync(
            new ProcessRequest
            {
                FileName = entryPath,
                Arguments = entryArguments,
                WorkingDirectory = Path.GetDirectoryName(entryPath),
                Timeout = timeout
            },
            cancellationToken).ConfigureAwait(false);
        var entryResult = ToResult(item, entryProcess, successCodes);
        return entryResult with { Message = $"已运行包内安装程序 {item.Install.EntryFile}：" + entryResult.Message };
    }

    private static SoftwareStepResult ToResult(
        SoftwareItemDefinition item,
        ProcessResult result,
        IReadOnlyList<int> successCodes)
    {
        var summary = FormatProcessOutputSummary(result);
        if (result.TimedOut)
        {
            var timeoutMessage = "安装超时。" + (summary.Length > 0 ? "：" + summary : string.Empty);
            return new SoftwareStepResult(item.Id!, item.Name!, false, false, false, timeoutMessage);
        }

        if (!successCodes.Contains(result.ExitCode))
        {
            var detail = summary.Length > 0
                ? $" (0x{unchecked((uint)result.ExitCode):X8})：{summary}"
                : string.Empty;
            return new SoftwareStepResult(
                item.Id!,
                item.Name!,
                false,
                false,
                false,
                $"退出码 {result.ExitCode}{detail}");
        }

        var reboot = result.ExitCode == 3010;
        return new SoftwareStepResult(
            item.Id!,
            item.Name!,
            true,
            false,
            reboot,
            reboot ? "安装完成，需重启后生效（退出码 3010）。" : "安装完成。");
    }

    private static string FormatProcessOutputSummary(ProcessResult result, int maxLength = 280)
    {
        var combined = string.IsNullOrWhiteSpace(result.StandardError)
            ? result.StandardOutput ?? string.Empty
            : string.IsNullOrWhiteSpace(result.StandardOutput)
                ? result.StandardError
                : result.StandardOutput + " " + result.StandardError;
        var chars = new List<char>(combined.Length);
        var lastSpace = false;
        foreach (var ch in combined)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!lastSpace && chars.Count > 0)
                {
                    chars.Add(' ');
                }

                lastSpace = true;
            }
            else if (!char.IsControl(ch))
            {
                chars.Add(ch);
                lastSpace = false;
            }
        }

        var flattened = new string(chars.ToArray()).Trim();
        var redacted = LogRedactor.RedactText(flattened);
        return redacted.Length <= maxLength ? redacted : redacted[^maxLength..];
    }

    internal static List<string> SplitArguments(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var arguments = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;
        var tokenStarted = false;
        var index = 0;
        while (index < text.Length)
        {
            var ch = text[index];
            if (ch == '\\')
            {
                var slashCount = 0;
                while (index < text.Length && text[index] == '\\')
                {
                    slashCount++;
                    index++;
                }

                tokenStarted = true;
                if (index < text.Length && text[index] == '"')
                {
                    current.Append('\\', slashCount / 2);
                    if (slashCount % 2 == 0)
                    {
                        inQuotes = !inQuotes;
                    }
                    else
                    {
                        current.Append('"');
                    }

                    index++;
                }
                else
                {
                    current.Append('\\', slashCount);
                }

                continue;
            }

            if (ch == '"')
            {
                if (inQuotes && index + 1 < text.Length && text[index + 1] == '"')
                {
                    // Microsoft C 规则：引号模式内成对 "" 表示一个字面双引号，不结束引号模式。
                    current.Append('"');
                    tokenStarted = true;
                    index += 2;
                    continue;
                }

                inQuotes = !inQuotes;
                tokenStarted = true;
                index++;
                continue;
            }

            if ((ch == ' ' || ch == '\t') && !inQuotes)
            {
                if (tokenStarted)
                {
                    arguments.Add(current.ToString());
                    current.Clear();
                    tokenStarted = false;
                }

                index++;
                continue;
            }

            current.Append(ch);
            tokenStarted = true;
            index++;
        }

        if (inQuotes)
        {
            throw new SoftwareCatalogException("安装参数包含未闭合的双引号。");
        }

        if (tokenStarted)
        {
            arguments.Add(current.ToString());
        }

        return arguments;
    }

    private Task LogAsync(LogLevel level, string message, IReadOnlyDictionary<string, object?> properties)
        => _logger?.LogAsync(LogEntry.Create(level, message, null, properties), CancellationToken.None)
            ?? Task.CompletedTask;
}
