using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace DesktopOps.App.Views;

/// <summary>系统清理页：只读扫描、分组勾选、确认后执行并展示逐项结果。</summary>
public sealed partial class SystemCleanupPage : Page
{
    private bool _loaded;
    private readonly StringResources _strings;

    public SystemCleanupPage()
    {
        var services = ((App)Application.Current).Services;
        _strings = services.Strings;
        ViewModel = new SystemCleanupViewModel(services.SystemCleanup, services.Strings);
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public SystemCleanupViewModel ViewModel { get; }

    private void OnUnloaded(object sender, RoutedEventArgs e) => ViewModel.Dispose();

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await ViewModel.LoadAsync();
    }

    private async void OnRescanClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsBusy)
        {
            return;
        }

        await ViewModel.ScanAsync();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => ViewModel.Cancel();

    private async void OnCleanClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsBusy)
        {
            return;
        }

        if (ViewModel.SelectedItems.Count == 0)
        {
            await ShowMessageAsync(
                _strings.Get("Cleanup.NoSelectionTitle"),
                _strings.Get("Cleanup.NoSelectionMessage"));
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get("Cleanup.ConfirmTitle"),
            Content = new ScrollViewer
            {
                MaxHeight = 360,
                Content = new TextBlock
                {
                    Text = ViewModel.BuildConfirmationText(),
                    TextWrapping = TextWrapping.Wrap
                }
            },
            PrimaryButtonText = _strings.Get("Cleanup.ConfirmPrimary"),
            CloseButtonText = _strings.Get("Cleanup.ConfirmClose"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        await ViewModel.ExecuteSelectedAsync();
    }

    private void OnGroupHeaderTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is Grid { DataContext: CleanupGroupViewModel group })
        {
            group.IsExpanded = !group.IsExpanded;
        }
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = _strings.Get("Cleanup.DialogClose")
        };
        await dialog.ShowAsync();
    }
}
