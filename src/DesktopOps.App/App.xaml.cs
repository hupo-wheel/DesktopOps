using DesktopOps.App.Services;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Fonts;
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
        Services.Theme.ApplyInitial(Resources);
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

        if (_fontProvisioning is { Changed: true } provisioning)
        {
            await Services.Logger.LogAsync(
                LogEntry.Create(
                    LogLevel.Information,
                    "app.fonts.provisioned",
                    properties: new Dictionary<string, object?>
                    {
                        ["bundled"] = provisioning.BundledCount,
                        ["copied"] = provisioning.CopiedCount,
                        ["registered"] = provisioning.RegisteredCount
                    }),
                CancellationToken.None);
        }

        await Services.StartupSelfCheck.RunAsync();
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
}
