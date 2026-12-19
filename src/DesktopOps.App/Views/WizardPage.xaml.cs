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
        UpdateChipVisibility(mode);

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
        UpdateChipVisibility(mode);
        var current = WizardFrame.Content?.GetType();
        if (current == typeof(DomainJoinStepPage) || current == typeof(NetworkConfigStepPage))
        {
            WizardFrame.Navigate(current);
        }
    }

    /// <summary>按向导模式切换步骤条的显隐：新手模式精简为“镜像/目标/确认执行”三步。</summary>
    /// <param name="mode">向导模式。</param>
    private void UpdateChipVisibility(WizardMode mode)
    {
        var novice = mode == WizardMode.Novice;
        // 新手模式隐藏：选择映像(2)、账户(4)、设备名(5)、公司域(6)、网络(7)、系统优化(8)。
        StepChip2.Visibility = novice ? Visibility.Collapsed : Visibility.Visible;
        StepChip4.Visibility = novice ? Visibility.Collapsed : Visibility.Visible;
        StepChip5.Visibility = novice ? Visibility.Collapsed : Visibility.Visible;
        StepChip6.Visibility = novice ? Visibility.Collapsed : Visibility.Visible;
        StepChip7.Visibility = novice ? Visibility.Collapsed : Visibility.Visible;
        StepChip8.Visibility = novice ? Visibility.Collapsed : Visibility.Visible;
        // “高级设置”菜单仅新手模式可见（专家模式已平铺全部步骤）。
        AdvancedChip.Visibility = novice ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>展开“高级设置”菜单，提供到被折叠步骤的跳转。</summary>
    private void OnAdvancedClick(object sender, RoutedEventArgs e)
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(CreateAdvancedNavItem("账户", typeof(AccountStepPage)));
        flyout.Items.Add(CreateAdvancedNavItem("设备名", typeof(DeviceNameStepPage)));
        flyout.Items.Add(CreateAdvancedNavItem("公司域", typeof(DomainJoinStepPage)));
        flyout.Items.Add(CreateAdvancedNavItem("网络", typeof(NetworkConfigStepPage)));
        flyout.Items.Add(CreateAdvancedNavItem("系统优化", typeof(OptimizationStepPage)));
        flyout.ShowAt((FrameworkElement)sender);
    }

    private MenuFlyoutItem CreateAdvancedNavItem(string text, Type pageType)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += (_, _) => WizardFrame.Navigate(pageType);
        return item;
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

        // 新手模式：选择映像(索引 1) 合并进“镜像来源”(索引 0)，共用同一个 chip 高亮。
        var novice = ((App)Application.Current).Services.Settings.WizardMode == WizardMode.Novice;
        var highlightIndex = novice && index == 1 ? 0 : index;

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
            var isSelected = i == highlightIndex;
            chips[i].Background = isSelected ? selectedBrush : transparentBrush;
            chips[i].FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
