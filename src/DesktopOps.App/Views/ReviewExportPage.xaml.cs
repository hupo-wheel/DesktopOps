using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>向导第 8 步：生成、审阅、导出与离线注册表注入。</summary>
public sealed partial class ReviewExportPage : Page
{
    private readonly StringResources _strings;

    /// <summary>初始化第 8 步页面。</summary>
    public ReviewExportPage()
    {
        var services = ((App)Application.Current).Services;
        _strings = services.Strings;
        ViewModel = new ReviewExportViewModel(
            services.Wizard,
            services.Strings,
            services.DnsPresets,
            services.RegistryManifests,
            services.OfflineRegistry,
            services.ProcessRunner,
            services.Paths.UnattendDirectory);
        InitializeComponent();
        Loaded += OnLoaded;
    }

    /// <summary>第 8 步显示模型。</summary>
    public ReviewExportViewModel ViewModel { get; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        ViewModel.Generate();
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (Frame?.CanGoBack == true)
        {
            Frame.GoBack();
        }
    }

    private void OnGenerateClick(object sender, RoutedEventArgs e)
    {
        ViewModel.Generate();
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.ExportAsync();
    }

    private void OnDryRunClick(object sender, RoutedEventArgs e)
    {
        ViewModel.BuildHiveDryRunScript();
    }

    private async void OnHiveInjectClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get("Review.HiveConfirmTitle"),
            Content = _strings.Get("Review.HiveConfirmBody"),
            PrimaryButtonText = _strings.Get("Review.HiveConfirmPrimary"),
            CloseButtonText = _strings.Get("Review.HiveConfirmCancel"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.ExecuteHiveAsync();
        }
    }
}
