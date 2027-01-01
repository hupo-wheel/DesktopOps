using System.Collections.ObjectModel;
using System.ComponentModel;
using DesktopOps.App.Controls;
using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Pe;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace DesktopOps.App.Views;

/// <summary>统一确认页：新手第 5 步与专家第 6 步共用（配置摘要、准备工作检查、生成/导出与“开始执行”）。</summary>
public sealed partial class ConfirmStepPage : Page, INotifyPropertyChanged
{
    private readonly AppServices _services;
    private readonly StringResources _strings;
    private DispatcherQueueTimer? _finalConfirmTimer;
    private bool _isChecking;
    private IReadOnlyList<PreflightCheck>? _lastPreflightChecks;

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

    /// <summary>准备工作检查是否进行中（期间禁用「开始执行」与「重新检查」，避免检查未跑完就点）。</summary>
    public bool IsChecking
    {
        get => _isChecking;
        set
        {
            if (_isChecking == value)
            {
                return;
            }

            _isChecking = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecking)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanStart)));
        }
    }

    /// <summary>是否允许点击「开始执行」（准备工作检查完成后为 true）。</summary>
    public bool CanStart => !_isChecking;

    /// <summary>准备工作检查是否全部通过（决定汇总行文案颜色：通过绿色、有问题红色）。</summary>
    public bool IsPreflightPassed { get; private set; } = true;

    /// <summary>汇总行颜色：通过用成功绿，有问题用危险红。</summary>
    public Brush PreflightSummaryBrush => IsPreflightPassed
        ? new SolidColorBrush(Color.FromArgb(0xFF, 0x2E, 0x7D, 0x32))
        : new SolidColorBrush(Color.FromArgb(0xFF, 0xC6, 0x28, 0x28));

    /// <summary>问题明细列表可见性：全部通过时隐藏整个列表，仅显示"通过"。</summary>
    public Visibility IssuesVisibility => IsPreflightPassed ? Visibility.Collapsed : Visibility.Visible;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        IsChecking = true;
        try
        {
            if (OptimizationSelectionMaterializer.EnsureMaterialized(_services.Wizard, AppContext.BaseDirectory))
            {
                PersistDraft();
            }

            await ResolvePostInstallSelectionAsync();
            Review.Generate();
            await Review.GenerateDeployPlanAsync();
            await Pe.RefreshAsync();
            await RefreshPreflightAsync();
        }
        finally
        {
            IsChecking = false;
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        Frame?.Navigate(typeof(PostInstallSoftwareStepPage));
    }

    private void OnEditPostInstallSoftwareClick(object sender, RoutedEventArgs e)
        => Frame?.Navigate(typeof(PostInstallSoftwareStepPage));

    /// <summary>把重装后软件选择固化为显式列表（未配置时取目录默认勾选）并刷新本页摘要。</summary>
    private async Task ResolvePostInstallSelectionAsync()
    {
        try
        {
            var resolved = await PostInstallSoftwareViewModel
                .ResolveEffectiveSelectionAsync(_services.Wizard, _services.SoftwareCatalog)
                .ConfigureAwait(true);
            if (_services.Wizard.SoftwareSelection is null)
            {
                _services.Wizard.SoftwareSelection = resolved;
                PersistDraft();
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // 软件目录不可用时保留会话原值，摘要按现有选择展示。
        }

        await UpdatePostInstallSummaryAsync();
    }

    private async Task UpdatePostInstallSummaryAsync()
    {
        if (PostInstallSummaryText is null)
        {
            return;
        }

        var selection = _services.Wizard.SoftwareSelection;
        if (selection is null || selection.Count == 0)
        {
            PostInstallSummaryText.Text = "重装后自动软件：未选择（首登后仍会自动打开软件安装页，不会自动安装任何软件）";
            return;
        }

        var names = await PostInstallSoftwareViewModel.ResolveDisplayNamesAsync(selection);
        var shown = names.Count <= 8
            ? string.Join("、", names)
            : string.Join("、", names.Take(8)) + " 等";
        PostInstallSummaryText.Text = $"重装后自动软件：{selection.Count} 项（{shown}）";
    }

    private void PersistDraft()
    {
        try
        {
            var baseline = _services.DeploymentDrafts.TryLoad(DeploymentDraft.DefaultJobId, out _)
                ?? DeploymentDraft.CreateDefault();
            var draft = WizardDraftBinder.Capture(_services.Wizard, baseline);
            _services.DeploymentDrafts.Save(draft);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    private async Task<IReadOnlyList<PreflightCheck>> RefreshPreflightAsync()
    {
        IsChecking = true;
        _lastPreflightChecks = null;
        try
        {
            var checks = await _services.PeDeploy.EvaluatePreflightAsync(Pe.CarrierPath, Pe.StagingDirectory)
                .ConfigureAwait(true);
            _lastPreflightChecks = checks;
            PreflightItems.Clear();
            foreach (var check in checks)
            {
                // 通过项不进列表：全通过时列表整体隐藏，只保留"通过"结论。
                if (check.Severity == PreflightSeverity.Pass)
                {
                    continue;
                }

                PreflightItems.Add(new PreflightCheckItemViewModel(check.Title, check.Message, check.Severity));
            }

            var warn = checks.Count(item => item.Severity == PreflightSeverity.Warning);
            var fail = checks.Count(item => item.Severity == PreflightSeverity.Fail);
            // 汇总只显示结论：全过就一个"通过"；有问题只报数量，细节由下方问题项展开。
            IsPreflightPassed = warn == 0 && fail == 0;
            PreflightSummary = IsPreflightPassed
                ? _strings.Get("Review.Confirm.PreflightPassed")
                : _strings.Format("Review.Confirm.PreflightIssues", warn, fail);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreflightSummary)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPreflightPassed)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IssuesVisibility)));
            return checks;
        }
        finally
        {
            IsChecking = false;
        }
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

    private async void OnCarrierBrowseClick(object sender, RoutedEventArgs e)
    {
        var window = ((App)Application.Current).MainWindow;
        if (window is null)
        {
            return;
        }

        var windowId = Win32Interop.GetWindowIdFromWindow(WindowNative.GetWindowHandle(window));
        if (Pe.CarrierKindIndex == 0)
        {
            var folderPicker = new FolderPicker(windowId);
            var folder = await folderPicker.PickSingleFolderAsync();
            if (folder is not null)
            {
                Pe.CarrierPath = folder.Path;
            }
        }
        else
        {
            var filePicker = new FileOpenPicker(windowId);
            filePicker.FileTypeFilter.Add(".iso");
            var file = await filePicker.PickSingleFileAsync();
            if (file is not null)
            {
                Pe.CarrierPath = file.Path;
            }
        }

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
        // 复用最近一次准备工作检查结果：按钮在检查完成前已禁用，且任何会改变检查结论的操作
        // （选择载体、重新检查）都会自动刷新缓存，因此点击时无需再跑一遍耗时的系统探测，
        // 否则会在弹出倒计时确认框前出现 1~2 秒无反馈的卡顿。
        var checks = _lastPreflightChecks ?? await RefreshPreflightAsync();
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
        const int countdownSeconds = 10;
        var remaining = countdownSeconds;
        var content = new ReinstallConfirmContent();
        content.SetActionItems(await Review.BuildFinalConfirmItemsAsync());
        content.SetCountdown(countdownSeconds, remaining);
        content.SetRemaining(_strings.Format("Review.FinalRemaining", remaining));

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get("Review.FinalConfirmTitle"),
            Content = new ScrollViewer { Content = content, MaxHeight = 460 },
            // 主按钮文案保持固定，倒计时改由内容区文案+进度条呈现：
            // 每秒改写 PrimaryButtonText 会重建命令栏按钮及其弹出层输入站点(IInputPointerSource)，
            // 在提权未打包 WinUI 下确定性触发 CoreMessagingXP 原生 fail-fast（闪退）。
            PrimaryButtonText = _strings.Get("Review.FinalPrimary"),
            PrimaryButtonStyle = Application.Current.Resources["Gnome.DangerButtonStyle"] as Style,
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
            var shown = Math.Max(0, remaining);
            content.SetCountdown(countdownSeconds, shown);
            content.SetRemaining(_strings.Format("Review.FinalRemaining", shown));
            if (remaining > 0)
            {
                return;
            }

            timer.Stop();
            content.SetRemaining(string.Empty);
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
