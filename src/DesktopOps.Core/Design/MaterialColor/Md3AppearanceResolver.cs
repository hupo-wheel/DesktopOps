using DesktopOps.Core.Settings;

namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>按外观设置解析实际生效的种子色，带逐级回退。</summary>
public static class Md3AppearanceResolver
{
    /// <summary>解析种子色：壁纸 → 系统强调色 → 默认蓝；系统强调色 → 默认蓝；自定义种子强制不透明。</summary>
    /// <param name="settings">外观设置。</param>
    /// <param name="wallpaperSeed">壁纸提取结果（可为 null）。</param>
    /// <param name="systemAccent">系统强调色（可为 null）。</param>
    /// <returns>不透明种子色。</returns>
    public static uint ResolveSeed(
        AppearanceSettings settings, uint? wallpaperSeed, uint? systemAccent)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.PaletteSource switch
        {
            ThemePaletteSource.SystemAccent => systemAccent ?? Md3Tokens.DefaultSeed,
            ThemePaletteSource.CustomSeed => 0xFF000000u | (settings.CustomSeedArgb & 0x00FFFFFFu),
            _ => wallpaperSeed ?? systemAccent ?? Md3Tokens.DefaultSeed
        };
    }
}
