using DesktopOps.App.ViewModels;
using DesktopOps.Core.Settings;
using DesktopOps.Infrastructure.Deployment;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>向导第 3 步：本机只读探测与目标/分区选择。</summary>
public sealed partial class DeployTargetStepPage : Page
{
    private bool _initializingMode;

    /// <summary>初始化第 3 步页面。</summary>
    public DeployTargetStepPage()
    {
        var services = ((App)Application.Current).Services;
        ViewModel = new DeployTargetStepViewModel(
            services.Wizard,
            new LocalDiskProbe(services.ProcessRunner),
            services.Logger);
        InitializeComponent();
        _initializingMode = true;
        ModeButtons.SelectedIndex = services.Wizard.DeployTarget.ManualMode ? 1 : 0;
        _initializingMode = false;
    }

    /// <summary>第 3 步显示模型。</summary>
    public DeployTargetStepViewModel ViewModel { get; }

    private void OnModeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializingMode || ModeButtons.SelectedIndex < 0)
        {
            return;
        }

        ViewModel.IsManualMode = ModeButtons.SelectedIndex == 1;
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (Frame?.CanGoBack == true)
        {
            Frame.GoBack();
        }
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanGoNext)
        {
            return;
        }

        // 新手模式：目标分区后直接进入“确认执行”，跳过账户/设备名/域/网络/优化。
        var novice = ((App)Application.Current).Services.Settings.WizardMode == WizardMode.Novice;
        Frame?.Navigate(novice ? typeof(ReviewExportPage) : typeof(AccountStepPage));
    }
}
