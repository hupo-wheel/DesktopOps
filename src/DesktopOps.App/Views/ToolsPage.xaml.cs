using System.Globalization;
using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using DesktopOps.Core.Tools;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>小工具页：读取 manifests/tools 清单与状态、展示内置 Python 状态并执行选中的小工具。</summary>
public sealed partial class ToolsPage : Page
{
    private const string FontChangerKind = "font-changer";
    private bool _loaded;
    private readonly StringResources _strings;
    private readonly IUrlLauncher _launcher;

    public ToolsPage()
    {
        var services = ((App)Application.Current).Services;
        _strings = services.Strings;
        _launcher = services.UrlLauncher;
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

    private async void OnPreviewToolClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsBusy || sender is not FrameworkElement { DataContext: ToolItemViewModel item })
        {
            return;
        }

        await ViewModel.ExecuteAsync(item, dryRun: true);
    }

    private async void OnRunToolClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsBusy || sender is not FrameworkElement { DataContext: ToolItemViewModel item })
        {
            return;
        }

        if (string.Equals(item.Kind, FontChangerKind, StringComparison.Ordinal))
        {
            await RunFontChangerAsync(item);
            return;
        }

        if (item.Model.RequiresConfirmation)
        {
            var body = string.Equals(item.Kind, "download-install", StringComparison.Ordinal)
                ? _strings.Get("Tools.InstallPromptMessage")
                    + "\n\n"
                    + ViewModel.BuildConfirmationText(item)
                : ViewModel.BuildConfirmationText(item);
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = string.Equals(item.Kind, "download-install", StringComparison.Ordinal)
                    ? _strings.Get("Tools.InstallPromptTitle")
                    : _strings.Get("Tools.ConfirmTitle"),
                Content = new ScrollViewer
                {
                    MaxHeight = 360,
                    Content = new TextBlock
                    {
                        Text = body,
                        TextWrapping = TextWrapping.Wrap
                    }
                },
                PrimaryButtonText = string.Equals(item.Kind, "download-install", StringComparison.Ordinal)
                    ? _strings.Get("Tools.InstallPromptPrimary")
                    : _strings.Get("Tools.ConfirmPrimary"),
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

    private async Task RunFontChangerAsync(ToolItemViewModel item)
    {
        var faceBox = new TextBox
        {
            Header = _strings.Get("Tools.FontFaceLabel"),
            Text = "Microsoft YaHei UI",
            PlaceholderText = "Microsoft YaHei UI"
        };
        var sizeBox = new NumberBox
        {
            Header = _strings.Get("Tools.FontSizeLabel"),
            Value = 9,
            Minimum = 5,
            Maximum = 72,
            SmallChange = 1,
            LargeChange = 2,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };
        var boldBox = new CheckBox
        {
            Content = _strings.Get("Tools.FontBoldLabel"),
            IsChecked = false
        };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(faceBox);
        panel.Children.Add(sizeBox);
        panel.Children.Add(boldBox);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get("Tools.FontDialogTitle"),
            Content = new ScrollViewer { MaxHeight = 420, Content = panel },
            PrimaryButtonText = _strings.Get("Tools.FontApplyPrimary"),
            SecondaryButtonText = _strings.Get("Tools.FontRestoreSecondary"),
            CloseButtonText = _strings.Get("Tools.ConfirmClose"),
            DefaultButton = ContentDialogButton.Primary
        };
        var choice = await dialog.ShowAsync();
        if (choice == ContentDialogResult.None)
        {
            return;
        }

        if (choice == ContentDialogResult.Secondary)
        {
            await ViewModel.ExecuteAsync(
                item,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["action"] = "restore" });
            return;
        }

        var size = sizeBox.Value;
        if (double.IsNaN(size) || size < 5 || size > 72)
        {
            item.ResultText = _strings.Get("Tools.ResultFailurePrefix") + _strings.Get("Tools.FontSizeInvalid");
            return;
        }

        await ViewModel.ExecuteAsync(
            item,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["action"] = "apply",
                ["face"] = string.IsNullOrWhiteSpace(faceBox.Text) ? "Microsoft YaHei UI" : faceBox.Text.Trim(),
                ["size"] = size.ToString("0.##", CultureInfo.InvariantCulture),
                ["bold"] = (boldBox.IsChecked == true) ? "true" : "false"
            });
    }

    private async void OnOpenHomepageClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ToolItemViewModel item } || !item.HasHomepage)
        {
            return;
        }

        if (!Uri.TryCreate(item.HomepageUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            item.ResultText = _strings.Get("Tools.ResultFailurePrefix") + _strings.Get("Tools.HomepageInvalid");
            return;
        }

        var opened = await _launcher.OpenAsync(uri);
        if (!opened)
        {
            item.ResultText = _strings.Get("Tools.ResultFailurePrefix") + _strings.Format("Tools.HomepageOpenFailedFormat", item.HomepageUrl);
        }
    }
}
