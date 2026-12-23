using DesktopOps.Core.Design.MaterialColor;
using Microsoft.UI.Xaml;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace DesktopOps.App.Services;

/// <summary>
/// 启动时按系统强调色生成 MD3 亮/暗方案并覆盖 Md3.Color.* token；
/// 任何失败都保留 Md3ColorTokens.xaml 里的静态兜底色。
/// </summary>
internal static class Md3ThemeRuntime
{
    private const string TokensFileName = "Md3ColorTokens.xaml";

    public static void ApplyFromSystem(ResourceDictionary appResources)
    {
        ArgumentNullException.ThrowIfNull(appResources);
        try
        {
            var seed = ReadSystemAccent() ?? Md3Tokens.DefaultSeed;
            var light = Md3Tokens.Build(Md3Scheme.FromSeed(seed, isDark: false));
            var dark = Md3Tokens.Build(Md3Scheme.FromSeed(seed, isDark: true));
            var tokens = FindTokensDictionary(appResources);
            if (tokens is null)
            {
                return;
            }

            ApplyTheme(tokens, "Light", light);
            ApplyTheme(tokens, "Dark", dark);
        }
        catch (Exception)
        {
            // 动态取色属于观感增强，失败时界面继续使用静态兜底色。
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

    private static uint? ReadSystemAccent()
    {
        var accent = new UISettings().GetColorValue(UIColorType.Accent);
        return accent.A == 0
            ? null
            : unchecked((uint)((accent.A << 24) | (accent.R << 16) | (accent.G << 8) | accent.B));
    }
}
