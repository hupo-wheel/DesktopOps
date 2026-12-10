using DesktopOps.Core.Settings;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.UI;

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

    private void OnStepChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }
            || !int.TryParse(tag, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var step)
            || step < 1
            || step > StepPages.Length)
        {
            return;
        }

        var target = StepPages[step - 1];
        if (WizardFrame.Content?.GetType() != target)
        {
            WizardFrame.Navigate(target);
        }
    }

    private void OnFrameNavigated(object sender, NavigationEventArgs e)
    {
        var index = Array.IndexOf(StepPages, e.SourcePageType);
        if (index < 0)
        {
            return;
        }

        Button[] chips =
        [
            StepChip1, StepChip2, StepChip3, StepChip4, StepChip5,
            StepChip6, StepChip7, StepChip8, StepChip9
        ];
        var selectedBrush = SwitcherProbe.Background is Brush probe
            ? probe
            : new SolidColorBrush(ActualTheme == ElementTheme.Dark
                ? Color.FromArgb(0xFF, 0x45, 0x45, 0x45)
                : Colors.White);
        var transparentBrush = new SolidColorBrush(Colors.Transparent);
        for (var i = 0; i < chips.Length; i++)
        {
            var isSelected = i == index;
            chips[i].Background = isSelected ? selectedBrush : transparentBrush;
            chips[i].FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
