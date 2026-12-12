using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>执行页：展示启动自检结果与整体运行条件。</summary>
public sealed partial class ExecutionPage : Page
{
    /// <summary>初始化执行页并绑定启动自检状态。</summary>
    public ExecutionPage()
    {
        ViewModel = ((App)Application.Current).Services.StartupSelfCheck;
        InitializeComponent();
    }

    /// <summary>启动自检显示模型。</summary>
    public StartupSelfCheckViewModel ViewModel { get; }

    private void OnStartDeployClick(object sender, RoutedEventArgs e)
    {
        Frame.Navigate(typeof(WizardPage));
    }
}
