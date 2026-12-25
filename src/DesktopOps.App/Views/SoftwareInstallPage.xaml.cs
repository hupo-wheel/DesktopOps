using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace DesktopOps.App.Views;

/// <summary>软件安装页：清单勾选、dry-run 计划、确认后下载并安装。</summary>
public sealed partial class SoftwareInstallPage : Page
{
    private bool _loaded;
    private readonly StringResources _strings;

    public SoftwareInstallPage()
    {
        var services = ((App)Application.Current).Services;
        _strings = services.Strings;
        ViewModel = new SoftwareInstallViewModel(
            services.SoftwareCatalog,
            services.SoftwarePlanner,
            services.SoftwareInstall,
            services.SoftwareStatus,
            services.Strings);
        ViewModel.LocalFileRequested += OnLocalFileRequested;
        InitializeComponent();
        Loaded += OnLoaded;
    }

    public SoftwareInstallViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await ViewModel.LoadAsync();
    }

    private async void OnLocalFileRequested(SoftwareItemViewModel item)
    {
        var path = await PickLocalInstallerAsync(item.Name, item.ManualImport);
        if (string.IsNullOrWhiteSpace(path))
        {
            ViewModel.UnselectItem(item);
            return;
        }

        ViewModel.SetUserProvidedFile(item.Id, path);
    }

    private async Task<bool> EnsureLocalFilesAsync()
    {
        foreach (var item in ViewModel.Items.Where(item => item.IsSelected && item.RequiresLocalFile
            && string.IsNullOrWhiteSpace(item.LocalFilePath)).ToList())
        {
            var path = await PickLocalInstallerAsync(item.Name, item.ManualImport);
            if (string.IsNullOrWhiteSpace(path))
            {
                ViewModel.UnselectItem(item);
                return false;
            }

            ViewModel.SetUserProvidedFile(item.Id, path);
        }

        return true;
    }

    private async Task<string?> PickLocalInstallerAsync(string softwareName, bool includeImportFormats = false)
    {
        var window = ((App)Application.Current).MainWindow;
        if (window is null)
        {
            return null;
        }

        var picker = new FileOpenPicker(
            Win32Interop.GetWindowIdFromWindow(WindowNative.GetWindowHandle(window)))
        {
            SuggestedStartLocation = PickerLocationId.Downloads
        };
        picker.FileTypeFilter.Add(".exe");
        picker.FileTypeFilter.Add(".msi");
        if (includeImportFormats)
        {
            picker.FileTypeFilter.Add(".zip");
            picker.FileTypeFilter.Add(".img");
            picker.FileTypeFilter.Add(".vdi");
        }

        var result = await picker.PickSingleFileAsync();
        if (result is null)
        {
            return null;
        }

        ViewModel.StatusText = _strings.Format("Software.PickedLocalFileFormat", softwareName, result.Path);
        return result.Path;
    }

    private async void OnPlanClick(object sender, RoutedEventArgs e)
    {
        if (!await EnsureLocalFilesAsync())
        {
            return;
        }

        await ViewModel.PlanAsync();
    }

    private async void OnDownloadClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsBusy)
        {
            return;
        }

        if (!ViewModel.Items.Any(item => item.IsSelected))
        {
            await ShowMessageAsync(_strings.Get("Software.NoSelectionTitle"), _strings.Get("Software.NoSelectionMessage"));
            return;
        }

        if (!await EnsureLocalFilesAsync())
        {
            return;
        }

        await ViewModel.DownloadSelectedAsync();
    }

    private async void OnItemActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SoftwareItemViewModel item } || ViewModel.IsBusy || item.IsItemBusy)
        {
            return;
        }

        if (item.IsManualEntry)
        {
            if (!item.CanOpenManual)
            {
                return;
            }

            var opened = await Launcher.LaunchUriAsync(new Uri(item.ManualUrl));
            ViewModel.StatusText = opened
                ? _strings.Format("Software.ManualOpenedFormat", item.Name)
                : _strings.Format("Software.OpenUrlFailedFormat", item.ManualUrl);
            return;
        }

        if (item.NeedsDownload && string.IsNullOrWhiteSpace(item.DownloadedPath))
        {
            if (item.RequiresLocalFile && string.IsNullOrWhiteSpace(item.LocalFilePath))
            {
                var picked = await PickLocalInstallerAsync(item.Name, item.ManualImport);
                if (string.IsNullOrWhiteSpace(picked))
                {
                    return;
                }

                ViewModel.SetUserProvidedFile(item.Id, picked);
            }

            await ViewModel.DownloadItemAsync(item);
            if (!(item.IsInstalled && item.HasUpdate && !string.IsNullOrWhiteSpace(item.DownloadedPath)))
            {
                return;
            }
        }

        var detail = string.IsNullOrWhiteSpace(item.DownloadedPath) ? item.Source : item.DownloadedPath;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Format("Software.InstallConfirmTitleFormat", item.Name),
            Content = new TextBlock
            {
                Text = _strings.Format("Software.InstallConfirmBodyFormat", detail),
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = _strings.Get("Software.ConfirmPrimary"),
            CloseButtonText = _strings.Get("Software.ConfirmClose"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        var result = await ViewModel.InstallItemAsync(item);
        if (result is { Succeeded: true, Skipped: false }
            && result.Message.Contains(_strings.Get("Software.EnspLoopbackDetect"), StringComparison.Ordinal))
        {
            await ShowMessageAsync(_strings.Get("Software.EnspLoopbackTitle"), _strings.Get("Software.EnspLoopbackMessage"));
        }
    }

    private async void OnUninstallClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SoftwareItemViewModel item } || ViewModel.IsBusy || item.IsItemBusy)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Format("Software.UninstallConfirmTitleFormat", item.Name),
            Content = new TextBlock
            {
                Text = _strings.Get("Software.UninstallConfirmBody"),
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = _strings.Get("Software.UninstallButton"),
            CloseButtonText = _strings.Get("Software.ConfirmClose"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        await ViewModel.UninstallItemAsync(item);
    }

    private async void OnRefreshStatusClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsBusy)
        {
            return;
        }

        await ViewModel.RefreshStatusesAsync();
    }

    private async void OnUpdateAllClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsBusy)
        {
            return;
        }

        var targets = ViewModel.GetUpdateTargets();
        if (targets.Count == 0)
        {
            ViewModel.StatusText = _strings.Get("Software.NoUpdatesAvailable");
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Format("Software.UpdateAllConfirmTitleFormat", targets.Count),
            Content = new TextBlock
            {
                Text = ViewModel.BuildUpdateConfirmationSummary(),
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = _strings.Get("Software.UpdateAllConfirmPrimary"),
            CloseButtonText = _strings.Get("Software.ConfirmClose"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        await ViewModel.UpdateAllAsync();
    }

    private void OnGroupHeaderTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is Grid { DataContext: SoftwarePhaseGroupViewModel group })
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
            CloseButtonText = _strings.Get("Software.DialogClose")
        };
        await dialog.ShowAsync();
    }
}
