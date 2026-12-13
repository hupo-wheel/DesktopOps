using DesktopOps.App.Services;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Settings;
using DesktopOps.Infrastructure.Fonts;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DesktopOps.App;

/// <summary>
/// DesktopOps Assistant 的 WinUI 3 应用入口。
/// </summary>
public partial class App : Application
{
    private const string GnomeThemeFile = "GnomeTheme.xaml";
    private const string MaterialThemeFile = "MaterialTheme.xaml";

    private Window? _window;
    private ResourceDictionary? _gnomeTheme;
    private ResourceDictionary? _materialTheme;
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

    /// <summary>
    /// 切换设计风格：两套主题字典均已在 App.xaml 中静态合并（保证样式 BasedOn 链可解析），
    /// 这里只调整 MergedDictionaries 的成员，使目标主题位于最后生效。
    /// </summary>
    /// <param name="style">界面设计风格。</param>
    public void ApplyUiStyle(UiStyle style)
    {
        var dictionaries = Resources.MergedDictionaries;
        _gnomeTheme ??= FindThemeDictionary(dictionaries, GnomeThemeFile);
        _materialTheme ??= FindThemeDictionary(dictionaries, MaterialThemeFile);
        if (_gnomeTheme is null || _materialTheme is null)
        {
            return;
        }

        dictionaries.Remove(_gnomeTheme);
        dictionaries.Remove(_materialTheme);
        dictionaries.Add(style == UiStyle.Material ? _materialTheme : _gnomeTheme);
    }

    private static ResourceDictionary? FindThemeDictionary(
        IList<ResourceDictionary> dictionaries, string fileName)
        => dictionaries.FirstOrDefault(d =>
            d.Source is not null
            && d.Source.OriginalString.EndsWith(fileName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 创建并激活主窗口，同时启动应用日志与启动自检。
    /// </summary>
    /// <param name="args">启动参数。</param>
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Services = new AppServices(DispatcherQueue.GetForCurrentThread());
        ApplyUiStyle(Services.Settings.UiStyle);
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

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        Services.Dispose();
        _window = null;
    }
}
