using DesktopOps.App.Services;
using DesktopOps.Core.Settings;
using DesktopOps.Infrastructure.Deployment;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace DesktopOps.App.Views;

/// <summary>部署向导容器：新手模式为五步（选系统 / 装到哪 / 用户名设置 / 软件安装 / 确认开始）+ 高级设置折叠；专家模式为六步。</summary>
public sealed partial class WizardPage : Page
{
    // 专家模式六个步骤，每个步骤由一至两页组成（同一 chip 下顺序推进）。
    private static readonly Type[][] StepGroups =
    [
        [typeof(ImageSourceStepPage), typeof(ImageSelectionStepPage)],
        [typeof(DeployTargetStepPage)],
        [typeof(AccountStepPage)],
        [typeof(DomainJoinStepPage), typeof(NetworkConfigStepPage)],
        [typeof(OptimizationStepPage), typeof(PostInstallSoftwareStepPage)],
        [typeof(ConfirmStepPage)]
    ];

    private bool _initializing;
    private bool _slideForward = true;
    private const double WizardSlideDistance = 12;

    /// <summary>初始化向导：恢复上次草稿并按当前模式进入对应步骤。</summary>
    public WizardPage()
    {
        InitializeComponent();
        var services = ((App)Application.Current).Services;
        var draft = services.DeploymentDrafts.TryLoad(DeploymentDraft.DefaultJobId, out _);
        if (draft is not null)
        {
            WizardDraftBinder.Apply(draft, services.Wizard);
        }

        var mode = services.Settings.WizardMode;
        var openImageSource = services.ConsumeImageSourceStep();
        _initializing = true;
        ModeButtons.SelectedIndex = mode == WizardMode.Expert ? 1 : 0;
        ModeTip.Text = services.Strings.Get(mode == WizardMode.Expert ? "Mode.ExpertTip" : "Mode.NoviceTip");
        _initializing = false;
        UpdateChipVisibility(mode);

        WizardFrame.Navigated += OnFrameNavigated;
        NavigateWizard(openImageSource ? typeof(ImageSourceStepPage) : GetEntryPage(mode, services.Wizard));
    }

    private static Type GetEntryPage(WizardMode mode, WizardSession session)
    {
        if (mode == WizardMode.Expert)
        {
            return typeof(ImageSourceStepPage);
        }

        if (session.AcquiredImage is null)
        {
            return typeof(ImageSourceStepPage);
        }

        if (session.SelectedIndex is null)
        {
            return typeof(ImageSelectionStepPage);
        }

        if (!session.DeployTarget.IsReady)
        {
            return typeof(DeployTargetStepPage);
        }

        return session.SoftwareSelection is null
            ? typeof(NoviceAccountPage)
            : typeof(PostInstallSoftwareStepPage);
    }

    private static bool IsNoviceFlowPage(Type page)
        => page == typeof(ImageSourceStepPage)
            || page == typeof(ImageSelectionStepPage)
            || page == typeof(DeployTargetStepPage)
            || page == typeof(NoviceAccountPage)
            || page == typeof(PostInstallSoftwareStepPage)
            || page == typeof(ConfirmStepPage);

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
        if (mode == WizardMode.Novice)
        {
            // 专家页切回新手：若当前不在五步流程内（如账户/审阅页），回到新手入口。
            if (current is null || !IsNoviceFlowPage(current))
            {
                NavigateWizard(GetEntryPage(mode, services.Wizard));
                return;
            }
        }
        else if (current is null || current == typeof(NoviceAccountPage))
        {
            NavigateWizard(typeof(ImageSourceStepPage));
            return;
        }
        else if (current == typeof(DomainJoinStepPage) || current == typeof(NetworkConfigStepPage))
        {
            NavigateWizard(current);
            return;
        }

