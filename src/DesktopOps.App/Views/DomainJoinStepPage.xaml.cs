using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>向导第 6 步：可选加入公司域。</summary>
public sealed partial class DomainJoinStepPage : Page
{
    /// <summary>初始化第 6 步页面。</summary>
    public DomainJoinStepPage()
    {
        var services = ((App)Application.Current).Services;
        ViewModel = new DomainJoinStepViewModel(
            services.Wizard,
            services.Strings,
            services.Settings);
        InitializeComponent();
    }

    /// <summary>第 6 步显示模型。</summary>
    public DomainJoinStepViewModel ViewModel { get; }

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
            Frame?.Navigate(typeof(NetworkConfigStepPage));
        }
    }

    private void OnJoinPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox box)
        {
            ViewModel.DomainPassword = box.Password;
        }
    }
}
