using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>向导第 7 步：可选静态 IP 与 DNS。</summary>
public sealed partial class NetworkConfigStepPage : Page
{
    /// <summary>初始化第 7 步页面。</summary>
    public NetworkConfigStepPage()
    {
        var services = ((App)Application.Current).Services;
        ViewModel = new NetworkConfigStepViewModel(
            services.Wizard,
            services.Strings,
            services.Settings,
            services.DnsPresets);
        InitializeComponent();
    }

    /// <summary>第 7 步显示模型。</summary>
    public NetworkConfigStepViewModel ViewModel { get; }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (Frame?.CanGoBack == true)
        {
            Frame.GoBack();
        }
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Validate())
        {
            Frame?.Navigate(typeof(OptimizationStepPage));
        }
    }

    private void OnDetectClick(object sender, RoutedEventArgs e)
    {
        ViewModel.DetectAdaptersCommand.Execute(null);
    }
}
