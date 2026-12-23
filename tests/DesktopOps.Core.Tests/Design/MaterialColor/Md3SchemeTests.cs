using DesktopOps.Core.Design.MaterialColor;
using DesktopOps.Core.Settings;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Design.MaterialColor;

public sealed class Md3SchemeTests
{
    [Fact]
    public void Light_TonalSpot_Matches_Official_Dynamic_Baseline()
    {
        var scheme = Md3Scheme.FromSeed(0xFF6750A4, isDark: false);

        scheme.Primary.Should().Be(0xFF65558F);
        scheme.OnPrimary.Should().Be(0xFFFFFFFF);
        scheme.PrimaryContainer.Should().Be(0xFFE9DDFF);
        scheme.OnPrimaryContainer.Should().Be(0xFF4D3D75);
        scheme.Surface.Should().Be(0xFFFDF7FF);
        scheme.OnSurface.Should().Be(0xFF1D1B20);
        scheme.SurfaceTint.Should().Be(0xFF65558F);
        scheme.PrimaryFixed.Should().Be(0xFFE9DDFF);
        scheme.OnPrimaryFixedVariant.Should().Be(0xFF4D3D75);
    }

    [Fact]
    public void Dark_TonalSpot_Matches_Official_Dynamic_Baseline()
    {
        var scheme = Md3Scheme.FromSeed(0xFF6750A4, isDark: true);

        scheme.Primary.Should().Be(0xFFCFBDFE);
        scheme.OnPrimary.Should().Be(0xFF36275D);
        scheme.PrimaryContainer.Should().Be(0xFF4D3D75);
        scheme.OnPrimaryContainer.Should().Be(0xFFE9DDFF);
        scheme.Surface.Should().Be(0xFF141218);
        scheme.OnSurface.Should().Be(0xFFE6E0E9);
        scheme.SurfaceContainerHighest.Should().Be(0xFF36343A);
    }

    [Fact]
    public void Seed_Hue_Is_Preserved_In_Primary_Palette()
    {
        var seed = HctColor.FromArgb(0xFF00639B);

        var light = Md3Scheme.FromSeed(0xFF00639B, isDark: false);
        var dark = Md3Scheme.FromSeed(0xFF00639B, isDark: true);

        var lightHue = HctColor.FromArgb(light.Primary).Hue;
        var darkHue = HctColor.FromArgb(dark.Primary).Hue;
        HueDistance(lightHue, seed.Hue).Should().BeLessThan(1.5);
        HueDistance(darkHue, seed.Hue).Should().BeLessThan(1.5);
    }

    [Fact]
    public void Different_Seed_Changes_Palette()
    {
        var purple = Md3Scheme.FromSeed(0xFF6750A4, isDark: false);
        var blue = Md3Scheme.FromSeed(0xFF00639B, isDark: false);

        blue.Primary.Should().NotBe(purple.Primary);
        blue.Surface.Should().NotBe(purple.Surface);
    }

    [Fact]
    public void Same_Seed_Is_Deterministic()
    {
        var first = Md3Scheme.FromSeed(0xFF00639B, isDark: false);
        var second = Md3Scheme.FromSeed(0xFF00639B, isDark: false);

        second.Should().Be(first);
    }

    [Fact]
    public void All_Role_Colors_Are_Opaque()
    {
        foreach (var variant in Enum.GetValues<DynamicSchemeVariant>())
        {
            foreach (var isDark in new[] { false, true })
            {
                var scheme = Md3Scheme.FromSeed(0xFF00639B, isDark, variant, 0.0);
                foreach (var property in typeof(Md3Scheme).GetProperties().Where(p => p.PropertyType == typeof(uint)))
                {
                    var color = (uint)property.GetValue(scheme)!;
                    (color >> 24).Should().Be(0xFF, $"{variant} dark={isDark} {property.Name}");
                }
            }
        }
    }

