using System.Collections.Specialized;
using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Pe;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using WinRT.Interop;

namespace DesktopOps.App.Views;

/// <summary>执行中心：执行进度与步骤、kitty 风格终端日志、PE 引导部署入口与导出配置包/部署计划。</summary>
public sealed partial class DeployCenterPage : Page
{
    private readonly AppServices _services;
    private readonly StringResources _strings;
    private DispatcherQueueTimer? _copyResetTimer;

    /// <summary>初始化执行中心页面。</summary>
    public DeployCenterPage()
    {
        _services = ((App)Application.Current).Services;
        _strings = _services.Strings;
        ViewModel = new DeployCenterViewModel(
            _services.Strings,
            _services.ProcessRunner,
            _services.Paths.DeployDirectory,
            _services.Paths.DeployPlansDirectory);
        PeViewModel = new PeDeployViewModel(_services.Strings, _services.PeDeploy, _services.GenerateUnattendForSession);
        Run = new ExecutionCenterViewModel(PeViewModel, _services.LogStore, _services.Strings);
        InitializeComponent();
        Run.TerminalLines.CollectionChanged += OnTerminalLinesChanged;
        Loaded += OnLoaded;
        Unloaded += (_, _) => PeViewModel.StopAutoRebootCountdown();
    }

    /// <summary>导出配置包与部署计划显示模型。</summary>
    public DeployCenterViewModel ViewModel { get; }

    /// <summary>PE 引导部署显示模型。</summary>
    public PeDeployViewModel PeViewModel { get; }

    /// <summary>执行进度、步骤与终端日志显示模型。</summary>
    public ExecutionCenterViewModel Run { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        ViewModel.Load();
        await PeViewModel.RefreshAsync();
        if (_services.ConsumeExecutionStart())
        {
            await PeViewModel.StartDeploymentAsync(autoAdvance: true);
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        ViewModel.Load();
        await PeViewModel.RefreshAsync();
    }

    private void OnTerminalLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // 低优先级排队：等 ItemsControl 布局完成后再量取 ScrollableHeight，保证始终滚到最新一行。
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            TerminalScroll.UpdateLayout();
            TerminalScroll.ChangeView(null, TerminalScroll.ScrollableHeight, null, true);
        });
    }

    private void OnCopyTerminalClick(object sender, RoutedEventArgs e)
    {
        var package = new DataPackage();
        package.SetText(Run.TerminalText);
        Clipboard.SetContent(package);
        CopyTerminalButton.Content = _strings.Get("DeployCenter.TerminalCopied");
        _copyResetTimer?.Stop();
        var timer = DispatcherQueue.CreateTimer();
        _copyResetTimer = timer;
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            CopyTerminalButton.Content = _strings.Get("DeployCenter.TerminalCopy");
            if (ReferenceEquals(_copyResetTimer, timer))
            {
                _copyResetTimer = null;
            }
        };
        timer.Start();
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

    private async void OnPeCarrierBrowseClick(object sender, RoutedEventArgs e)
    {
        var window = ((App)Application.Current).MainWindow;
        if (window is null)
        {
            return;
        }

        var windowId = Win32Interop.GetWindowIdFromWindow(WindowNative.GetWindowHandle(window));
        if (PeViewModel.CarrierKindIndex == 0)
        {
            var folderPicker = new FolderPicker(windowId);
            var folder = await folderPicker.PickSingleFolderAsync();
            if (folder is not null)
            {
                PeViewModel.CarrierPath = folder.Path;
            }
        }
        else
        {
            var filePicker = new FileOpenPicker(windowId);
            filePicker.FileTypeFilter.Add(".iso");
            var file = await filePicker.PickSingleFileAsync();
            if (file is not null)
            {
                PeViewModel.CarrierPath = file.Path;
            }
        }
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
        await PeViewModel.StartDeploymentAsync(autoAdvance: true);
    }

    private async void OnChangeImageClick(object sender, RoutedEventArgs e)
    {
        var bodyKey = PeViewModel.IsLoopRebootPending || PeViewModel.CenterState == DeploymentCenterState.BootRegistered
            ? "PeDeploy.ChangeImage.ConfirmBoot"
            : PeViewModel.IsLoopRunning && !PeViewModel.IsLoopAwaitingConfirm
                ? "PeDeploy.ChangeImage.ConfirmRunning"
                : "PeDeploy.ChangeImage.ConfirmPrepared";
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get("PeDeploy.ChangeImage.ConfirmTitle"),
            Content = _strings.Get(bodyKey),
            PrimaryButtonText = _strings.Get("PeDeploy.ChangeImage.ConfirmPrimary"),
            CloseButtonText = _strings.Get("PeDeploy.ConfirmCancel"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        if (!await PeViewModel.CancelDeploymentForImageChangeAsync())
        {
            return;
        }

        if (!ShellNavigation.NavigateToWizardImageSource())
        {
            ((App)Application.Current).ShowToast(_strings.Get("PeDeploy.ChangeImageNavFailed"));
        }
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

    private async void OnRetryClick(object sender, RoutedEventArgs e)
    {
        PeViewModel.ResetLoop();
        await PeViewModel.StartDeploymentAsync(autoAdvance: true);
        await PeViewModel.RefreshAsync();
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
