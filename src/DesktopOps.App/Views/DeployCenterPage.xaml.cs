using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using DesktopOps.Infrastructure.Pe;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>执行中心：展示本机导出配置包与部署计划（dry-run），并提供 PE 引导部署入口。</summary>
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
        PeViewModel = new PeDeployViewModel(services.Strings, services.PeDeploy, services.GenerateUnattendForSession);
        InitializeComponent();
        Loaded += OnLoaded;
    }

    /// <summary>执行中心显示模型。</summary>
    public DeployCenterViewModel ViewModel { get; }

    /// <summary>PE 引导部署显示模型。</summary>
    public PeDeployViewModel PeViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        ViewModel.Load();
        await PeViewModel.RefreshAsync();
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
                    FontFamily = Application.Current.Resources["Gnome.DisplayFont"] as Microsoft.UI.Xaml.Media.FontFamily
                        ?? new Microsoft.UI.Xaml.Media.FontFamily("Segoe UI"),
                    IsTextSelectionEnabled = true,
                    Text = item.DetailText,
                    TextWrapping = TextWrapping.NoWrap
                }
            },
            CloseButtonText = _strings.Get("DeployCenter.Close")
        };
        await dialog.ShowAsync();
    }

    private async void OnPeRefreshClick(object sender, RoutedEventArgs e)
    {
        await PeViewModel.RefreshAsync();
    }

    private async void OnPePrepareClick(object sender, RoutedEventArgs e)
    {
        await PeViewModel.PreparePlanAsync();
    }

    private async void OnPeRegisterDryRunClick(object sender, RoutedEventArgs e)
    {
        await PeViewModel.RegisterBootAsync(apply: false);
    }

    private async void OnPeRegisterApplyClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(PeViewModel.WimPath)
            || string.IsNullOrWhiteSpace(PeViewModel.StagingDirectory))
        {
            await PeViewModel.RegisterBootAsync(apply: true);
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get("PeDeploy.ConfirmRegisterTitle"),
            Content = new ScrollViewer { Content = BuildRegisterConfirmPanel(), MaxHeight = 420 },
            PrimaryButtonText = _strings.Get("PeDeploy.ConfirmRegisterPrimary"),
            CloseButtonText = _strings.Get("PeDeploy.ConfirmCancel"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await PeViewModel.RegisterBootAsync(apply: true);
        }
    }

    private async void OnPeUnregisterDryRunClick(object sender, RoutedEventArgs e)
    {
        await PeViewModel.UnregisterBootAsync(apply: false);
    }

    private async void OnPeUnregisterApplyClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get("PeDeploy.ConfirmUnregisterTitle"),
            Content = _strings.Get("PeDeploy.ConfirmUnregisterBody"),
            PrimaryButtonText = _strings.Get("PeDeploy.ConfirmUnregisterPrimary"),
            CloseButtonText = _strings.Get("PeDeploy.ConfirmCancel"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await PeViewModel.UnregisterBootAsync(apply: true);
        }
    }

    private async void OnStartDeploymentClick(object sender, RoutedEventArgs e)
    {
        await PeViewModel.StartDeploymentAsync();
    }

    private async void OnConfirmRegisterClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get("PeDeploy.ConfirmRegisterTitle"),
            Content = _strings.Get("PeDeploy.ConfirmRegisterIntro"),
            PrimaryButtonText = _strings.Get("PeDeploy.ConfirmRegisterPrimary"),
            CloseButtonText = _strings.Get("PeDeploy.ConfirmCancel"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await PeViewModel.ConfirmRegisterAsync();
        }
    }

    private async void OnRebootNowClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get("PeDeploy.ConfirmRebootTitle"),
            Content = _strings.Get("PeDeploy.ConfirmRebootBody"),
            PrimaryButtonText = _strings.Get("PeDeploy.ConfirmRebootPrimary"),
            CloseButtonText = _strings.Get("PeDeploy.ConfirmCancel"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await PeViewModel.RebootNowAsync();
        }
    }

    private async void OnCancelBootClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get("PeDeploy.ConfirmUnregisterTitle"),
            Content = _strings.Get("PeDeploy.ConfirmUnregisterBody"),
            PrimaryButtonText = _strings.Get("PeDeploy.ConfirmUnregisterPrimary"),
            CloseButtonText = _strings.Get("PeDeploy.ConfirmCancel"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await PeViewModel.CancelBootAsync();
        }
    }

    private async void OnReportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get("PeDeploy.ReportTitle"),
            Content = new ScrollViewer
            {
                MaxHeight = 420,
                Content = new TextBlock
                {
                    IsTextSelectionEnabled = true,
                    Text = string.IsNullOrWhiteSpace(PeViewModel.ReportText)
                        ? _strings.Get("PeDeploy.None")
                        : PeViewModel.ReportText,
                    TextWrapping = TextWrapping.Wrap
                }
            },
            CloseButtonText = _strings.Get("PeDeploy.Close")
        };
        await dialog.ShowAsync();
    }

    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        PeViewModel.ResetLoop();
        _ = PeViewModel.RefreshAsync();
    }

    private StackPanel BuildRegisterConfirmPanel()
    {
        var panel = new StackPanel { Spacing = 6 };
        AddLine(panel, _strings.Get("PeDeploy.ConfirmRegisterIntro"));
        AddLine(
            panel,
            "• " + _strings.Format("PeDeploy.ConfirmRegisterWim", PeViewModel.WimPath.Trim()));
        AddLine(
            panel,
            "• " + _strings.Format(
                "PeDeploy.ConfirmRegisterSdi",
                string.IsNullOrWhiteSpace(PeViewModel.SdiPath)
                    ? _strings.Get("PeDeploy.ConfirmRegisterSdiDefault")
                    : PeViewModel.SdiPath.Trim()));
        AddLine(
            panel,
            "• " + _strings.Format("PeDeploy.ConfirmRegisterStaging", PeViewModel.StagingDirectory.Trim()));
        AddLine(
            panel,
            "• " + _strings.Format(
                "PeDeploy.ConfirmRegisterDescription",
                string.IsNullOrWhiteSpace(PeViewModel.Description)
                    ? PeBootOrchestrator.DefaultDescription
                    : PeViewModel.Description.Trim()));
        AddLine(
            panel,
            "• " + _strings.Format(
                "PeDeploy.ConfirmRegisterForce",
                _strings.Get(PeViewModel.Force ? "PeDeploy.Yes" : "PeDeploy.No")));
        AddLine(panel, _strings.Get("PeDeploy.ConfirmRegisterRollback"));
        return panel;
    }

    private static void AddLine(StackPanel panel, string text)
    {
        panel.Children.Add(new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap
        });
    }
}
