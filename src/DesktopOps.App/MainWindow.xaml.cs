using DesktopOps.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App;

/// <summary>
/// 应用主窗口，承载 NavigationView 导航。
/// </summary>
public sealed partial class MainWindow : Window
{
    /// <summary>
    /// 初始化主窗口、设置标题并进入执行页。
    /// </summary>
    public MainWindow()
    {
        InitializeComponent();
        Title = "DesktopOps Assistant";
        ContentFrame.Navigate(typeof(ExecutionPage));
        ShellNavigation.SelectedItem = ShellNavigation.MenuItems[0];
    }

    private void ShellNavigation_SelectionChanged(
        NavigationView sender,
        NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem { Tag: string tag })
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
}
