using DesktopOps.App.Views;
using DesktopOps.Core.Settings;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DesktopOps.App;

/// <summary>
/// 应用主窗口：自绘标题栏 + 侧边栏导航，支持 GNOME 与 Material 3 两种设计风格。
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

        UpdateStyleToggleText();
        ContentFrame.Navigated += (_, args) => UpdateNavSelection(args.SourcePageType);
        ContentFrame.Navigate(typeof(ExecutionPage));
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
            _ => null
        };

        if (pageType is not null && ContentFrame.CurrentSourcePageType != pageType)
        {
            ContentFrame.Navigate(pageType);
        }
    }

    private void OnStyleToggleClick(object sender, RoutedEventArgs e)
    {
        var app = (App)Application.Current;
        var next = app.Services.Settings.UiStyle == UiStyle.Material
            ? UiStyle.Gnome
            : UiStyle.Material;
        app.Services.Settings.UiStyle = next;
        app.ApplyUiStyle(next);

        ApplyNavButtonStyles();
        UpdateStyleToggleText();

        var current = ContentFrame.CurrentSourcePageType;
        if (current is not null)
        {
            ContentFrame.Navigate(current);
        }
    }

    private void UpdateStyleToggleText()
    {
        var style = ((App)Application.Current).Services.Settings.UiStyle;
        StyleToggleText.Text = style == UiStyle.Material
            ? "界面风格：Material 3"
            : "界面风格：GNOME";
    }

    private void ApplyNavButtonStyles()
    {
        var style = TryGetStyle("Gnome.SidebarItemStyle");
        if (style is null)
        {
            return;
        }

        foreach (var button in _navButtons.Values)
        {
            button.Style = style;
        }

        StyleToggle.Style = style;
    }

    private static Style? TryGetStyle(string key)
    {
        try
        {
            if (((IDictionary<object, object>)Application.Current.Resources).TryGetValue(key, out var value)
                && value is Style style)
            {
                return style;
            }
        }
        catch (InvalidCastException)
        {
        }

        return null;
    }

    private void UpdateNavSelection(Type pageType)
    {
        var selectedTag = pageType switch
        {
            _ when pageType == typeof(ExecutionPage) => "execution",
            _ when pageType == typeof(WizardPage) => "wizard",
            _ when pageType == typeof(DeployCenterPage) => "deploycenter",
            _ when pageType == typeof(LogsPage) => "logs",
            _ => null
        };

        var selectedBrush = SidebarSelectedProbe.Background is Brush probe
            ? probe
            : new SolidColorBrush(Application.Current.RequestedTheme == ApplicationTheme.Dark
                ? Color.FromArgb(0xFF, 0x45, 0x45, 0x45)
                : Colors.White);
        var transparentBrush = new SolidColorBrush(Colors.Transparent);

        foreach (var (tag, button) in _navButtons)
        {
            var selected = tag == selectedTag;
            button.Background = selected ? selectedBrush : transparentBrush;
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
