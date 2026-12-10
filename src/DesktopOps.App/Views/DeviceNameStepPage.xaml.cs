using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>向导第 5 步：计算机名。</summary>
public sealed partial class DeviceNameStepPage : Page
{
    /// <summary>初始化第 5 步页面。</summary>
    public DeviceNameStepPage()
    {
        var services = ((App)Application.Current).Services;
        ViewModel = new DeviceNameStepViewModel(services.Wizard, services.Strings);
        InitializeComponent();
    }

    /// <summary>第 5 步显示模型。</summary>
    public DeviceNameStepViewModel ViewModel { get; }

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
            Frame?.Navigate(typeof(DomainJoinStepPage));
        }
    }
}
