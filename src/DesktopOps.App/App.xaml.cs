using DesktopOps.App.Services;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Fonts;
using DesktopOps.Infrastructure.Processes;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace DesktopOps.App;

/// <summary>
/// DesktopOps Assistant 的 WinUI 3 应用入口。
/// </summary>
public partial class App : Application
{
    private Window? _window;
    private bool _unhandledGuard;
    private readonly WindowShutdownCoordinator _shutdownCoordinator = new(TimeSpan.FromSeconds(5));
    private readonly BundledFontProvisionResult? _fontProvisioning;
    private AppStartupOptions _startupOptions = new(null, false);
    private PostLogonStartupGate _postLogonGate = PostLogonStartupGate.Immediate;

    /// <summary>进程启动参数（由 <see cref="Program.Main"/> 在创建应用前写入）。</summary>
    public static string[] StartupArguments { get; set; } = [];

    /// <summary>
    /// 初始化应用实例：先供给随包界面字体，再加载全局 XAML 资源。
    /// </summary>
    public App()
    {
        _fontProvisioning = UiFontBootstrap.ProvisionOnStartup();
        InitializeComponent();
    }

    /// <summary>应用级服务组合根；在 OnLaunched 中创建。</summary>
    public AppServices Services { get; private set; } = null!;

    /// <summary>当前主窗口；文件选择器需要其窗口句柄。</summary>
    public Window? MainWindow => _window;

    /// <summary>在主窗口底部显示轻提示；窗口未就绪时忽略。</summary>
    /// <param name="message">提示文案。</param>
    /// <param name="severity">语义级别，决定图标字形。</param>
    public void ShowToast(string message, Controls.ToastSeverity severity = Controls.ToastSeverity.Success)
    {
        if (_window is MainWindow main)
        {
            main.ShowToast(message, severity);
        }
    }

    /// <summary>
    /// 创建并激活主窗口，同时启动应用日志与启动自检。
    /// </summary>
    /// <param name="args">启动参数。</param>
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (!AdministratorGuard.EnsureElevatedOrExit())
        {
            return;
        }

        Services = new AppServices(DispatcherQueue.GetForCurrentThread());
        // 兜底拦截 UI 线程逃逸异常（async void 事件、定时器 Tick、ContentDialog/选择器 COM 异常等），
        // 记录后保持界面存活，避免整进程静默闪退。
        UnhandledException += OnUnhandledException;
        var options = AppStartupOptions.Parse(StartupArguments);
        _startupOptions = options;
        _postLogonGate = EvaluatePostLogonGate(options.PostDeploy);
        Services.Theme.ApplyInitial(Resources);
        if (_postLogonGate is PostLogonStartupGate.WaitForOptimization or PostLogonStartupGate.OptimizationFailed)
        {
            Services.SetInitialRoute(null);
            _window = new PostLogonWaitWindow(
                Services,
                _postLogonGate == PostLogonStartupGate.OptimizationFailed);
            AttachWindowEvents(_window);
            _window.Activate();
            Services.TrackStartup(InitializeAsync(Services.ShutdownRequested));
            return;
        }

        if (options.PostDeploy)
        {
            Services.RequestPostDeploySoftwarePage();
        }

