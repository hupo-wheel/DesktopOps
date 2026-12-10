using DesktopOps.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace DesktopOps.App.Views;

/// <summary>部署向导容器：按 9 个步骤导航，并显示模式切换与步骤条。</summary>
public sealed partial class WizardPage : Page
{
    private static readonly Type[] StepPages =
    [
        typeof(ImageSourceStepPage),
        typeof(ImageSelectionStepPage),
        typeof(DeployTargetStepPage),
        typeof(AccountStepPage),
        typeof(DeviceNameStepPage),
        typeof(DomainJoinStepPage),
        typeof(NetworkConfigStepPage),
        typeof(OptimizationStepPage),
        typeof(ReviewExportPage)
    ];

    private bool _initializing;

    /// <summary>初始化向导并进入第 1 步。</summary>
    public WizardPage()
    {
        InitializeComponent();
        var services = ((App)Application.Current).Services;
        var mode = services.Settings.WizardMode;
        _initializing = true;
        ModeButtons.SelectedIndex = mode == WizardMode.Expert ? 1 : 0;
        ModeTip.Text = services.Strings.Get(mode == WizardMode.Expert ? "Mode.ExpertTip" : "Mode.NoviceTip");
        _initializing = false;

        WizardFrame.Navigated += OnFrameNavigated;
        WizardFrame.Navigate(typeof(ImageSourceStepPage));
    }

    private void OnModeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || ModeButtons.SelectedIndex < 0)
        {
            return;
        }

        var services = ((App)Application.Current).Services;
        var mode = ModeButtons.SelectedIndex == 1 ? WizardMode.Expert : WizardMode.Novice;
        ModeTip.Text = services.Strings.Get(mode == WizardMode.Expert ? "Mode.ExpertTip" : "Mode.NoviceTip");
        if (services.Settings.WizardMode == mode)
        {
            return;
        }

        services.Settings.WizardMode = mode;
        var current = WizardFrame.Content?.GetType();
        if (current == typeof(DomainJoinStepPage) || current == typeof(NetworkConfigStepPage))
        {
            WizardFrame.Navigate(current);
        }
    }

    private void OnFrameNavigated(object sender, NavigationEventArgs e)
    {
        var index = Array.IndexOf(StepPages, e.SourcePageType);
        if (index < 0)
        {
            return;
        }

        Border[] dots = [StepDot1, StepDot2, StepDot3, StepDot4, StepDot5, StepDot6, StepDot7, StepDot8, StepDot9];
        TextBlock[] labels = [StepLabel1, StepLabel2, StepLabel3, StepLabel4, StepLabel5, StepLabel6, StepLabel7, StepLabel8, StepLabel9];
        for (var i = 0; i < dots.Length; i++)
        {
            var opacity = i == index ? 1.0 : 0.35;
            dots[i].Opacity = opacity;
            labels[i].Opacity = opacity;
        }
    }
}
