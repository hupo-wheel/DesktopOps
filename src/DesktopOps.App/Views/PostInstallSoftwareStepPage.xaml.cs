using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>专家向导第 5 步：重装后软件（部署完成后新系统首次登录时自动打开的软件安装清单）。</summary>
public sealed partial class PostInstallSoftwareStepPage : Page
{
    private readonly AppServices _services;

    /// <summary>初始化页面并创建视图模型。</summary>
    public PostInstallSoftwareStepPage()
    {
        _services = ((App)Application.Current).Services;
        ViewModel = new PostInstallSoftwareViewModel(
            _services.Wizard,
            _services.DeploymentDrafts,
            _services.SoftwareCatalog);
        InitializeComponent();
        Loaded += OnLoaded;
    }

    /// <summary>重装后软件视图模型。</summary>
    public PostInstallSoftwareViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        await ViewModel.LoadAsync();
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (Frame?.CanGoBack == true)
        {
            Frame.GoBack();
        }
        else
        {
            Frame?.Navigate(typeof(OptimizationStepPage));
        }
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsBusy)
        {
            return;
        }

        ViewModel.SaveSelection();
        Frame?.Navigate(typeof(ConfirmStepPage));
    }
}
