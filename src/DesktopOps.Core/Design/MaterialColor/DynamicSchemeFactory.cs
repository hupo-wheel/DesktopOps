namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// 9 种官方方案（SchemeTonalSpot / Neutral / Vibrant / ...）的色调板构造移植。
/// </summary>
internal static class DynamicSchemeFactory
{
    private static readonly double[] VibrantHues = [0.0, 41.0, 61.0, 101.0, 131.0, 181.0, 251.0, 301.0, 360.0];
    private static readonly double[] VibrantSecondaryRotations = [18.0, 15.0, 10.0, 12.0, 15.0, 18.0, 15.0, 12.0, 12.0];
    private static readonly double[] VibrantTertiaryRotations = [35.0, 30.0, 20.0, 25.0, 30.0, 35.0, 30.0, 25.0, 25.0];

    private static readonly double[] ExpressiveHues = [0.0, 21.0, 51.0, 121.0, 151.0, 191.0, 271.0, 321.0, 360.0];
    private static readonly double[] ExpressiveSecondaryRotations = [45.0, 95.0, 45.0, 20.0, 45.0, 90.0, 45.0, 45.0, 45.0];
    private static readonly double[] ExpressiveTertiaryRotations = [120.0, 120.0, 20.0, 45.0, 20.0, 15.0, 20.0, 120.0, 120.0];

    public static DynamicScheme Create(
        uint sourceColorArgb, DynamicSchemeVariant variant, bool isDark, double contrastLevel)
    {
        var hct = HctColor.FromArgb(sourceColorArgb);
        var hue = hct.Hue;
        var chroma = hct.Chroma;

        switch (variant)
        {
            case DynamicSchemeVariant.Monochrome:
                return Build(sourceColorArgb, variant, isDark, contrastLevel, hue, 0.0, hue, 0.0, hue, 0.0, hue, 0.0, hue, 0.0);
            case DynamicSchemeVariant.Neutral:
                return Build(sourceColorArgb, variant, isDark, contrastLevel, hue, 12.0, hue, 8.0, hue, 16.0, hue, 2.0, hue, 2.0);
            case DynamicSchemeVariant.Vibrant:
                return Build(
                    sourceColorArgb,
                    variant,
                    isDark,
                    contrastLevel,
                    hue,
                    200.0,
                    DynamicScheme.GetRotatedHue(hct, VibrantHues, VibrantSecondaryRotations),
                    24.0,
                    DynamicScheme.GetRotatedHue(hct, VibrantHues, VibrantTertiaryRotations),
                    32.0,
                    hue,
                    10.0,
                    hue,
                    12.0);
            case DynamicSchemeVariant.Expressive:
                return Build(
                    sourceColorArgb,
                    variant,
                    isDark,
                    contrastLevel,
                    MaterialMath.SanitizeDegreesDouble(hue + 240.0),
                    40.0,
                    DynamicScheme.GetRotatedHue(hct, ExpressiveHues, ExpressiveSecondaryRotations),
                    24.0,
                    DynamicScheme.GetRotatedHue(hct, ExpressiveHues, ExpressiveTertiaryRotations),
                    32.0,
                    hue + 15,
                    8.0,
                    hue + 15,
                    12.0);
            case DynamicSchemeVariant.Fidelity:
            {
                var complement = DislikeAnalyzer.FixIfDisliked(new TemperatureCache(hct, sourceColorArgb).Complement);
                var tertiary = TonalPalette.FromArgb(complement.Argb);
                return new DynamicScheme(
                    sourceColorArgb,
                    variant,
                    contrastLevel,
                    isDark,
                    TonalPalette.Of(hue, chroma),
                    TonalPalette.Of(hue, Math.Max(chroma - 32.0, chroma * 0.5)),
                    tertiary,
                    TonalPalette.Of(hue, chroma / 8.0),
                    TonalPalette.Of(hue, (chroma / 8.0) + 4.0));
            }

            case DynamicSchemeVariant.Content:
            {
                var analogous = new TemperatureCache(hct, sourceColorArgb).Analogous(3, 6)[2];
                var fixedAnalogous = DislikeAnalyzer.FixIfDisliked(analogous);
                var tertiary = TonalPalette.FromArgb(fixedAnalogous.Argb);
                return new DynamicScheme(
                    sourceColorArgb,
                    variant,
                    contrastLevel,
                    isDark,
                    TonalPalette.Of(hue, chroma),
                    TonalPalette.Of(hue, Math.Max(chroma - 32.0, chroma * 0.5)),
                    tertiary,
                    TonalPalette.Of(hue, chroma / 8.0),
                    TonalPalette.Of(hue, (chroma / 8.0) + 4.0));
            }

            case DynamicSchemeVariant.Rainbow:
                return Build(sourceColorArgb, variant, isDark, contrastLevel, hue, 48.0, hue, 16.0, MaterialMath.SanitizeDegreesDouble(hue + 60.0), 24.0, hue, 0.0, hue, 0.0);
            case DynamicSchemeVariant.FruitSalad:
                return Build(
                    sourceColorArgb,
                    variant,
                    isDark,
                    contrastLevel,
                    MaterialMath.SanitizeDegreesDouble(hue - 50.0),
                    48.0,
                    MaterialMath.SanitizeDegreesDouble(hue - 50.0),
                    36.0,
                    hue,
                    36.0,
                    hue,
                    10.0,
                    hue,
                    16.0);
            default:
                return Build(
                    sourceColorArgb,
                    variant,
                    isDark,
                    contrastLevel,
                    hue,
                    36.0,
                    hue,
                    16.0,
                    MaterialMath.SanitizeDegreesDouble(hue + 60.0),
                    24.0,
                    hue,
                    6.0,
                    hue,
                    8.0);
        }
    }

    private static DynamicScheme Build(
        uint sourceColorArgb,
        DynamicSchemeVariant variant,
        bool isDark,
        double contrastLevel,
        double primaryHue,
        double primaryChroma,
        double secondaryHue,
        double secondaryChroma,
        double tertiaryHue,
        double tertiaryChroma,
        double neutralHue,
        double neutralChroma,
        double neutralVariantHue,
        double neutralVariantChroma)
        => new(
            sourceColorArgb,
            variant,
            contrastLevel,
            isDark,
            TonalPalette.Of(primaryHue, primaryChroma),
            TonalPalette.Of(secondaryHue, secondaryChroma),
            TonalPalette.Of(tertiaryHue, tertiaryChroma),
            TonalPalette.Of(neutralHue, neutralChroma),
            TonalPalette.Of(neutralVariantHue, neutralVariantChroma));
}
