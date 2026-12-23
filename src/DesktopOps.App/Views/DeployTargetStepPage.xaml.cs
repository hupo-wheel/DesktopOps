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
            services.Logger,
            services.VirtualMachine,
            services.StorageControllers);
        InitializeComponent();
        var novice = services.Settings.WizardMode == WizardMode.Novice;
        StepTitle.Text = novice ? "第 2 步：装到哪（目标与分区）" : "第 2 步：安装位置（目标与分区）";
        NextButton.Content = novice ? "下一步：用户名设置" : "下一步：账户与设备名";
        _initializingMode = true;
        ModeButtons.SelectedIndex = services.Wizard.DeployTarget.ManualMode ? 1 : 0;
        _initializingMode = false;
        Loaded += OnLoaded;
    }

    /// <summary>第 3 步显示模型。</summary>
    public DeployTargetStepViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        await ViewModel.AutoProbeOnEnterAsync();
    }

    private void OnModeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializingMode || ModeButtons.SelectedIndex < 0)
        {
            return;
        }

        ViewModel.IsManualMode = ModeButtons.SelectedIndex == 1;
        if (!ViewModel.IsManualMode)
        {
            _ = ViewModel.AutoProbeOnEnterAsync();
        }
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

        // 新手模式：目标分区后进入“用户名设置”；专家模式进入账户步骤。
        var novice = ((App)Application.Current).Services.Settings.WizardMode == WizardMode.Novice;
        Frame?.Navigate(novice ? typeof(NoviceAccountPage) : typeof(AccountStepPage));
    }
}
