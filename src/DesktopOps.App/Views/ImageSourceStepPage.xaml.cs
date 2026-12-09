using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>向导第 1 步：配置源、获取并校验镜像。</summary>
public sealed partial class ImageSourceStepPage : Page
{
    /// <summary>初始化第 1 步页面。</summary>
    public ImageSourceStepPage()
    {
        var services = ((App)Application.Current).Services;
        ViewModel = new ImageSourceStepViewModel(
            services.ImageAcquisition,
            services.DispatcherQueue,
            services.Wizard,
            services.Logger);
        InitializeComponent();
        Unloaded += OnUnloaded;
    }

    /// <summary>第 1 步显示模型。</summary>
    public ImageSourceStepViewModel ViewModel { get; }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        Frame?.Navigate(typeof(ImageSelectionStepPage));
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Unloaded -= OnUnloaded;
        ViewModel.Dispose();
    }
}
