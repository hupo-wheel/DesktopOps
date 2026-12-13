using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>向导第 9 步：生成、审阅、导出与离线注册表注入。</summary>
public sealed partial class ReviewExportPage : Page
{
    private readonly StringResources _strings;
    private DispatcherQueueTimer? _finalConfirmTimer;

    /// <summary>初始化第 9 步页面。</summary>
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
            services.DeployPlans,
            services.Paths.DeployDirectory);
        InitializeComponent();
        Loaded += OnLoaded;
    }

    /// <summary>第 9 步显示模型。</summary>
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

    private async void OnGenerateDeployPlanClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.GenerateDeployPlanAsync();
    }

    private async void OnFinalConfirmClick(object sender, RoutedEventArgs e)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock
        {
            Text = _strings.Get("Review.FinalConfirmWarning"),
            TextWrapping = TextWrapping.Wrap
        });
        foreach (var line in ViewModel.BuildFinalConfirmItems())
        {
            panel.Children.Add(new TextBlock
            {
                Margin = new Thickness(12, 0, 0, 0),
                Text = "• " + line,
                TextWrapping = TextWrapping.Wrap
            });
        }

        panel.Children.Add(new TextBlock
        {
            Margin = new Thickness(0, 8, 0, 0),
            Text = _strings.Get("Review.FinalWaitHint"),
            TextWrapping = TextWrapping.Wrap
        });

        var remaining = 10;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get("Review.FinalConfirmTitle"),
            Content = new ScrollViewer { Content = panel, MaxHeight = 420 },
            PrimaryButtonText = _strings.Format("Review.FinalPrimaryWait", remaining),
            CloseButtonText = _strings.Get("Review.FinalCancel"),
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false
        };

        var timer = DispatcherQueue.CreateTimer();
        _finalConfirmTimer = timer;
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) =>
        {
            remaining--;
            if (remaining > 0)
            {
                dialog.PrimaryButtonText = _strings.Format("Review.FinalPrimaryWait", remaining);
                return;
            }

            timer.Stop();
            dialog.PrimaryButtonText = _strings.Get("Review.FinalPrimary");
            dialog.IsPrimaryButtonEnabled = true;
        };
        timer.Start();

        ContentDialogResult result;
        try
        {
            result = await dialog.ShowAsync();
        }
        finally
        {
            timer.Stop();
            if (ReferenceEquals(_finalConfirmTimer, timer))
            {
                _finalConfirmTimer = null;
            }
        }

        if (result == ContentDialogResult.Primary)
        {
            await ViewModel.ReportFinalConfirmedAsync();
        }
    }
}
