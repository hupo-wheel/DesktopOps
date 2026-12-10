using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>向导第 2 步：枚举并选择镜像索引。</summary>
public sealed partial class ImageSelectionStepPage : Page
{
    /// <summary>初始化第 2 步页面。</summary>
    public ImageSelectionStepPage()
    {
        var services = ((App)Application.Current).Services;
        ViewModel = new ImageSelectionStepViewModel(
            services.ImageIndexes,
            services.Wizard,
            services.Logger);
        InitializeComponent();
        Loaded += OnLoaded;
    }

    /// <summary>第 2 步显示模型。</summary>
    public ImageSelectionStepViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        await ViewModel.RefreshAsync();
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (Frame?.CanGoBack == true)
        {
            Frame.GoBack();
        }
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        Frame?.Navigate(typeof(DeployTargetStepPage));
    }
}
