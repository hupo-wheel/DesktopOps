using DesktopOps.Core.Design.MaterialColor;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Settings;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace DesktopOps.App.Services;

/// <summary>
/// 主题运行时：按外观设置（壁纸取色 / 系统强调色 / 自定义种子）生成 MD3 亮暗方案，
/// 写入 Md3.Color.* token 字典，并监听系统强调色与设置变化实时刷新。
/// 任何失败都保留 Md3ColorTokens.xaml 里的静态兜底色。
/// </summary>
public sealed class ThemeService : IDisposable
{
    private const string TokensFileName = "Md3ColorTokens.xaml";
    private const string ThemeFileName = "GnomeTheme.xaml";

    private readonly IWallpaperSampler _wallpaperSampler;
    private readonly SettingsService _settings;
    private readonly IStructuredLogger _logger;
    private readonly DispatcherQueue _dispatcher;
    private readonly UISettings _uiSettings = new();
    private ResourceDictionary? _resources;
    private uint? _wallpaperSeed;
    private long _wallpaperStamp = -1;
    private uint? _systemAccent;
    private uint? _effectiveSeed;
    private bool _disposed;

    /// <summary>创建主题运行时。</summary>
    public ThemeService(
        IWallpaperSampler wallpaperSampler,
        SettingsService settings,
        IStructuredLogger logger,
        DispatcherQueue dispatcher)
    {
        ArgumentNullException.ThrowIfNull(wallpaperSampler);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(dispatcher);
        _wallpaperSampler = wallpaperSampler;
        _settings = settings;
        _logger = logger;
        _dispatcher = dispatcher;
    }

    /// <summary>调色板（种子色或来源）变化后触发，供外观页刷新预览。</summary>
    public event EventHandler? PaletteChanged;

    /// <summary>当前生效的种子色。</summary>
    public uint EffectiveSeed => _effectiveSeed ?? Md3Tokens.DefaultSeed;

    /// <summary>从壁纸提取到的种子色；未提取或失败时为 null。</summary>
    public uint? WallpaperSeed => _wallpaperSeed;

    /// <summary>壁纸取色是否可用（取到过有效壁纸像素）。</summary>
    public bool HasWallpaperSample => _wallpaperStamp >= 0;

    /// <summary>最近一次采样到的壁纸路径；未读取到时为 null。</summary>
    public string? WallpaperPath { get; private set; }

    /// <summary>系统当前强调色；读取失败时为 null。</summary>
    public uint? SystemAccent => _systemAccent ??= ReadSystemAccent();

    /// <summary>
    /// 绑定应用资源并完成首次同步取色（不等待壁纸）；随后调用 <see cref="RefreshWallpaperAsync"/> 异步补取。
    /// </summary>
    public void ApplyInitial(ResourceDictionary appResources)
    {
        ArgumentNullException.ThrowIfNull(appResources);
        _resources = appResources;
        _systemAccent = ReadSystemAccent();
        _settings.AppearanceChanged += OnAppearanceChanged;
        try
        {
            _uiSettings.ColorValuesChanged += OnSystemColorValuesChanged;
        }
        catch (Exception)
        {
            // 无法监听系统颜色变化时仍可在设置变更或重新取色时刷新。
        }

        ApplyResolvedSeed();
    }

    /// <summary>读取壁纸并提取种子色；壁纸未变化时复用缓存。</summary>
    public async Task RefreshWallpaperAsync(bool force = false)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            if (!force
                && _wallpaperSampler.TryGetStamp(out var currentStamp)
                && currentStamp == _wallpaperStamp)
            {
                return;
            }

            var sample = await _wallpaperSampler.SampleAsync().ConfigureAwait(false);
            if (sample is null)
            {
                if (force)
                {
                    _wallpaperSeed = null;
                    _wallpaperStamp = -1;
                    await ReapplyOnUiAsync().ConfigureAwait(false);
                }

                return;
            }

            if (!force && sample.Stamp == _wallpaperStamp)
            {
                return;
            }

