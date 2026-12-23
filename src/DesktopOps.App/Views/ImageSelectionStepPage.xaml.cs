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
            services.Logger,
            services.ServerHardware,
            services.AppxProbe);
        ViewModel.ServerHardwareWarningRequested += OnServerHardwareWarningRequested;
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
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
        Frame?.Navigate(typeof(ImageSourceStepPage));
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanGoNext)
        {
            return;
        }

        // 服务器镜像点击下一步时自动选择“数据中心版（含桌面体验）”；若因此切换了索引则等待新索引扫描完成。
        ViewModel.SelectPreferredServerEdition();
        if (!ViewModel.CanGoNext)
        {
            return;
        }

        Frame?.Navigate(typeof(DeployTargetStepPage));
    }

    private void OnServerHardwareWarningRequested(object? sender, ServerHardwareWarning e)
    {
        _ = ShowServerHardwareDialogAsync(e.Message);
    }

    private async Task ShowServerHardwareDialogAsync(string message)
    {
        if (XamlRoot is null)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "服务器系统安装提示",
            Content = message,
            CloseButtonText = "我知道了",
            DefaultButton = ContentDialogButton.Close
        };
        await dialog.ShowAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Unloaded -= OnUnloaded;
        ViewModel.ServerHardwareWarningRequested -= OnServerHardwareWarningRequested;
        ViewModel.Dispose();
    }
}