        ApplyHighlightFor(mode, current);
    }

    /// <summary>按向导模式切换步骤条：新手五步 + 高级设置；专家六步全显。</summary>
    /// <param name="mode">向导模式。</param>
    private void UpdateChipVisibility(WizardMode mode)
    {
        var novice = mode == WizardMode.Novice;
        Button[] expertChips =
        [
            StepChip1, StepChip2, StepChip3, StepChip4, StepChip5, StepChip6
        ];
        foreach (var chip in expertChips)
        {
            chip.Visibility = novice ? Visibility.Collapsed : Visibility.Visible;
        }

        NoviceChip1.Visibility = novice ? Visibility.Visible : Visibility.Collapsed;
        NoviceChip2.Visibility = novice ? Visibility.Visible : Visibility.Collapsed;
        NoviceChip3.Visibility = novice ? Visibility.Visible : Visibility.Collapsed;
        NoviceChip4.Visibility = novice ? Visibility.Visible : Visibility.Collapsed;
        NoviceChip5.Visibility = novice ? Visibility.Visible : Visibility.Collapsed;
        AdvancedChip.Visibility = novice ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>展开“高级设置”菜单，提供到被折叠步骤的跳转。</summary>
    private void OnAdvancedClick(object sender, RoutedEventArgs e)
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(CreateAdvancedNavItem("系统镜像（来源 / 版本）", typeof(ImageSourceStepPage)));
        flyout.Items.Add(CreateAdvancedNavItem("安装位置", typeof(DeployTargetStepPage)));
        flyout.Items.Add(CreateAdvancedNavItem("账户与设备名", typeof(AccountStepPage)));
        flyout.Items.Add(CreateAdvancedNavItem("加入公司域", typeof(DomainJoinStepPage)));
        flyout.Items.Add(CreateAdvancedNavItem("网络配置", typeof(NetworkConfigStepPage)));
        flyout.Items.Add(CreateAdvancedNavItem("系统优化", typeof(OptimizationStepPage)));
        flyout.Items.Add(CreateAdvancedNavItem("重装后软件", typeof(PostInstallSoftwareStepPage)));
        flyout.Items.Add(CreateAdvancedNavItem("确认与生成（导出配置包）", typeof(ConfirmStepPage)));
        flyout.ShowAt((FrameworkElement)sender);
    }

    private MenuFlyoutItem CreateAdvancedNavItem(string text, Type pageType)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += (_, _) => NavigateWizard(pageType);
        return item;
    }

    private void OnStepChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }
            || !int.TryParse(tag, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var step)
            || step < 1
            || step > StepGroups.Length)
        {
            return;
        }

        var group = StepGroups[step - 1];
        var current = WizardFrame.Content?.GetType();
        if (current is not null && Array.IndexOf(group, current) >= 0)
        {
            return;
        }

        // 已获取镜像后仍允许回到来源页更换镜像（ISO / WIM / 下载源），索引页只做版本选择。
        NavigateWizard(group[0]);
    }

    private void OnNoviceChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag })
        {
            return;
        }

        var services = ((App)Application.Current).Services;
        Type? target = tag switch
        {
            "1" => typeof(ImageSourceStepPage),
            "2" => typeof(DeployTargetStepPage),
            "3" => typeof(NoviceAccountPage),
            "4" => typeof(PostInstallSoftwareStepPage),
            "5" => typeof(ConfirmStepPage),
            _ => null
        };
        if (target is not null && WizardFrame.Content?.GetType() != target)
        {
            NavigateWizard(target);
        }
    }

    private void OnFrameNavigated(object sender, NavigationEventArgs e)
    {
        var services = ((App)Application.Current).Services;
        PersistDraft(services);
        ApplyHighlightFor(services.Settings.WizardMode, e.SourcePageType);
        PlayContentFade(_slideForward);
        _slideForward = true;
    }

    private void NavigateWizard(Type target)
    {
        _slideForward = GetStepRank(target) >= GetStepRank(WizardFrame.Content?.GetType());
        WizardFrame.Navigate(target);
    }

    private static int GetStepRank(Type? pageType) => pageType switch
    {
        _ when pageType == typeof(ImageSourceStepPage) => 10,
        _ when pageType == typeof(ImageSelectionStepPage) => 12,
        _ when pageType == typeof(DeployTargetStepPage) => 20,
        _ when pageType == typeof(AccountStepPage) || pageType == typeof(NoviceAccountPage) => 30,
        _ when pageType == typeof(DomainJoinStepPage) => 40,
        _ when pageType == typeof(NetworkConfigStepPage) => 50,
        _ when pageType == typeof(OptimizationStepPage) => 60,
        _ when pageType == typeof(PostInstallSoftwareStepPage) => 65,
        _ when pageType == typeof(ConfirmStepPage) => 70,
        _ => 0
    };

    private void PlayContentFade(bool forward)
    {
        if (WizardFrame.Content is not UIElement content)
        {
            return;
        }

        if (!MotionPreferences.AnimationsEnabled)
        {
            content.Opacity = 1;
            content.RenderTransform = null;
            return;
        }

        var offset = forward ? WizardSlideDistance : -WizardSlideDistance;
        var translate = new TranslateTransform { X = offset };
        content.RenderTransform = translate;
        content.Opacity = 0;
        var storyboard = new Storyboard();
        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(160)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fade, content);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var slide = new DoubleAnimation
        {
            From = offset,
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(160)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(slide, translate);
        Storyboard.SetTargetProperty(slide, "X");
        storyboard.Children.Add(fade);
        storyboard.Children.Add(slide);
        storyboard.Begin();
    }

    private void ApplyHighlightFor(WizardMode mode, Type? page)
    {
        var novice = mode == WizardMode.Novice;
        Button[] expertChips =
        [
            StepChip1, StepChip2, StepChip3, StepChip4, StepChip5, StepChip6
        ];
        Button[] noviceChips = [NoviceChip1, NoviceChip2, NoviceChip3, NoviceChip4, NoviceChip5];

        var expertHighlight = -1;
        if (!novice && page is not null)
        {
            expertHighlight = Array.FindIndex(StepGroups, group => Array.IndexOf(group, page) >= 0);
        }

        var noviceHighlight = -1;
        if (novice)
        {
            if (page == typeof(ImageSourceStepPage) || page == typeof(ImageSelectionStepPage))
            {
                noviceHighlight = 0;
            }
            else if (page == typeof(DeployTargetStepPage))
            {
                noviceHighlight = 1;
            }
            else if (page == typeof(NoviceAccountPage))
            {
                noviceHighlight = 2;
            }
            else if (page == typeof(PostInstallSoftwareStepPage))
            {
                noviceHighlight = 3;
            }
            else if (page == typeof(ConfirmStepPage))
            {
                noviceHighlight = 4;
            }
        }

        var selectedBrush = SwitcherProbe.Background is Brush probe
            ? probe
            : new SolidColorBrush(Colors.Transparent);
        var transparentBrush = new SolidColorBrush(Colors.Transparent);
        ApplyHighlight(expertChips, expertHighlight, selectedBrush, transparentBrush);
        ApplyHighlight(noviceChips, noviceHighlight, selectedBrush, transparentBrush);
    }

    private static void ApplyHighlight(Button[] chips, int highlightIndex, Brush selectedBrush, Brush transparentBrush)
    {
        var selectedForeground = Application.Current.Resources["Gnome.SwitcherSelectedForegroundBrush"] as Brush;
        var normalForeground = Application.Current.Resources["Gnome.SwitcherForegroundBrush"] as Brush;
        for (var i = 0; i < chips.Length; i++)
        {
            var isSelected = i == highlightIndex;
            chips[i].Background = isSelected ? selectedBrush : transparentBrush;
            chips[i].FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal;
            if (selectedForeground is not null)
            {
                chips[i].Foreground = isSelected ? selectedForeground : normalForeground ?? selectedForeground;
            }
        }
    }

    private static void PersistDraft(AppServices services)
    {
        try
        {
            var baseline = services.DeploymentDrafts.TryLoad(DeploymentDraft.DefaultJobId, out _)
                ?? DeploymentDraft.CreateDefault();
            var draft = WizardDraftBinder.Capture(services.Wizard, baseline);
            services.DeploymentDrafts.Save(draft);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }
}
