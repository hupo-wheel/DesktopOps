using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>小工具页：读取 manifests/tools 清单、展示内置 Python 状态并执行选中的小工具。</summary>
public sealed partial class ToolsPage : Page
{
    private bool _loaded;
    private readonly StringResources _strings;

    public ToolsPage()
    {
        var services = ((App)Application.Current).Services;
        _strings = services.Strings;
        ViewModel = new ToolsViewModel(services.Tools, services.Python, services.Strings);
        InitializeComponent();
        Loaded += OnLoaded;
    }

    public ToolsViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await ViewModel.LoadAsync();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsBusy)
        {
            return;
        }

        await ViewModel.LoadAsync();
    }

    private async void OnRunToolClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsBusy || sender is not FrameworkElement { DataContext: ToolItemViewModel item })
        {
            return;
        }

        if (item.Model.RequiresConfirmation)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = _strings.Get("Tools.ConfirmTitle"),
                Content = new ScrollViewer
                {
                    MaxHeight = 360,
                    Content = new TextBlock
                    {
                        Text = ViewModel.BuildConfirmationText(item),
                        TextWrapping = TextWrapping.Wrap
                    }
                },
                PrimaryButtonText = _strings.Get("Tools.ConfirmPrimary"),
                CloseButtonText = _strings.Get("Tools.ConfirmClose"),
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }
        }

        await ViewModel.ExecuteAsync(item);
    }
}
