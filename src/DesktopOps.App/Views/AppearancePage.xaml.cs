using DesktopOps.App.Services;
using DesktopOps.Core.Design.MaterialColor;
using DesktopOps.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DesktopOps.App.Views;

/// <summary>外观设置页：明暗模式、壁纸/系统/自定义取色、调色板与组件实时预览。</summary>
public sealed partial class AppearancePage : Page
{
    private static readonly uint[] PresetSeeds =
    [
        0xFF2F628C, 0xFF6750A4, 0xFF386A20, 0xFF7A5900,
        0xFFB3261E, 0xFF006A6A, 0xFF8E4585, 0xFF5F6368
    ];

    /// <summary>下拉框顺序对应的调色方案。</summary>
    private static readonly DynamicSchemeVariant[] SchemeOrder =
    [
        DynamicSchemeVariant.TonalSpot, DynamicSchemeVariant.Neutral, DynamicSchemeVariant.Vibrant,
        DynamicSchemeVariant.Expressive, DynamicSchemeVariant.Fidelity, DynamicSchemeVariant.Content,
        DynamicSchemeVariant.Rainbow, DynamicSchemeVariant.FruitSalad, DynamicSchemeVariant.Monochrome
    ];

    private AppServices? _services;
    private bool _ready;
    private bool _synchronizing;

