using System.Collections.ObjectModel;
using System.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using DesktopOps.Infrastructure.Deployment;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>新手第 4 步：确认开始（摘要 + 只读预检 + 一键闭环：准备 → 设置引导 → 重启确认）。</summary>
public sealed partial class NoviceConfirmPage : Page, INotifyPropertyChanged
{
    private readonly AppServices _services;
    private readonly StringResources _strings;

    /// <summary>初始化确认开始页面。</summary>
    public NoviceConfirmPage()
    {
        var services = ((App)Application.Current).Services;
        _services = services;
        _strings = services.Strings;
        var draft = services.DeploymentDrafts.TryLoad(DeploymentDraft.DefaultJobId, out _);
        if (draft is not null)
        {
            WizardDraftBinder.Apply(draft, services.Wizard);
        }

        PeViewModel = new PeDeployViewModel(services.Strings, services.PeDeploy, services.GenerateUnattendForSession);
        SummaryImage = BuildImageSummary(services.Wizard);
        SummaryTarget = BuildTargetSummary(services.Wizard);
        PreflightSummary = "正在检查准备工作…";
        InitializeComponent();
        Loaded += OnLoaded;
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>闭环部署显示模型（与执行中心共用同一服务与草稿）。</summary>
    public PeDeployViewModel PeViewModel { get; }

    /// <summary>预检结果列表。</summary>
    public ObservableCollection<PreflightCheckItemViewModel> PreflightItems { get; } = [];

    /// <summary>“装什么”摘要。</summary>
    public string SummaryImage { get; }

    /// <summary>“装到哪”摘要。</summary>
    public string SummaryTarget { get; }

    /// <summary>预检汇总文案。</summary>
    public string PreflightSummary { get; private set; }

    /// <summary>登录账户摘要（只读展示，编辑在“用户名设置”步骤）。</summary>
    public string AccountSummary
    {
        get
        {
            var account = _services.Wizard.Configuration.Account;
            var user = string.IsNullOrWhiteSpace(account.UserName) ? "Administrator（默认）" : account.UserName.Trim();
            var password = string.IsNullOrEmpty(account.Password) ? "不设置密码（空密码）" : "已设置密码";
            return "新系统登录账户：" + user + "；" + password + "。";
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        await PeViewModel.RefreshAsync();
        await RefreshPreflightAsync();
    }

    private static string BuildImageSummary(WizardSession session)
    {
        var image = session.AcquiredImage;
        if (image is null)
        {
            return "系统镜像：尚未选择（请返回“选系统”）。";
        }

        var summary = "系统镜像：" + image.FileName + "（" + DisplayFormat.Bytes(image.SizeBytes) + "）";
        if (session.SelectedIndex is { } index)
        {
            summary += "；系统版本：索引 " + index.Index + " · " + index.Name;
        }
        else
        {
            summary += "；系统版本：尚未选择（请返回“选系统”）。";
        }

        return summary;
    }

    private static string BuildTargetSummary(WizardSession session)
    {
        var state = session.DeployTarget;
        if (!state.IsReady || state.DiskNumber is not int disk || state.WindowsPartitionNumber is not int partition)
        {
            return "安装位置：尚未选定（请返回“装到哪”）。";
        }

        var summary = "将清空：磁盘 " + disk + " · 分区 " + partition;
        if (!string.IsNullOrWhiteSpace(state.Summary))
        {
            summary += "（" + state.Summary + "）";
        }

        return summary + "，并写入新系统。";
    }

    private async Task RefreshPreflightAsync()
    {
        var services = ((App)Application.Current).Services;
        var checks = await services.PeDeploy.EvaluatePreflightAsync(PeViewModel.CarrierPath, PeViewModel.StagingDirectory)
            .ConfigureAwait(true);
        PreflightItems.Clear();
        foreach (var check in checks)
        {
            PreflightItems.Add(new PreflightCheckItemViewModel(check.Title, check.Message, check.Severity));
        }

        var pass = checks.Count(item => item.Severity == PreflightSeverity.Pass);
        var warn = checks.Count(item => item.Severity == PreflightSeverity.Warning);
        var fail = checks.Count(item => item.Severity == PreflightSeverity.Fail);
        PreflightSummary = "共 " + checks.Count + " 项：" + pass + " 项通过，" + warn + " 项注意，" + fail + " 项需处理。";
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreflightSummary)));
    }

    private async void OnRecheckClick(object sender, RoutedEventArgs e)
    {
        await RefreshPreflightAsync();
    }

    private async void OnCarrierLostFocus(object sender, RoutedEventArgs e)
    {
        await RefreshPreflightAsync();
    }

    private async void OnStartDeploymentClick(object sender, RoutedEventArgs e)
    {
        await RefreshPreflightAsync();
        await PeViewModel.StartDeploymentAsync();
        await RefreshPreflightAsync();
    }

    private async void OnSetBootClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get("PeDeploy.ConfirmSetBootTitle"),
            Content = _strings.Get("PeDeploy.ConfirmSetBootBody"),
            PrimaryButtonText = _strings.Get("PeDeploy.ConfirmSetBootPrimary"),
            CloseButtonText = _strings.Get("PeDeploy.ConfirmCancel"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await PeViewModel.ConfirmRegisterAsync();
            await RefreshPreflightAsync();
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
            await RefreshPreflightAsync();
        }
    }

    private async void OnReportClick(object sender, RoutedEventArgs e)
    {
        await ShowReportAsync(PeViewModel.ReportText);
    }

    private async Task ShowReportAsync(string text)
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
                    Text = string.IsNullOrWhiteSpace(text) ? _strings.Get("PeDeploy.None") : text,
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
        await PeViewModel.RefreshAsync();
        await RefreshPreflightAsync();
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        Frame?.Navigate(typeof(NoviceAccountPage));
    }
}
