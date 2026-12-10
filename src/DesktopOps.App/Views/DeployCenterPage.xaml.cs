using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>执行中心：只读展示本机导出配置包。</summary>
public sealed partial class DeployCenterPage : Page
{
    /// <summary>初始化执行中心页面。</summary>
    public DeployCenterPage()
    {
        var services = ((App)Application.Current).Services;
        ViewModel = new DeployCenterViewModel(
            services.Strings,
            services.ProcessRunner,
            services.Paths.DeployDirectory);
        InitializeComponent();
        Loaded += OnLoaded;
    }

    /// <summary>执行中心显示模型。</summary>
    public DeployCenterViewModel ViewModel { get; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        ViewModel.Load();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        ViewModel.Load();
    }

    private async void OnOpenClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DeployPackageItemViewModel item)
        {
            await ViewModel.OpenAsync(item);
        }
    }
}