            _wallpaperStamp = sample.Stamp;
            WallpaperPath = sample.Path;
            _wallpaperSeed = WallpaperSeedExtractor.ExtractSeed(
                sample.Pixels is uint[] array ? array : sample.Pixels.ToArray());
            await ReapplyOnUiAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await SafeLogAsync("theme.wallpaper.failed", exception.Message).ConfigureAwait(false);
        }
    }

    /// <summary>按当前设置与缓存的壁纸/系统色重新解析并应用种子。</summary>
    public void Reapply()
    {
        if (_disposed)
        {
            return;
        }

        _systemAccent = ReadSystemAccent();
        ApplyResolvedSeed();
    }

    private void ApplyResolvedSeed()
    {
        var seed = Md3AppearanceResolver.ResolveSeed(
            _settings.Appearance, _wallpaperSeed, _systemAccent ??= ReadSystemAccent());
        _effectiveSeed = seed;
        ApplySeed(seed);
        PaletteChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplySeed(uint seed)
    {
        if (_resources is null)
        {
            return;
        }

        try
        {
            var appearance = _settings.Appearance;
            var contrastLevel = appearance.ContrastLevel.ToContrastLevel();
            var light = Md3Tokens.Build(Md3Scheme.FromSeed(seed, isDark: false, appearance.SchemeVariant, contrastLevel));
            var dark = Md3Tokens.Build(Md3Scheme.FromSeed(seed, isDark: true, appearance.SchemeVariant, contrastLevel));
            var tokens = FindTokensDictionary(_resources);
            if (tokens is null)
            {
                return;
            }

            ApplyTheme(tokens, "Light", light);
            ApplyTheme(tokens, "Dark", dark);
            ApplyAliasBrushes(_resources, "Light", light);
            ApplyAliasBrushes(_resources, "Dark", dark);
        }
        catch (Exception exception)
        {
            _ = SafeLogAsync("theme.apply.failed", exception.Message);
        }
    }

    private void OnAppearanceChanged()
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.TryEnqueue(() =>
        {
            if (_settings.Appearance.PaletteSource == ThemePaletteSource.Wallpaper && !HasWallpaperSample)
            {
                _ = RefreshWallpaperAsync();
            }

            ApplyResolvedSeed();
        });
    }

    private void OnSystemColorValuesChanged(UISettings sender, object args)
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.TryEnqueue(() =>
        {
            var source = _settings.Appearance.PaletteSource;
            var needsAccent = source == ThemePaletteSource.SystemAccent
                || (source == ThemePaletteSource.Wallpaper && _wallpaperSeed is null);
            if (!needsAccent)
            {
                return;
            }

            _systemAccent = ReadSystemAccent();
            ApplyResolvedSeed();
        });
    }

    private async Task ReapplyOnUiAsync()
    {
        if (_disposed)
        {
            return;
        }

        var completion = new TaskCompletionSource();
        if (!_dispatcher.TryEnqueue(() =>
        {
            ApplyResolvedSeed();
            completion.TrySetResult();
        }))
        {
            return;
        }

        await completion.Task.ConfigureAwait(false);
    }

    private async Task SafeLogAsync(string message, string detail)
    {
        try
        {
            await _logger.LogAsync(
                LogEntry.Create(
                    LogLevel.Warning,
                    message,
                    properties: new Dictionary<string, object?> { ["error"] = detail }),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 日志本身失败不影响主题回退。
        }
    }

    private uint? ReadSystemAccent()
    {
        try
        {
            var accent = _uiSettings.GetColorValue(UIColorType.Accent);
            return accent.A == 0
                ? null
                : unchecked((uint)((accent.A << 24) | (accent.R << 16) | (accent.G << 8) | accent.B));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static ResourceDictionary? FindTokensDictionary(ResourceDictionary appResources)
        => appResources.MergedDictionaries.FirstOrDefault(d =>
            d.Source is not null
            && d.Source.OriginalString.EndsWith(TokensFileName, StringComparison.OrdinalIgnoreCase));

    private static void ApplyTheme(
        ResourceDictionary tokens, string themeKey, IReadOnlyDictionary<string, uint> values)
    {
        if (!tokens.ThemeDictionaries.TryGetValue(themeKey, out var themeObject)
            || themeObject is not ResourceDictionary themeDictionary)
        {
            return;
        }

        foreach (var (key, argb) in values)
        {
            themeDictionary[key] = Color.FromArgb(
                (byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        }
    }

    /// <summary>
    /// 把新方案色值原地写入 GnomeTheme 画刷（其 Color 通过嵌套 ThemeResource 绑定 token，
    /// 仅改 token 字典时已创建的画刷实例不一定刷新）。画刷对象原地更新后，引用它的控件立即换色。
    /// </summary>
    private static void ApplyAliasBrushes(
        ResourceDictionary appResources, string themeKey, IReadOnlyDictionary<string, uint> values)
    {
        var theme = appResources.MergedDictionaries.FirstOrDefault(d =>
            d.Source is not null
            && d.Source.OriginalString.EndsWith(ThemeFileName, StringComparison.OrdinalIgnoreCase));
        if (theme is null
            || !theme.ThemeDictionaries.TryGetValue(themeKey, out var themeObject)
            || themeObject is not ResourceDictionary dictionary)
        {
            return;
        }

        foreach (var (brushKey, role) in Md3BrushAliases.TokenByBrushKey)
        {
            if (!values.TryGetValue(Md3Tokens.KeyPrefix + role, out var argb)
                || !dictionary.TryGetValue(brushKey, out var entry)
                || entry is not SolidColorBrush brush)
            {
                continue;
            }

            brush.Color = Color.FromArgb(
                (byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        }
    }

    /// <summary>取消事件订阅。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settings.AppearanceChanged -= OnAppearanceChanged;
        try
        {
            _uiSettings.ColorValuesChanged -= OnSystemColorValuesChanged;
        }
        catch (Exception)
        {
            // 忽略取消订阅失败。
        }
    }
}
