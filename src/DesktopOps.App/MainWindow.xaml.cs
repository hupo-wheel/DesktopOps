using System.Globalization;
using DesktopOps.App.Controls;
using DesktopOps.App.Services;
using DesktopOps.App.Views;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace DesktopOps.App;

/// <summary>
/// 应用主窗口：自绘标题栏（含最小化/最大化/关闭）+ 自适应侧边栏导航。
/// </summary>
public sealed partial class MainWindow : Window
{
    private const double CompactSidebarThreshold = 900;
    private const double ExpandedSidebarWidth = 230;
    private const double CompactSidebarWidth = 64;
    private const int OemCommaKey = 188;
    private const int OemQuestionKey = 191;
    private const double PageSlideDistance = 16;
    private static readonly string[] NavOrder = ["execution", "wizard", "deploycenter", "logs", "appearance"];

    private readonly Dictionary<string, Button> _navButtons = new();
    private readonly (Button Button, TextBlock Label)[] _navItems;
    private OverlappedPresenter? _presenter;
    private bool _narrowWindow;
    private bool _sidebarCollapsed;
    private bool _compactSidebar;
    private bool _slideForward = true;

    /// <summary>
    /// 初始化主窗口、启用自绘标题栏并进入执行页。
    /// </summary>
    public MainWindow()
    {
        InitializeComponent();
        Title = "DesktopOps Assistant";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);

        _navButtons["execution"] = NavExecution;
        _navButtons["wizard"] = NavWizard;
        _navButtons["deploycenter"] = NavDeployCenter;
        _navButtons["logs"] = NavLogs;
        _navButtons["appearance"] = NavAppearance;
        _navItems = new[]
        {
            (NavExecution, NavExecutionText),
            (NavWizard, NavWizardText),
            (NavDeployCenter, NavDeployCenterText),
            (NavLogs, NavLogsText),
            (NavAppearance, NavAppearanceText)
        };

