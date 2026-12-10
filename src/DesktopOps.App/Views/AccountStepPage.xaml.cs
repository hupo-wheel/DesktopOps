using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>向导第 4 步：本地账户。</summary>
public sealed partial class AccountStepPage : Page
{
    /// <summary>初始化第 4 步页面。</summary>
    public AccountStepPage()
    {
        var services = ((App)Application.Current).Services;
        ViewModel = new AccountStepViewModel(services.Wizard, services.Strings);
        InitializeComponent();
    }

    /// <summary>第 4 步显示模型。</summary>
    public AccountStepViewModel ViewModel { get; }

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
            Frame?.Navigate(typeof(DeviceNameStepPage));
        }
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox box)
        {
            ViewModel.Password = box.Password;
        }
    }

    private void OnConfirmPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox box)
        {
            ViewModel.ConfirmPassword = box.Password;
        }
    }
}
