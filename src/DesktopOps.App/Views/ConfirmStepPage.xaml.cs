using System.Collections.ObjectModel;
using System.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Pe;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>统一确认页：新手第 4 步与专家第 6 步共用（配置摘要、准备工作检查、生成/导出与“开始执行”）。</summary>
public sealed partial class ConfirmStepPage : Page, INotifyPropertyChanged
{
    private readonly AppServices _services;
    private readonly StringResources _strings;
    private DispatcherQueueTimer? _finalConfirmTimer;

    /// <summary>初始化统一确认页。</summary>
    public ConfirmStepPage()
    {
        _services = ((App)Application.Current).Services;
        _strings = _services.Strings;
        var draft = _services.DeploymentDrafts.TryLoad(DeploymentDraft.DefaultJobId, out _);
        if (draft is not null)
        {
            WizardDraftBinder.Apply(draft, _services.Wizard);
        }

        Review = new ReviewExportViewModel(
            _services.Wizard,
            _services.Strings,
            _services.DnsPresets,
            _services.RegistryManifests,
            _services.OfflineRegistry,
            _services.ProcessRunner,
            _services.DeployPlans,
            _services.Paths.DeployDirectory);
        Pe = new PeDeployViewModel(_services.Strings, _services.PeDeploy, _services.GenerateUnattendForSession);
        var isNovice = _services.Settings.WizardMode == DesktopOps.Core.Settings.WizardMode.Novice;
        BackButtonText = _strings.Get(isNovice ? "Review.Confirm.BackNovice" : "Review.Back");
        PreflightSummary = _strings.Get("Review.Confirm.PreflightPending");
        NoticeMessage = string.Empty;
        NoticeSeverity = InfoBarSeverity.Informational;
        InitializeComponent();
        Loaded += OnLoaded;
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>生成/导出/审阅视图模型。</summary>
    public ReviewExportViewModel Review { get; }

    /// <summary>闭环部署（载体来源、预检）视图模型。</summary>
    public PeDeployViewModel Pe { get; }

    /// <summary>准备工作检查结果。</summary>
    public ObservableCollection<PreflightCheckItemViewModel> PreflightItems { get; } = [];

    /// <summary>预检汇总文案。</summary>
    public string PreflightSummary { get; private set; }

    /// <summary>返回按钮文案（按向导模式）。</summary>
    public string BackButtonText { get; }

    /// <summary>页面级提示文案。</summary>
    public string NoticeMessage { get; private set; }

    /// <summary>页面级提示级别。</summary>
    public InfoBarSeverity NoticeSeverity { get; private set; }

    /// <summary>页面级提示是否打开。</summary>
    public bool IsNoticeOpen => NoticeMessage.Length > 0;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        Review.Generate();
        await Review.GenerateDeployPlanAsync();
        await Pe.RefreshAsync();
        await RefreshPreflightAsync();
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        var isNovice = _services.Settings.WizardMode == DesktopOps.Core.Settings.WizardMode.Novice;
        Frame?.Navigate(isNovice ? typeof(NoviceAccountPage) : typeof(OptimizationStepPage));
    }

    private async Task<IReadOnlyList<PreflightCheck>> RefreshPreflightAsync()
    {
        var checks = await _services.PeDeploy.EvaluatePreflightAsync(Pe.CarrierPath, Pe.StagingDirectory)
            .ConfigureAwait(true);
        PreflightItems.Clear();
        foreach (var check in checks)
        {
            PreflightItems.Add(new PreflightCheckItemViewModel(check.Title, check.Message, check.Severity));
        }

        var pass = checks.Count(item => item.Severity == PreflightSeverity.Pass);
        var warn = checks.Count(item => item.Severity == PreflightSeverity.Warning);
        var fail = checks.Count(item => item.Severity == PreflightSeverity.Fail);
        PreflightSummary = _strings.Format("Review.Confirm.PreflightSummary", checks.Count, pass, warn, fail);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreflightSummary)));
        return checks;
    }

    private void SetNotice(string message, InfoBarSeverity severity)
    {
        NoticeMessage = message;
        NoticeSeverity = severity;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NoticeMessage)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NoticeSeverity)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsNoticeOpen)));
    }

    private async void OnRecheckClick(object sender, RoutedEventArgs e)
    {
        SetNotice(string.Empty, InfoBarSeverity.Informational);
        await RefreshPreflightAsync();
    }

    private async void OnCarrierLostFocus(object sender, RoutedEventArgs e)
    {
        await RefreshPreflightAsync();
    }

    private void OnGenerateClick(object sender, RoutedEventArgs e)
    {
        Review.Generate();
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        await Review.ExportAsync();
    }

    private void OnDryRunClick(object sender, RoutedEventArgs e)
    {
        Review.BuildHiveDryRunScript();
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
            await Review.ExecuteHiveAsync();
        }
    }

    private async void OnGenerateDeployPlanClick(object sender, RoutedEventArgs e)
    {
        await Review.GenerateDeployPlanAsync();
    }

    private async void OnStartExecutionClick(object sender, RoutedEventArgs e)
    {
        SetNotice(string.Empty, InfoBarSeverity.Informational);
        var checks = await RefreshPreflightAsync();
        var blocking = checks.Where(check => check.Severity == PreflightSeverity.Fail).ToList();
        if (blocking.Count > 0)
        {
            SetNotice(
                _strings.Format(
                    "Review.Confirm.NotReady",
                    string.Join("；", blocking.Select(check => check.Title + "：" + check.Message))),
                InfoBarSeverity.Error);
            return;
        }

        if (!await ConfirmStartAsync())
        {
            return;
        }

        // 生成部署计划预览（只读探测）；是否被阻断不影响跳转，阻断原因会由执行中心预检在终端与错误卡片中呈现。
        await Review.ReportFinalConfirmedAsync();
        _services.RequestExecutionStart();
        if (!ShellNavigation.NavigateToDeployCenter())
        {
            _services.ConsumeExecutionStart();
            SetNotice(_strings.Get("Review.Confirm.NavFailed"), InfoBarSeverity.Error);
        }
    }

    private async Task<bool> ConfirmStartAsync()
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock
        {
            Text = _strings.Get("Review.FinalConfirmWarning"),
            TextWrapping = TextWrapping.Wrap
        });
        foreach (var line in Review.BuildFinalConfirmItems())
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

        return result == ContentDialogResult.Primary;
    }
}