        ConfigureWindow();
        RegisterShortcuts();
        RootGrid.SizeChanged += OnRootSizeChanged;
        ContentFrame.Navigated += OnFrameNavigated;
        ApplyThemeMode(((App)Application.Current).Services.Settings.Appearance.ThemeMode);
        ContentFrame.Navigate(typeof(ExecutionPage));
    }

    /// <summary>按外观设置切换根元素明暗模式。</summary>
    /// <param name="mode">主题模式。</param>
    public void ApplyThemeMode(DesktopOps.Core.Settings.AppThemeMode mode)
    {
        RootGrid.RequestedTheme = mode switch
        {
            DesktopOps.Core.Settings.AppThemeMode.Light => ElementTheme.Light,
            DesktopOps.Core.Settings.AppThemeMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
    }

    private void ConfigureWindow()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            _presenter = presenter;
            presenter.PreferredMinimumWidth = 900;
            presenter.PreferredMinimumHeight = 620;
        }

        AppWindow.Changed += OnAppWindowChanged;
        UpdateMaximizeVisual();
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPresenterChange)
        {
            UpdateMaximizeVisual();
        }
    }

    private void UpdateMaximizeVisual()
    {
        var maximized = _presenter?.State == OverlappedPresenterState.Maximized;
        MaximizeGlyph.Glyph = maximized ? "\uE923" : "\uE922";
        var caption = maximized ? "还原" : "最大化";
        ToolTipService.SetToolTip(MaximizeButton, caption);
        AutomationProperties.SetName(MaximizeButton, caption);
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => _presenter?.Minimize();

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        if (_presenter is null)
        {
            return;
        }

        if (_presenter.State == OverlappedPresenterState.Maximized)
        {
            _presenter.Restore();
        }
        else
        {
            _presenter.Maximize();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnSidebarToggleClick(object sender, RoutedEventArgs e) => ToggleSidebar();

    private void ToggleSidebar()
    {
        _sidebarCollapsed = !_sidebarCollapsed;
        UpdateSidebarMode();
    }

    private void RegisterShortcuts()
    {
        AddAccelerator(VirtualKey.Q, VirtualKeyModifiers.Control, _ => Close());
        AddAccelerator(VirtualKey.W, VirtualKeyModifiers.Control, _ => Close());
        AddAccelerator((VirtualKey)OemCommaKey, VirtualKeyModifiers.Control, _ => NavigateToTag("appearance"));
        AddAccelerator(VirtualKey.F9, VirtualKeyModifiers.None, _ => ToggleSidebar());
        AddAccelerator(VirtualKey.F10, VirtualKeyModifiers.None, _ => MainMenuFlyout.ShowAt(MainMenuButton));
        AddAccelerator(
            (VirtualKey)OemQuestionKey,
            VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
            args =>
            {
                _ = ShowShortcutsAsync();
            });
    }

    private void AddAccelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action<KeyboardAcceleratorInvokedEventArgs> action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            action(args);
            args.Handled = true;
        };
        RootGrid.KeyboardAccelerators.Add(accelerator);
    }

    private async Task ShowShortcutsAsync()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = Application.Current.Resources["Shortcut.DialogTitle"] as string,
            Content = new ShortcutsDialog(),
            CloseButtonText = Application.Current.Resources["Shortcut.Close"] as string
        };
        await dialog.ShowAsync();
    }

    private void OnShortcutsMenuClick(object sender, RoutedEventArgs e) => _ = ShowShortcutsAsync();

    private void OnAppearanceMenuClick(object sender, RoutedEventArgs e) => NavigateToTag("appearance");

    private async void OnAboutMenuClick(object sender, RoutedEventArgs e)
    {
        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "dev";
        var body = Application.Current.Resources["AppShell.About.Body"] as string ?? string.Empty;
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = Application.Current.Resources["AppShell.About.Title"] as string,
            Content = string.Format(CultureInfo.InvariantCulture, body, version),
            CloseButtonText = Application.Current.Resources["AppShell.About.Close"] as string
        };
        await dialog.ShowAsync();
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _narrowWindow = e.NewSize.Width < CompactSidebarThreshold;
        UpdateSidebarMode();
    }

    private void UpdateSidebarMode()
    {
        var compact = _narrowWindow || _sidebarCollapsed;
        if (_compactSidebar == compact)
        {
            return;
        }

        _compactSidebar = compact;
        SidebarColumn.Width = new GridLength(compact ? CompactSidebarWidth : ExpandedSidebarWidth);
        NavPanel.Margin = compact ? new Thickness(8, 12, 8, 12) : new Thickness(10, 12, 10, 12);
        foreach (var (button, label) in _navItems)
        {
            label.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            button.HorizontalContentAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            button.Padding = compact ? new Thickness(0, 6, 0, 6) : new Thickness(12, 6, 12, 6);
        }
    }

    private void OnFrameNavigated(object sender, NavigationEventArgs e)
    {
        UpdateNavSelection(e.SourcePageType);
        PlayContentFade(_slideForward);
        _slideForward = true;
    }

    private void PlayContentFade(bool forward)
    {
        if (ContentFrame.Content is not UIElement content)
        {
            return;
        }

        if (!MotionPreferences.AnimationsEnabled)
        {
            content.Opacity = 1;
            content.RenderTransform = null;
            return;
        }

        var offset = forward ? PageSlideDistance : -PageSlideDistance;
        var translate = new TranslateTransform { X = offset };
        content.RenderTransform = translate;
        content.Opacity = 0;
        var storyboard = new Storyboard();
        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(180)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fade, content);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var slide = new DoubleAnimation
        {
            From = offset,
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(180)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(slide, translate);
        Storyboard.SetTargetProperty(slide, "X");
        storyboard.Children.Add(fade);
        storyboard.Children.Add(slide);
        storyboard.Begin();
    }

    private void OnNavClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag })
        {
            NavigateToTag(tag);
        }
    }

    private void OnNavAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        var tag = sender.Key switch
        {
            VirtualKey.Number1 => "execution",
            VirtualKey.Number2 => "wizard",
            VirtualKey.Number3 => "deploycenter",
            VirtualKey.Number4 => "logs",
            VirtualKey.Number5 => "appearance",
            _ => null
        };

        args.Handled = true;
        if (tag is not null)
        {
            NavigateToTag(tag);
        }
    }

    private void NavigateToTag(string tag)
    {
        var pageType = tag switch
        {
            "execution" => typeof(ExecutionPage),
            "wizard" => typeof(WizardPage),
            "deploycenter" => typeof(DeployCenterPage),
            "logs" => typeof(LogsPage),
            "appearance" => typeof(AppearancePage),
            _ => null
        };

        if (pageType is not null && ContentFrame.CurrentSourcePageType != pageType)
        {
            var currentTag = CurrentNavTag(ContentFrame.CurrentSourcePageType);
            _slideForward = Array.IndexOf(NavOrder, tag) >= Array.IndexOf(NavOrder, currentTag);
            ContentFrame.Navigate(pageType);
        }
    }

    private static string? CurrentNavTag(Type? pageType) => pageType switch
    {
        _ when pageType == typeof(ExecutionPage) => "execution",
        _ when pageType == typeof(WizardPage) => "wizard",
        _ when pageType == typeof(DeployCenterPage) => "deploycenter",
        _ when pageType == typeof(LogsPage) => "logs",
        _ when pageType == typeof(AppearancePage) => "appearance",
        _ => null
    };

    private void UpdateNavSelection(Type pageType)
    {
        var selectedTag = pageType switch
        {
            _ when pageType == typeof(ExecutionPage) => "execution",
            _ when pageType == typeof(WizardPage) => "wizard",
            _ when pageType == typeof(DeployCenterPage) => "deploycenter",
            _ when pageType == typeof(LogsPage) => "logs",
            _ when pageType == typeof(AppearancePage) => "appearance",
            _ => null
        };

        var selectedBrush = SidebarSelectedProbe.Background is Brush probe
            ? probe
            : new SolidColorBrush(Colors.Transparent);
        var transparentBrush = new SolidColorBrush(Colors.Transparent);
        var selectedForeground = Application.Current.Resources["Gnome.SidebarItemSelectedForegroundBrush"] as Brush;
        var normalForeground = Application.Current.Resources["Gnome.SidebarItemForegroundBrush"] as Brush;

        foreach (var (tag, button) in _navButtons)
        {
            var selected = tag == selectedTag;
            button.Background = selected ? selectedBrush : transparentBrush;
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            if (selectedForeground is not null)
            {
                button.Foreground = selected ? selectedForeground : normalForeground ?? selectedForeground;
            }
        }
    }
}
