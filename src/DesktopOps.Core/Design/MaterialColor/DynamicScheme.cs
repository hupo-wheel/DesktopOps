namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// 官方 DynamicScheme 的移植：种子色 + 方案 + 明暗 + 对比度 → 5 条色调板 + 错误板。
/// </summary>
internal sealed class DynamicScheme
{
    public DynamicScheme(
        uint sourceColorArgb,
        DynamicSchemeVariant variant,
        double contrastLevel,
        bool isDark,
        TonalPalette primaryPalette,
        TonalPalette secondaryPalette,
        TonalPalette tertiaryPalette,
        TonalPalette neutralPalette,
        TonalPalette neutralVariantPalette)
    {
        SourceColorArgb = sourceColorArgb;
        Variant = variant;
        ContrastLevel = contrastLevel;
        IsDark = isDark;
        SourceColorHct = HctColor.FromArgb(sourceColorArgb);
        PrimaryPalette = primaryPalette;
        SecondaryPalette = secondaryPalette;
        TertiaryPalette = tertiaryPalette;
        NeutralPalette = neutralPalette;
        NeutralVariantPalette = neutralVariantPalette;
        ErrorPalette = TonalPalette.Of(25.0, 84.0);
    }

    public uint SourceColorArgb { get; }

    public HctColor SourceColorHct { get; }

    public DynamicSchemeVariant Variant { get; }

    public double ContrastLevel { get; }

    public bool IsDark { get; }

    public TonalPalette PrimaryPalette { get; }

    public TonalPalette SecondaryPalette { get; }

    public TonalPalette TertiaryPalette { get; }

    public TonalPalette NeutralPalette { get; }

    public TonalPalette NeutralVariantPalette { get; }

    public TonalPalette ErrorPalette { get; }

    public uint GetArgb(DynamicColor dynamicColor) => dynamicColor.GetArgb(this);

    public static double GetRotatedHue(HctColor sourceColor, double[] hues, double[] rotations)
    {
        if (hues.Length != rotations.Length)
        {
            throw new ArgumentException("hues and rotations must have the same length.");
        }

        var sourceHue = sourceColor.Hue;
        if (rotations.Length == 1)
        {
            return MaterialMath.SanitizeDegreesDouble(sourceHue + rotations[0]);
        }

        for (var i = 0; i <= hues.Length - 2; i++)
        {
            var thisHue = hues[i];
            var nextHue = hues[i + 1];
            if (thisHue < sourceHue && sourceHue < nextHue)
            {
                return MaterialMath.SanitizeDegreesDouble(sourceHue + rotations[i]);
            }
        }

        return sourceHue;
    }
}
