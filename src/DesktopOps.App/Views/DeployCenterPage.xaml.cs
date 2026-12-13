using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>执行中心：展示本机导出配置包与部署计划（dry-run）。</summary>
public sealed partial class DeployCenterPage : Page
{
    private readonly StringResources _strings;

    /// <summary>初始化执行中心页面。</summary>
    public DeployCenterPage()
    {
        var services = ((App)Application.Current).Services;
        _strings = services.Strings;
        ViewModel = new DeployCenterViewModel(
            services.Strings,
            services.ProcessRunner,
            services.Paths.DeployDirectory,
            services.Paths.DeployPlansDirectory);
        InitializeComponent();
        Loaded += OnLoaded;
    }

    /// <summary>执行中心显示模型。</summary>
    public DeployCenterViewModel ViewModel { get; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        ViewModel.Load();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        ViewModel.Load();
    }

    private async void OnOpenClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DeployPackageItemViewModel item)
        {
            await ViewModel.OpenAsync(item);
        }
    }

    private async void OnOpenPlansDirectoryClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.OpenPlansDirectoryAsync();
    }

    private async void OnPlanDetailClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not DeployPlanItemViewModel item)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = item.PlanId,
            Content = new ScrollViewer
            {
                MaxHeight = 480,
                Content = new TextBlock
                {
                    FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                    IsTextSelectionEnabled = true,
                    Text = item.DetailText,
                    TextWrapping = TextWrapping.NoWrap
                }
            },
            CloseButtonText = _strings.Get("DeployCenter.Close")
        };
        await dialog.ShowAsync();
    }
}
