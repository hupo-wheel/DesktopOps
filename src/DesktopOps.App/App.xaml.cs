using DesktopOps.App.Services;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Fonts;
using DesktopOps.Infrastructure.Processes;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DesktopOps.App;

/// <summary>
/// DesktopOps Assistant 的 WinUI 3 应用入口。
/// </summary>
public partial class App : Application
{
    private Window? _window;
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
    public void ShowToast(string message)
    {
        if (_window is MainWindow main)
        {
            main.ShowToast(message);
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
            _window.Activated += OnWindowActivated;
            _window.Activate();
            _ = InitializeAsync();
            return;
        }

        if (options.PostDeploy)
        {
            Services.RequestPostDeploySoftwarePage();
        }

        Services.SetInitialRoute(options.Route ?? (options.PostDeploy ? "software" : null));
        _window = new MainWindow();
        _window.Closed += OnWindowClosed;
        _window.Activated += OnWindowActivated;
        _window.Activate();
        _ = Services.Theme.RefreshWallpaperAsync();
        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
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
            CancellationToken.None);

        await Services.ShellIconOverlayRepair.RepairAndLogAsync(CancellationToken.None);

        if (_startupOptions.PostDeploy
            && _postLogonGate is PostLogonStartupGate.Immediate or PostLogonStartupGate.ReadyAfterReboot)
        {
            await HandlePostDeployStartupAsync();
        }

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
            CancellationToken.None);

        await Services.StartupSelfCheck.RunAsync();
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

    private async Task HandlePostDeployStartupAsync()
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
            CancellationToken.None);

        await TryDeleteLaunchTaskAsync();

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
                CancellationToken.None);
        }
        catch (Exception exception)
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
                CancellationToken.None);
        }
    }

    private async Task TryDeleteLaunchTaskAsync()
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
                CancellationToken.None);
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
                CancellationToken.None);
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
                CancellationToken.None);
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            _ = Services.Theme.RefreshWallpaperAsync();
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        Services.Shutdown();
        _window = null;
    }

    private enum PostLogonStartupGate
    {
        Immediate,
        WaitForOptimization,
        OptimizationFailed,
        ReadyAfterReboot
    }
}