    /// <summary>初始化外观设置页。</summary>
    public AppearancePage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => RefreshPalette();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_ready)
        {
            return;
        }

        _services = ((App)Application.Current).Services;
        BuildPresetSwatches();
        _synchronizing = true;
        var appearance = _services.Settings.Appearance;
        ThemeModeButtons.SelectedIndex = (int)appearance.ThemeMode;
        PaletteButtons.SelectedIndex = (int)appearance.PaletteSource;
        SchemeCombo.SelectedIndex = Array.IndexOf(SchemeOrder, appearance.SchemeVariant);
        if (SchemeCombo.SelectedIndex < 0)
        {
            SchemeCombo.SelectedIndex = 0;
        }

        ContrastButtons.SelectedIndex = (int)appearance.ContrastLevel;
        _synchronizing = false;
        SeedHexBox.Text = $"{appearance.CustomSeedArgb & 0xFFFFFF:X6}";
        _services.Theme.PaletteChanged += OnPaletteChanged;
        _ready = true;
        RefreshWallpaperInfo();
        RefreshPalette();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_services is not null)
        {
            _services.Theme.PaletteChanged -= OnPaletteChanged;
        }

        _ready = false;
    }

    private void OnPaletteChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            RefreshWallpaperInfo();
            RefreshPalette();
        });
    }

    private void OnThemeModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _synchronizing || _services is null || ThemeModeButtons.SelectedIndex < 0)
        {
            return;
        }

        var mode = (AppThemeMode)ThemeModeButtons.SelectedIndex;
        _services.Settings.UpdateAppearance(a => a.ThemeMode = mode);
        if (Application.Current is App { MainWindow: MainWindow window })
        {
            window.ApplyThemeMode(mode);
        }

        RefreshPalette();
    }

    private void OnPaletteSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _synchronizing || _services is null || PaletteButtons.SelectedIndex < 0)
        {
            return;
        }

        var source = (ThemePaletteSource)PaletteButtons.SelectedIndex;
        _services.Settings.UpdateAppearance(a => a.PaletteSource = source);
        UpdateCustomPanelVisibility();
        RefreshPalette();
    }

    private void OnSchemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _synchronizing || _services is null
            || SchemeCombo.SelectedIndex < 0 || SchemeCombo.SelectedIndex >= SchemeOrder.Length)
        {
            return;
        }

        var variant = SchemeOrder[SchemeCombo.SelectedIndex];
        _services.Settings.UpdateAppearance(a => a.SchemeVariant = variant);
        RefreshPalette();
    }

    private void OnContrastChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _synchronizing || _services is null || ContrastButtons.SelectedIndex < 0)
        {
            return;
        }

        var level = (ThemeContrastLevel)ContrastButtons.SelectedIndex;
        _services.Settings.UpdateAppearance(a => a.ContrastLevel = level);
        RefreshPalette();
    }

    private async void OnRepickClick(object sender, RoutedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        RepickButton.IsEnabled = false;
        try
        {
            await _services.Theme.RefreshWallpaperAsync(force: true);
        }
        finally
        {
            RepickButton.IsEnabled = true;
        }

        RefreshWallpaperInfo();
        RefreshPalette();
        ((App)Application.Current).ShowToast(ReadResource("Appearance.ToastRepicked"));
    }

    private void OnApplyCustomSeedClick(object sender, RoutedEventArgs e)
        => ApplyCustomSeed(SeedHexBox.Text);

    private void OnPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: uint preset })
        {
            SeedHexBox.Text = $"{preset & 0xFFFFFF:X6}";
            ApplyCustomSeed(SeedHexBox.Text);
        }
    }

    private void ApplyCustomSeed(string? text)
    {
        if (_services is null)
        {
            return;
        }

        var normalized = (text ?? string.Empty).Trim().TrimStart('#');
        if (normalized.Length != 6
            || !uint.TryParse(normalized, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var rgb))
        {
            SeedErrorText.Text = ReadResource("Appearance.CustomSeedInvalid");
            SeedErrorText.Visibility = Visibility.Visible;
            return;
        }

        SeedErrorText.Visibility = Visibility.Collapsed;
        var argb = 0xFF000000u | (rgb & 0xFFFFFFu);
        _services.Settings.UpdateAppearance(a =>
        {
            a.PaletteSource = ThemePaletteSource.CustomSeed;
            a.CustomSeedArgb = argb;
        });
        SetPaletteSelection(ThemePaletteSource.CustomSeed);
        UpdateCustomPanelVisibility();
        RefreshPalette();
        ((App)Application.Current).ShowToast(ReadResource("Appearance.ToastCustomSeed"));
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        _services.Settings.UpdateAppearance(a =>
        {
            a.ThemeMode = AppThemeMode.System;
            a.PaletteSource = ThemePaletteSource.Wallpaper;
            a.CustomSeedArgb = Md3Tokens.DefaultSeed;
            a.SchemeVariant = DynamicSchemeVariant.TonalSpot;
            a.ContrastLevel = ThemeContrastLevel.Standard;
        });
        _synchronizing = true;
        ThemeModeButtons.SelectedIndex = 0;
        PaletteButtons.SelectedIndex = 0;
        SchemeCombo.SelectedIndex = 0;
        ContrastButtons.SelectedIndex = (int)ThemeContrastLevel.Standard;
        _synchronizing = false;
        SeedHexBox.Text = $"{Md3Tokens.DefaultSeed & 0xFFFFFF:X6}";
        if (Application.Current is App { MainWindow: MainWindow window })
        {
            window.ApplyThemeMode(AppThemeMode.System);
        }

        UpdateCustomPanelVisibility();
        RefreshWallpaperInfo();
        RefreshPalette();
        _ = _services.Theme.RefreshWallpaperAsync(force: true);
        ((App)Application.Current).ShowToast(ReadResource("Appearance.ToastReset"));
    }

    private void SetPaletteSelection(ThemePaletteSource source)
    {
        _synchronizing = true;
        PaletteButtons.SelectedIndex = (int)source;
        _synchronizing = false;
    }

    private void UpdateCustomPanelVisibility()
    {
        if (_services is null)
        {
            return;
        }

        CustomSeedPanel.Visibility = _services.Settings.Appearance.PaletteSource == ThemePaletteSource.CustomSeed
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void BuildPresetSwatches()
    {
        foreach (var preset in PresetSeeds)
        {
            var button = new Button
            {
                Width = 32,
                Height = 32,
                MinWidth = 32,
                MinHeight = 32,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(16),
                Tag = preset,
                Background = new SolidColorBrush(ToColor(preset)),
                BorderThickness = new Thickness(0),
                Content = new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = 20,
                    Height = 20,
                    Fill = new SolidColorBrush(ToColor(preset))
                }
            };
            button.Click += OnPresetClick;
            AutomationProperties.SetName(
                button,
                ReadResource("Appearance.PresetColorName").Replace(
                    "{0}",
                    $"#{preset & 0xFFFFFF:X6}",
                    StringComparison.Ordinal));
            PresetSwatches.Children.Add(button);
        }
    }

    private void RefreshWallpaperInfo()
    {
        if (_services is null)
        {
            return;
        }

        var theme = _services.Theme;
        WallpaperStatusText.Text = string.IsNullOrEmpty(theme.WallpaperPath)
            ? ReadResource("Appearance.WallpaperNone")
            : ReadResource("Appearance.WallpaperStatus").Replace("{0}", theme.WallpaperPath, StringComparison.Ordinal);
        WallpaperSeedText.Text = theme.WallpaperSeed is uint seed
            ? ReadResource("Appearance.WallpaperSeed").Replace(
                "{0}", $"#{seed & 0xFFFFFF:X6}", StringComparison.Ordinal)
            : string.Empty;
        UpdateCustomPanelVisibility();
    }

    private void RefreshPalette()
    {
        if (!_ready || _services is null)
        {
            return;
        }

        var isDark = ActualTheme == ElementTheme.Dark;
        var appearance = _services.Settings.Appearance;
        var scheme = Md3Scheme.FromSeed(
            _services.Theme.EffectiveSeed,
            isDark,
            appearance.SchemeVariant,
            appearance.ContrastLevel.ToContrastLevel());
        (string Name, uint Color)[] swatches =
        [
            ("Primary", scheme.Primary),
            ("OnPrimary", scheme.OnPrimary),
            ("PrimaryContainer", scheme.PrimaryContainer),
            ("Secondary", scheme.Secondary),
            ("SecondaryContainer", scheme.SecondaryContainer),
            ("Tertiary", scheme.Tertiary),
            ("TertiaryContainer", scheme.TertiaryContainer),
            ("Error", scheme.Error),
            ("Surface", scheme.Surface),
            ("SurfaceContainerHigh", scheme.SurfaceContainerHigh),
            ("SurfaceTint", scheme.SurfaceTint),
            ("PrimaryFixed", scheme.PrimaryFixed)
        ];

        SwatchGrid.Children.Clear();
        for (var i = 0; i < swatches.Length; i++)
        {
            var (name, argb) = swatches[i];
            var panel = new StackPanel { Spacing = 4 };
            panel.Children.Add(new Border
            {
                Height = 44,
                CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(ToColor(argb)),
                BorderBrush = new SolidColorBrush(ToColor(scheme.OutlineVariant)),
                BorderThickness = new Thickness(1)
            });
            panel.Children.Add(new TextBlock { Text = name, FontSize = 12 });
            panel.Children.Add(new TextBlock
            {
                Text = $"#{argb & 0xFFFFFF:X6}",
                FontSize = 11,
                Opacity = 0.7
            });
            Grid.SetRow(panel, i / 6);
            Grid.SetColumn(panel, i % 6);
            SwatchGrid.Children.Add(panel);
        }
    }

    private static string ReadResource(string key)
        => Application.Current.Resources[key] as string ?? key;

    private static Color ToColor(uint argb)
        => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
}
