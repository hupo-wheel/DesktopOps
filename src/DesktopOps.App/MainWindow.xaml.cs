using DesktopOps.App.Views;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DesktopOps.App;

/// <summary>
/// 应用主窗口：自绘标题栏 + 侧边栏导航。
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly Dictionary<string, Button> _navButtons = new();

    /// <summary>
    /// 初始化主窗口、启用自绘标题栏并进入执行页。
    /// </summary>
    public MainWindow()
    {
        InitializeComponent();
        Title = "DesktopOps Assistant";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);

        _navButtons["execution"] = NavExecution;
        _navButtons["wizard"] = NavWizard;
        _navButtons["deploycenter"] = NavDeployCenter;
        _navButtons["logs"] = NavLogs;
        _navButtons["appearance"] = NavAppearance;

        ContentFrame.Navigated += (_, args) => UpdateNavSelection(args.SourcePageType);
        ApplyThemeMode(((App)Application.Current).Services.Settings.Appearance.ThemeMode);
        ContentFrame.Navigate(typeof(ExecutionPage));
    }

    /// <summary>按外观设置切换根元素明暗模式。</summary>
    /// <param name="mode">主题模式。</param>
    public void ApplyThemeMode(DesktopOps.Core.Settings.AppThemeMode mode)
    {
        RootGrid.RequestedTheme = mode switch
        {
            DesktopOps.Core.Settings.AppThemeMode.Light => ElementTheme.Light,
            DesktopOps.Core.Settings.AppThemeMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
    }

    private void OnNavClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag })
        {
            return;
        }

        var pageType = tag switch
        {
            "execution" => typeof(ExecutionPage),
            "wizard" => typeof(WizardPage),
            "deploycenter" => typeof(DeployCenterPage),
            "logs" => typeof(LogsPage),
            "appearance" => typeof(AppearancePage),
            _ => null
        };

        if (pageType is not null && ContentFrame.CurrentSourcePageType != pageType)
        {
            ContentFrame.Navigate(pageType);
        }
    }

    private void UpdateNavSelection(Type pageType)
    {
        var selectedTag = pageType switch
        {
            _ when pageType == typeof(ExecutionPage) => "execution",
            _ when pageType == typeof(WizardPage) => "wizard",
            _ when pageType == typeof(DeployCenterPage) => "deploycenter",
            _ when pageType == typeof(LogsPage) => "logs",
            _ when pageType == typeof(AppearancePage) => "appearance",
            _ => null
        };

        var selectedBrush = SidebarSelectedProbe.Background is Brush probe
            ? probe
            : new SolidColorBrush(Colors.Transparent);
        var transparentBrush = new SolidColorBrush(Colors.Transparent);

        foreach (var (tag, button) in _navButtons)
        {
            var selected = tag == selectedTag;
            button.Background = selected ? selectedBrush : transparentBrush;
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