    [Fact]
    public void High_Contrast_Strengthens_Primary_On_Primary_Ratio()
    {
        var standard = Md3Scheme.FromSeed(0xFF6750A4, isDark: false, DynamicSchemeVariant.TonalSpot, 0.0);
        var high = Md3Scheme.FromSeed(0xFF6750A4, isDark: false, DynamicSchemeVariant.TonalSpot, 1.0);

        Ratio(high.Primary, high.OnPrimary).Should().BeGreaterThanOrEqualTo(Ratio(standard.Primary, standard.OnPrimary));
        Ratio(high.OnSurface, high.Surface).Should().BeGreaterThanOrEqualTo(4.5);
    }

    [Fact]
    public void Contrast_Levels_Change_Scheme_Output()
    {
        var reduced = Md3Scheme.FromSeed(0xFF6750A4, isDark: false, DynamicSchemeVariant.TonalSpot, -1.0);
        var high = Md3Scheme.FromSeed(0xFF6750A4, isDark: false, DynamicSchemeVariant.TonalSpot, 1.0);

        reduced.Should().NotBe(high);
        Ratio(high.OnSurface, high.Surface).Should().BeGreaterThan(Ratio(reduced.OnSurface, reduced.Surface));
    }

    [Fact]
    public void Monochrome_Variant_Produces_Achromatic_Primary_Secondary_Tertiary()
    {
        var scheme = Md3Scheme.FromSeed(0xFF1E6FD9, isDark: false, DynamicSchemeVariant.Monochrome, 0.0);

        HctColor.FromArgb(scheme.Primary).Chroma.Should().BeApproximately(0.0, 2.5);
        HctColor.FromArgb(scheme.Secondary).Chroma.Should().BeApproximately(0.0, 2.5);
        HctColor.FromArgb(scheme.Tertiary).Chroma.Should().BeApproximately(0.0, 2.5);
    }

    [Fact]
    public void Appearance_Settings_Default_To_TonalSpot_Standard_Contrast()
    {
        var settings = new AppearanceSettings();

        settings.SchemeVariant.Should().Be(DynamicSchemeVariant.TonalSpot);
        settings.ContrastLevel.Should().Be(ThemeContrastLevel.Standard);
        ThemeContrastLevel.Reduced.ToContrastLevel().Should().Be(-1.0);
        ThemeContrastLevel.Standard.ToContrastLevel().Should().Be(0.0);
        ThemeContrastLevel.Medium.ToContrastLevel().Should().Be(0.5);
        ThemeContrastLevel.High.ToContrastLevel().Should().Be(1.0);
    }

    [Fact]
    public void Tonal_Palette_Tone_Matches_Requested_Lstar_Within_Quantization()
    {
        var palette = TonalPalette.Of(250.0, 36.0);

        foreach (var tone in new[] { 10, 20, 30, 40, 50, 60, 70, 80, 90, 95, 98 })
        {
            var argb = palette.Get(tone);
            HctColor.FromArgb(argb).Tone.Should().BeApproximately(tone, 0.3, $"tone {tone}");
        }
    }

    [Fact]
    public void In_Gamut_Request_Preserves_Hue_And_Chroma()
    {
        var argb = HctColor.SolveArgb(250.0, 36.0, 50.0);
        var hct = HctColor.FromArgb(argb);

        HueDistance(hct.Hue, 250.0).Should().BeLessThan(1.0);
        hct.Chroma.Should().BeApproximately(36.0, 0.6);
    }

    [Fact]
    public void Tonal_Palette_Is_Cached_Per_Tone()
    {
        var palette = TonalPalette.Of(301.0, 36.0);

        palette.Get(40).Should().Be(palette.Get(40));
    }

    private static double Ratio(uint foreground, uint background)
    {
        static double Luminance(uint argb)
        {
            static double Channel(uint value)
            {
                var normalized = value / 255.0;
                return normalized <= 0.04045 ? normalized / 12.92 : Math.Pow((normalized + 0.055) / 1.055, 2.4);
            }

            return (0.2126 * Channel((argb >> 16) & 0xFF))
                + (0.7152 * Channel((argb >> 8) & 0xFF))
                + (0.0722 * Channel(argb & 0xFF));
        }

        var lighter = Math.Max(Luminance(foreground), Luminance(background));
        var darker = Math.Min(Luminance(foreground), Luminance(background));
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double HueDistance(double a, double b)
    {
        var delta = Math.Abs(a - b) % 360.0;
        return delta > 180.0 ? 360.0 - delta : delta;
    }
}
