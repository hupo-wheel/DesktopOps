namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// Material 3 TonalSpot（Material You 默认方案）的亮/暗色角色表。
/// 角色 → (色调板, tone) 映射与官方 material-color-utilities 2021 规范一致。
/// </summary>
public sealed record Md3Scheme
{
    private const double PrimaryChroma = 36.0;
    private const double SecondaryChroma = 16.0;
    private const double TertiaryChroma = 24.0;
    private const double TertiaryHueShift = 60.0;
    private const double NeutralChroma = 6.0;
    private const double NeutralVariantChroma = 8.0;
    private const double ErrorHue = 25.0;
    private const double ErrorChroma = 84.0;

    private Md3Scheme()
    {
    }

    public uint Primary { get; private init; }

    public uint OnPrimary { get; private init; }

    public uint PrimaryContainer { get; private init; }

    public uint OnPrimaryContainer { get; private init; }

    public uint Secondary { get; private init; }

    public uint OnSecondary { get; private init; }

    public uint SecondaryContainer { get; private init; }

    public uint OnSecondaryContainer { get; private init; }

    public uint Tertiary { get; private init; }

    public uint OnTertiary { get; private init; }

    public uint TertiaryContainer { get; private init; }

    public uint OnTertiaryContainer { get; private init; }

    public uint Error { get; private init; }

    public uint OnError { get; private init; }

    public uint ErrorContainer { get; private init; }

    public uint OnErrorContainer { get; private init; }

    public uint Background { get; private init; }

    public uint OnBackground { get; private init; }

    public uint Surface { get; private init; }

    public uint OnSurface { get; private init; }

    public uint SurfaceVariant { get; private init; }

    public uint OnSurfaceVariant { get; private init; }

    public uint Outline { get; private init; }

    public uint OutlineVariant { get; private init; }

    public uint InverseSurface { get; private init; }

    public uint InverseOnSurface { get; private init; }

    public uint InversePrimary { get; private init; }

    public uint Scrim { get; private init; }

    public uint Shadow { get; private init; }

    public uint SurfaceDim { get; private init; }

    public uint SurfaceBright { get; private init; }

    public uint SurfaceContainerLowest { get; private init; }

    public uint SurfaceContainerLow { get; private init; }

    public uint SurfaceContainer { get; private init; }

    public uint SurfaceContainerHigh { get; private init; }

    public uint SurfaceContainerHighest { get; private init; }

    public static Md3Scheme FromSeed(uint seedArgb, bool isDark)
    {
        var seed = HctColor.FromArgb(seedArgb);
        var primary = TonalPalette.Of(seed.Hue, PrimaryChroma);
        var secondary = TonalPalette.Of(seed.Hue, SecondaryChroma);
        var tertiary = TonalPalette.Of(
            MaterialMath.SanitizeDegreesDouble(seed.Hue + TertiaryHueShift), TertiaryChroma);
        var neutral = TonalPalette.Of(seed.Hue, NeutralChroma);
        var neutralVariant = TonalPalette.Of(seed.Hue, NeutralVariantChroma);
        var error = TonalPalette.Of(ErrorHue, ErrorChroma);

        return isDark
            ? new Md3Scheme
            {
                Primary = primary.Get(80),
                OnPrimary = primary.Get(20),
                PrimaryContainer = primary.Get(30),
                OnPrimaryContainer = primary.Get(90),
                Secondary = secondary.Get(80),
                OnSecondary = secondary.Get(20),
                SecondaryContainer = secondary.Get(30),
                OnSecondaryContainer = secondary.Get(90),
                Tertiary = tertiary.Get(80),
                OnTertiary = tertiary.Get(20),
                TertiaryContainer = tertiary.Get(30),
                OnTertiaryContainer = tertiary.Get(90),
                Error = error.Get(80),
                OnError = error.Get(20),
                ErrorContainer = error.Get(30),
                OnErrorContainer = error.Get(90),
                Background = neutral.Get(6),
                OnBackground = neutral.Get(90),
                Surface = neutral.Get(6),
                OnSurface = neutral.Get(90),
                SurfaceVariant = neutralVariant.Get(30),
                OnSurfaceVariant = neutralVariant.Get(80),
                Outline = neutralVariant.Get(60),
                OutlineVariant = neutralVariant.Get(30),
                InverseSurface = neutral.Get(90),
                InverseOnSurface = neutral.Get(20),
                InversePrimary = primary.Get(40),
                Scrim = neutral.Get(0),
                Shadow = neutral.Get(0),
                SurfaceDim = neutral.Get(6),
                SurfaceBright = neutral.Get(24),
                SurfaceContainerLowest = neutral.Get(4),
                SurfaceContainerLow = neutral.Get(10),
                SurfaceContainer = neutral.Get(12),
                SurfaceContainerHigh = neutral.Get(17),
                SurfaceContainerHighest = neutral.Get(22),
            }
            : new Md3Scheme
            {
                Primary = primary.Get(40),
                OnPrimary = primary.Get(100),
                PrimaryContainer = primary.Get(90),
                OnPrimaryContainer = primary.Get(10),
                Secondary = secondary.Get(40),
                OnSecondary = secondary.Get(100),
                SecondaryContainer = secondary.Get(90),
                OnSecondaryContainer = secondary.Get(10),
                Tertiary = tertiary.Get(40),
                OnTertiary = tertiary.Get(100),
                TertiaryContainer = tertiary.Get(90),
                OnTertiaryContainer = tertiary.Get(10),
                Error = error.Get(40),
                OnError = error.Get(100),
                ErrorContainer = error.Get(90),
                OnErrorContainer = error.Get(10),
                Background = neutral.Get(98),
                OnBackground = neutral.Get(10),
                Surface = neutral.Get(98),
                OnSurface = neutral.Get(10),
                SurfaceVariant = neutralVariant.Get(90),
                OnSurfaceVariant = neutralVariant.Get(30),
                Outline = neutralVariant.Get(50),
                OutlineVariant = neutralVariant.Get(80),
                InverseSurface = neutral.Get(20),
                InverseOnSurface = neutral.Get(95),
                InversePrimary = primary.Get(80),
                Scrim = neutral.Get(0),
                Shadow = neutral.Get(0),
                SurfaceDim = neutral.Get(87),
                SurfaceBright = neutral.Get(98),
                SurfaceContainerLowest = neutral.Get(100),
                SurfaceContainerLow = neutral.Get(96),
                SurfaceContainer = neutral.Get(94),
                SurfaceContainerHigh = neutral.Get(92),
                SurfaceContainerHighest = neutral.Get(90),
            };
    }
}
