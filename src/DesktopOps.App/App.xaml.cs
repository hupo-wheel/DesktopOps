using DesktopOps.App.Services;
using DesktopOps.Core.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DesktopOps.App;

/// <summary>
/// DesktopOps Assistant 的 WinUI 3 应用入口。
/// </summary>
public partial class App : Application
{
    private Window? _window;

    /// <summary>
    /// 初始化应用实例并加载全局 XAML 资源。
    /// </summary>
    public App()
    {
        InitializeComponent();
    }

    /// <summary>应用级服务组合根；在 OnLaunched 中创建。</summary>
    public AppServices Services { get; private set; } = null!;

    /// <summary>
    /// 创建并激活主窗口，同时启动应用日志与启动自检。
    /// </summary>
    /// <param name="args">启动参数。</param>
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Services = new AppServices(DispatcherQueue.GetForCurrentThread());
        _window = new MainWindow();
        _window.Closed += OnWindowClosed;
        _window.Activate();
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

        await Services.StartupSelfCheck.RunAsync();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        Services.Dispose();
        _window = null;
    }
}
