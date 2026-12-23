using System.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace DesktopOps.App.Views;

/// <summary>第 8 步：系统优化（首登执行）。五个阶段卡片 + 吸底汇总。</summary>
public sealed partial class OptimizationStepPage : Page
{
    private readonly WizardSession _session;
    private readonly StringResources _strings;
    private bool _syncingMode;

    /// <summary>创建页面；优先复用向导会话中缓存的显示模型。</summary>
    public OptimizationStepPage()
    {
        var services = ((App)Application.Current).Services;
        _session = services.Wizard;
        _strings = services.Strings;
        if (_session.OptimizationStepViewModel is { } cached
            && cached.MatchesCurrentImage(_session))
        {
            ViewModel = cached;
        }
        else
        {
            ViewModel = new Step8SystemOptimizeViewModel(
                _session,
                services.Settings.WizardMode,
                services.AppxProbe);
            _session.OptimizationStepViewModel = ViewModel;
        }

        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>第 8 步显示模型（向导会话级缓存，导航往返不丢折叠与勾选状态）。</summary>
    public Step8SystemOptimizeViewModel ViewModel { get; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _syncingMode = true;
        ModeButtons.SelectedIndex = ViewModel.IsExpertMode ? 1 : 0;
        _syncingMode = false;
        _ = ViewModel.EnsureAppxProbedAsync();
    }

    private void OnRetryAppxProbeClick(object sender, RoutedEventArgs e)
        => _ = ViewModel.RetryAppxProbeAsync();

    private void OnUnloaded(object sender, RoutedEventArgs e)
        => ViewModel.PropertyChanged -= OnViewModelPropertyChanged;

    private void OnModeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingMode || ModeButtons.SelectedIndex < 0)
        {
            return;
        }

        ViewModel.IsExpertMode = ModeButtons.SelectedIndex == 1;
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        => ViewModel.SearchText = sender.Text;

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Step8SystemOptimizeViewModel.SearchText))
        {
            if (!string.Equals(SearchBox.Text, ViewModel.SearchText, StringComparison.Ordinal))
            {
                SearchBox.Text = ViewModel.SearchText;
            }
        }
        else if (e.PropertyName == nameof(Step8SystemOptimizeViewModel.SummaryText))
        {
            AnimateSummary();
        }
    }

    private void AnimateSummary()
    {
        if (SummaryTextBlock is null)
        {
            return;
        }

        var animation = new DoubleAnimation
        {
            From = 0.3d,
            To = 1d,
            Duration = new Duration(TimeSpan.FromMilliseconds(150)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, SummaryTextBlock);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }

    private async void OnResetClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get("Optimize.Reset.Title"),
            Content = _strings.Get("Optimize.Reset.Content"),
            PrimaryButtonText = _strings.Get("Optimize.Reset.Primary"),
            CloseButtonText = _strings.Get("Optimize.Reset.Close"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.ResetToDefaults();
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
        if (ViewModel.CanGoNext)
        {
            Frame?.Navigate(typeof(ReviewExportPage));
        }
    }
}
