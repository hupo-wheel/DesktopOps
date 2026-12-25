using System.Globalization;
using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Tools.FontChanger;
using DesktopOps.Infrastructure.Tools.ProfileRelocation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>小工具页：读取 manifests/tools 清单与状态、执行选中的小工具。</summary>
public sealed partial class ToolsPage : Page
{
    private const string FontChangerKind = "font-changer";
    private const string ProfileRelocationKind = "profile-relocation";
    private bool _loaded;
    private readonly StringResources _strings;
    private readonly IUrlLauncher _launcher;
    private readonly ProfileRelocationService _profileRelocation;

    public ToolsPage()
    {
        var services = ((App)Application.Current).Services;
        _strings = services.Strings;
        _launcher = services.UrlLauncher;
        _profileRelocation = services.ProfileRelocation;
        ViewModel = new ToolsViewModel(services.Tools, services.Strings);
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

        if (string.Equals(item.Kind, ProfileRelocationKind, StringComparison.Ordinal))
        {
            await RunProfileRelocationAsync(item);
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
        var fonts = LoadInstalledFonts();
        var preferredFont = fonts.Contains("Microsoft YaHei UI", StringComparer.OrdinalIgnoreCase)
            ? "Microsoft YaHei UI"
            : fonts.FirstOrDefault();
        var faceBox = new ComboBox
        {
            Header = _strings.Get("Tools.FontFaceLabel"),
            ItemsSource = fonts,
            SelectedItem = preferredFont,
            PlaceholderText = _strings.Get("Tools.FontFacePlaceholder"),
            MaxDropDownHeight = 360,
            HorizontalAlignment = HorizontalAlignment.Stretch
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

        if (faceBox.SelectedItem is not string selectedFace || string.IsNullOrWhiteSpace(selectedFace))
        {
            item.ResultText = _strings.Get("Tools.ResultFailurePrefix") + _strings.Get("Tools.FontFaceRequired");
            return;
        }

        await ViewModel.ExecuteAsync(
            item,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["action"] = "apply",
                ["face"] = selectedFace.Trim(),
                ["size"] = size.ToString("0.##", CultureInfo.InvariantCulture),
                ["bold"] = (boldBox.IsChecked == true) ? "true" : "false"
            });
    }

    private static List<string> LoadInstalledFonts()
    {
        try
        {
            var fonts = SystemFontCatalog.GetInstalledFontFamilies();
            if (fonts.Count > 0)
            {
                return [.. fonts];
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // 字体枚举失败时退回常用字体，避免对话框无法选择。
        }

        return ["Microsoft YaHei UI", "Microsoft YaHei", "SimSun", "Segoe UI"];
    }

    private async Task RunProfileRelocationAsync(ToolItemViewModel item)
    {
        var inspection = _profileRelocation.Inspect();
        var infoBlock = new TextBlock
        {
            Text = _strings.Format(
                "Tools.ProfileCurrentFormat",
                inspection.UserName,
                inspection.ProfilePath,
                inspection.BackupMessage),
            TextWrapping = TextWrapping.Wrap
        };

        var modeSelector = new RadioButtons
        {
            Header = _strings.Get("Tools.ProfileModeLabel"),
            SelectedIndex = 0
        };
        modeSelector.Items.Add(_strings.Get("Tools.ProfileModeKnownFolders"));
        modeSelector.Items.Add(_strings.Get("Tools.ProfileModeFullProfile"));
        modeSelector.Items.Add(_strings.Get("Tools.ProfileModeRestore"));

        var detailBlock = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8
        };
        var knownList = string.Join("\n", inspection.KnownFolders.Select(folder => $"  {folder.DisplayName}：{folder.CurrentPath}"));
        var targetBox = new TextBox
        {
            Header = _strings.Get("Tools.ProfileTargetLabel"),
            PlaceholderText = _strings.Get("Tools.ProfileTargetPlaceholder"),
            Text = BuildDefaultProfileTarget(inspection.UserName)
        };
        var profileBox = new ComboBox
        {
            Header = _strings.Get("Tools.ProfileSelectLabel"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = _strings.Get("Tools.ProfileNoOtherProfiles")
        };
        foreach (var profile in inspection.Profiles.Where(profile => !profile.IsCurrentUser))
        {
            profileBox.Items.Add(new ComboBoxItem
            {
                Content = $"{profile.AccountName}（{profile.ImagePath}）",
                Tag = profile
            });
        }

        if (profileBox.Items.Count > 0)
        {
            profileBox.SelectedIndex = 0;
        }

        var removeSourceBox = new CheckBox
        {
            Content = _strings.Get("Tools.ProfileRemoveSourceLabel"),
            IsChecked = false
        };

        void UpdateState()
        {
            var selected = modeSelector.SelectedIndex;
            detailBlock.Text = selected switch
            {
                0 => _strings.Format("Tools.ProfileKnownFoldersDetailFormat", knownList),
                1 => _strings.Get("Tools.ProfileFullDetail"),
                _ => _strings.Get("Tools.ProfileRestoreDetail")
            };
            targetBox.Visibility = selected == 2 ? Visibility.Collapsed : Visibility.Visible;
            profileBox.Visibility = selected == 1 ? Visibility.Visible : Visibility.Collapsed;
            removeSourceBox.Visibility = selected == 2 ? Visibility.Collapsed : Visibility.Visible;
        }

        modeSelector.SelectionChanged += (_, _) => UpdateState();
        UpdateState();

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(infoBlock);
        panel.Children.Add(modeSelector);
        panel.Children.Add(detailBlock);
        panel.Children.Add(targetBox);
        panel.Children.Add(profileBox);
        panel.Children.Add(removeSourceBox);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get("Tools.ProfileDialogTitle"),
            Content = new ScrollViewer { MaxHeight = 460, Content = panel },
            PrimaryButtonText = _strings.Get("Tools.ProfilePrimary"),
            SecondaryButtonText = _strings.Get("Tools.ProfilePreviewSecondary"),
            CloseButtonText = _strings.Get("Tools.ConfirmClose"),
            DefaultButton = ContentDialogButton.Close
        };
        var choice = await dialog.ShowAsync();
        if (choice == ContentDialogResult.None)
        {
            return;
        }

        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var mode = modeSelector.SelectedIndex;
        if (mode == 0)
        {
            parameters["action"] = "known-folders";
            parameters["target"] = targetBox.Text.Trim();
            parameters["removeSource"] = removeSourceBox.IsChecked == true ? "true" : "false";
        }
        else if (mode == 1)
        {
            parameters["action"] = "full-profile";
            parameters["target"] = targetBox.Text.Trim();
            if (profileBox.SelectedItem is ComboBoxItem { Tag: ProfileInfo profile })
            {
                parameters["sid"] = profile.Sid;
            }

            parameters["removeSource"] = removeSourceBox.IsChecked == true ? "true" : "false";
        }
        else
        {
            parameters["action"] = "restore";
        }

        await ViewModel.ExecuteAsync(item, parameters, dryRun: choice == ContentDialogResult.Secondary);
    }

    private static string BuildDefaultProfileTarget(string userName)
    {
        try
        {
            var systemRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? string.Empty;
            var drive = DriveInfo.GetDrives().FirstOrDefault(candidate =>
                candidate.DriveType == DriveType.Fixed
                && candidate.IsReady
                && !string.Equals(candidate.Name, systemRoot, StringComparison.OrdinalIgnoreCase));
            return drive is null ? string.Empty : Path.Combine(drive.RootDirectory.FullName, "Users", userName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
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
