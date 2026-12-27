using DesktopOps.App.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using WinRT.Interop;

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
            services.Logger,
            services.IsoMedia,
            services.Processor,
            services.RoutedImageAcquisition);
        ViewModel.LegacyOsCpuWarningRequested += OnLegacyOsCpuWarningRequested;
        ViewModel.ImageAcquired += OnImageAcquired;
        InitializeComponent();
        Unloaded += OnUnloaded;
    }

    /// <summary>第 1 步显示模型。</summary>
    public ImageSourceStepViewModel ViewModel { get; }

    private async void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var window = ((App)Application.Current).MainWindow;
        if (window is null)
        {
            return;
        }

        var picker = new FileOpenPicker(
            Win32Interop.GetWindowIdFromWindow(WindowNative.GetWindowHandle(window)));
        picker.FileTypeFilter.Add(".iso");
        picker.FileTypeFilter.Add(".wim");
        picker.FileTypeFilter.Add(".esd");
        picker.FileTypeFilter.Add(".torrent");

        var result = await picker.PickSingleFileAsync();
        if (result is not null)
        {
            await ViewModel.ApplyPickedPathAsync(result.Path);
        }
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        Frame?.Navigate(typeof(ImageSelectionStepPage));
    }

    private void OnImageAcquired(object? sender, EventArgs e)
    {
        if (ReferenceEquals(Frame?.Content, this))
        {
            Frame!.Navigate(typeof(ImageSelectionStepPage));
        }
    }

    private void OnLegacyOsCpuWarningRequested(object? sender, LegacyOsCpuWarning e)
    {
        _ = ShowLegacyOsCpuDialogAsync(e.Message);
    }

    private async Task ShowLegacyOsCpuDialogAsync(string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "处理器兼容提示",
            Content = message,
            CloseButtonText = "我知道了",
            DefaultButton = ContentDialogButton.Close
        };
        await dialog.ShowAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Unloaded -= OnUnloaded;
        ViewModel.LegacyOsCpuWarningRequested -= OnLegacyOsCpuWarningRequested;
        ViewModel.ImageAcquired -= OnImageAcquired;
        ViewModel.Dispose();
    }
}
