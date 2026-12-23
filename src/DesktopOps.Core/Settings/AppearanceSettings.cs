using DesktopOps.Core.Design.MaterialColor;

namespace DesktopOps.Core.Settings;

/// <summary>应用外观的明暗模式。</summary>
public enum AppThemeMode
{
    /// <summary>跟随系统。</summary>
    System = 0,

    /// <summary>始终浅色。</summary>
    Light = 1,

    /// <summary>始终深色。</summary>
    Dark = 2
}

/// <summary>动态取色的种子来源。</summary>
public enum ThemePaletteSource
{
    /// <summary>从当前桌面壁纸提取。</summary>
    Wallpaper = 0,

    /// <summary>使用系统强调色。</summary>
    SystemAccent = 1,

    /// <summary>使用用户指定的固定种子色。</summary>
    CustomSeed = 2
}

/// <summary>外观与主题偏好，缺省采用壁纸取色并跟随系统明暗。</summary>
public sealed class AppearanceSettings
{
    /// <summary>明暗模式。</summary>
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;

    /// <summary>种子来源。</summary>
    public ThemePaletteSource PaletteSource { get; set; } = ThemePaletteSource.Wallpaper;

    /// <summary>自定义种子色（0xAARRGGBB）；仅 <see cref="ThemePaletteSource.CustomSeed"/> 时生效。</summary>
    public uint CustomSeedArgb { get; set; } = Md3Tokens.DefaultSeed;
}
