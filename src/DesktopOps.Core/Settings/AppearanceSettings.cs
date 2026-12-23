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

/// <summary>对比度档位（对应官方 contrastLevel -1 / 0 / 0.5 / 1）。</summary>
public enum ThemeContrastLevel
{
    /// <summary>减弱对比度（contrastLevel = -1）。</summary>
    Reduced = 0,

    /// <summary>标准对比度（contrastLevel = 0）。</summary>
    Standard = 1,

    /// <summary>中等对比度（contrastLevel = 0.5）。</summary>
    Medium = 2,

    /// <summary>高对比度（contrastLevel = 1）。</summary>
    High = 3
}

/// <summary>对比度档位到官方 contrastLevel 的换算。</summary>
public static class ThemeContrastLevels
{
    public static double ToContrastLevel(this ThemeContrastLevel level) => level switch
    {
        ThemeContrastLevel.Reduced => -1.0,
        ThemeContrastLevel.Medium => 0.5,
        ThemeContrastLevel.High => 1.0,
        _ => 0.0
    };
}

/// <summary>外观与主题偏好，缺省采用壁纸取色、TonalSpot 方案、标准对比度并跟随系统明暗。</summary>
public sealed class AppearanceSettings
{
    /// <summary>明暗模式。</summary>
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;

    /// <summary>种子来源。</summary>
    public ThemePaletteSource PaletteSource { get; set; } = ThemePaletteSource.Wallpaper;

    /// <summary>自定义种子色（0xAARRGGBB）；仅 <see cref="ThemePaletteSource.CustomSeed"/> 时生效。</summary>
    public uint CustomSeedArgb { get; set; } = Md3Tokens.DefaultSeed;

    /// <summary>莫奈调色方案；缺省为 TonalSpot（色调点）。</summary>
    public DynamicSchemeVariant SchemeVariant { get; set; } = DynamicSchemeVariant.TonalSpot;

    /// <summary>对比度档位；缺省为标准。</summary>
    public ThemeContrastLevel ContrastLevel { get; set; } = ThemeContrastLevel.Standard;
}