        Services.SetInitialRoute(options.Route ?? (options.PostDeploy ? "software" : null));
        _window = new MainWindow();
        AttachWindowEvents(_window);
        _window.Activate();
        _ = Services.Theme.RefreshWallpaperAsync();
        Services.TrackStartup(InitializeAsync(Services.ShutdownRequested));
    }

    private void AttachWindowEvents(Window window)
    {
        if (Services.PeDeploy is { } peDeploy)
        {
            peDeploy.ParentWindowHandleProvider = () => WindowNative.GetWindowHandle(window);
        }

        window.AppWindow.Closing += OnWindowClosing;
        window.Activated += OnWindowActivated;
    }

    private async Task InitializeAsync(CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Services.Logger.LogAsync(
                LogEntry.Create(
                    LogLevel.Information,
                    "app.started",
                    properties: new Dictionary<string, object?>
                    {
                        ["version"] = "0.2.0-p2",
                        ["logFile"] = Services.LogFilePath,
                        ["cacheRoot"] = Services.Paths.CacheRoot
                    }),
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            await Services.ShellIconOverlayRepair.RepairAndLogAsync(cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            if (_startupOptions.PostDeploy
                && _postLogonGate is PostLogonStartupGate.Immediate or PostLogonStartupGate.ReadyAfterReboot)
            {
                await HandlePostDeployStartupAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var fontLevel = _fontProvisioning is { } fontResult
                && fontResult.BundledCount >= BundledFontProvisioner.KnownFonts.Count
                    ? LogLevel.Information
                    : LogLevel.Warning;
            await Services.Logger.LogAsync(
                LogEntry.Create(
                    fontLevel,
                    "app.fonts.provisioned",
                    properties: new Dictionary<string, object?>
                    {
                        ["bundled"] = _fontProvisioning?.BundledCount ?? 0,
                        ["copied"] = _fontProvisioning?.CopiedCount ?? 0,
                        ["registered"] = _fontProvisioning?.RegisteredCount ?? 0,
                        ["changed"] = _fontProvisioning?.Changed ?? false,
                        ["error"] = _fontProvisioning is null ? UiFontBootstrap.LastError : null
                    }),
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            await Services.StartupSelfCheck.RunAsync();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 窗口关闭导致启动初始化取消。
        }
        catch (Exception exception)
        {
            // 启动初始化失败不产生未观察任务异常。
            try
            {
                await Services.Logger.LogAsync(
                    LogEntry.Create(
                        LogLevel.Warning,
                        "app.initialize.failed",
                        exception: exception.Message),
                    CancellationToken.None);
            }
            catch (Exception)
            {
                // 关闭过程中日志接收器可能已释放，忽略收尾写日志失败。
            }
        }
    }

    private static PostLogonStartupGate EvaluatePostLogonGate(bool postDeploy)
    {
        if (!postDeploy)
        {
            return PostLogonStartupGate.Immediate;
        }

        var state = PostLogonStateStore.CreateDefault().TryRead(out _);
        if (state is null)
        {
            return File.Exists(PostLogonConstants.InOsCoordinatorPath)
                ? PostLogonStartupGate.WaitForOptimization
                : PostLogonStartupGate.Immediate;
        }

        if (string.Equals(state.Status, PostLogonConstants.StatusFailed, StringComparison.OrdinalIgnoreCase))
        {
            return PostLogonStartupGate.OptimizationFailed;
        }

        if (PostLogonStateStore.IsUnfinished(state) || PostLogonStateStore.IsCompletedAwaitingReboot(state))
        {
            return PostLogonStartupGate.WaitForOptimization;
        }

        if (PostLogonStateStore.IsCompletedAfterReboot(state))
        {
            return PostLogonStartupGate.ReadyAfterReboot;
        }

        return PostLogonStartupGate.WaitForOptimization;
    }

    private async Task HandlePostDeployStartupAsync(CancellationToken cancellationToken)
    {
        await Services.Logger.LogAsync(
            LogEntry.Create(
                LogLevel.Information,
                "app.postdeploy.startup",
                properties: new Dictionary<string, object?>
                {
                    ["route"] = _startupOptions.Route,
                    ["postDeploy"] = _startupOptions.PostDeploy,
                    ["arguments"] = string.Join(' ', StartupArguments)
                }),
            cancellationToken);

        await TryDeleteLaunchTaskAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var shortcuts = PostDeployShortcutService.EnsureShortcuts(Services.Logger);
            await Services.Logger.LogAsync(
                LogEntry.Create(
                    shortcuts > 0 ? LogLevel.Information : LogLevel.Warning,
                    "app.postdeploy.shortcuts",
                    properties: new Dictionary<string, object?>
                    {
                        ["created"] = shortcuts,
                        ["baseDirectory"] = AppContext.BaseDirectory
                    }),
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await Services.Logger.LogAsync(
                LogEntry.Create(
                    LogLevel.Warning,
                    "app.postdeploy.shortcuts",
                    properties: new Dictionary<string, object?>
                    {
                        ["created"] = 0,
                        ["error"] = exception.Message
                    }),
                cancellationToken);
        }
    }

    private async Task TryDeleteLaunchTaskAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await Services.ProcessRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "schtasks.exe",
                    Arguments = ["/delete", "/f", "/tn", PostDeployConstants.LaunchTaskName],
                    Timeout = TimeSpan.FromSeconds(30)
                },
                cancellationToken);
            await Services.Logger.LogAsync(
                LogEntry.Create(
                    result.Succeeded ? LogLevel.Information : LogLevel.Warning,
                    "app.postdeploy.task_deleted",
                    properties: new Dictionary<string, object?>
                    {
                        ["taskName"] = PostDeployConstants.LaunchTaskName,
                        ["succeeded"] = result.Succeeded,
                        ["exitCode"] = result.ExitCode,
                        ["timedOut"] = result.TimedOut,
                        ["error"] = result.Succeeded ? null : result.StandardError
                    }),
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // 删除一次性计划任务失败不阻断应用启动。
            await Services.Logger.LogAsync(
                LogEntry.Create(
                    LogLevel.Warning,
                    "app.postdeploy.task_deleted",
                    properties: new Dictionary<string, object?>
                    {
                        ["taskName"] = PostDeployConstants.LaunchTaskName,
                        ["succeeded"] = false,
                        ["error"] = exception.Message
                    }),
                cancellationToken);
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (_shutdownCoordinator.Phase != ShutdownPhase.Idle)
        {
            return;
        }

        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            _ = Services.Theme.RefreshWallpaperAsync();
        }
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        // 拦截 UI 线程逃逸异常，记录后保持界面存活，避免整进程静默闪退。
        e.Handled = true;
        if (_unhandledGuard)
        {
            return;
        }

        _unhandledGuard = true;
        try
        {
            WriteCrashLog(e.Exception);
            _ = LogUnhandledAsync(e.Exception);
        }
        catch (Exception)
        {
            // 兜底处理本身失败时不再抛出，避免二次崩溃。
        }
        finally
        {
            _unhandledGuard = false;
        }

        ShowToast(Services.Strings.Get("App.UnhandledError"), Controls.ToastSeverity.Error);
    }

    private async Task LogUnhandledAsync(Exception exception)
    {
        try
        {
            await Services.Logger.LogAsync(
                LogEntry.Create(LogLevel.Error, "app.unhandled.exception", exception: exception.ToString()),
                CancellationToken.None);
        }
        catch (Exception)
        {
            // 记录未捕获异常失败时忽略。
        }
    }

    private void WriteCrashLog(Exception exception)
    {
        try
        {
            // 崩溃落盘属日志写入，必须走统一脱敏（治理测试 LogWriteSourceGovernanceTests 约束）。
            var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] {exception}{Environment.NewLine}{Environment.NewLine}";
            File.AppendAllText(
                Path.Combine(Services.Paths.LogDirectory, "crash.log"),
                LogRedactor.RedactText(line));
        }
        catch (Exception)
        {
            // 崩溃日志写入失败不影响主流程。
        }
    }

    private async void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        var window = _window;
        if (window is PostLogonWaitWindow waitWindow)
        {
            waitWindow.PrepareForClose();
        }

        await _shutdownCoordinator.HandleClosingAsync(
            requestCancel: () => args.Cancel = true,
            shutdown: cancellationToken => Services.ShutdownAsync(cancellationToken),
            detach: () =>
            {
                sender.Closing -= OnWindowClosing;
                if (window is not null)
                {
                    window.Activated -= OnWindowActivated;
                }
            },
            close: () =>
            {
                _window = null;
                window?.Close();
            });
    }

    private enum PostLogonStartupGate
    {
        Immediate,
        WaitForOptimization,
        OptimizationFailed,
        ReadyAfterReboot
    }
}
