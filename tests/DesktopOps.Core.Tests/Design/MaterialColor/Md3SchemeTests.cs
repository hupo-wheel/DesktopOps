using DesktopOps.Core.Design.MaterialColor;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Design.MaterialColor;

public sealed class Md3SchemeTests
{
    private const uint BaselineSeed = 0xFF6750A4;

    [Fact]
    public void Light_Scheme_Of_Baseline_Seed_Matches_Official_TonalSpot_Baseline()
    {
        var scheme = Md3Scheme.FromSeed(BaselineSeed, isDark: false);

        var mismatches = CollectMismatches(scheme, new (string Role, uint Expected)[]
        {
            ("Primary", 0xFF65558F),
            ("OnPrimary", 0xFFFFFFFF),
            ("PrimaryContainer", 0xFFE9DDFF),
            ("OnPrimaryContainer", 0xFF201047),
            ("Secondary", 0xFF625B71),
            ("OnSecondary", 0xFFFFFFFF),
            ("SecondaryContainer", 0xFFE8DEF8),
            ("OnSecondaryContainer", 0xFF1E192B),
            ("Tertiary", 0xFF7E5260),
            ("OnTertiary", 0xFFFFFFFF),
            ("TertiaryContainer", 0xFFFFD9E3),
            ("OnTertiaryContainer", 0xFF31101D),
            ("Error", 0xFFBA1A1A),
            ("OnError", 0xFFFFFFFF),
            ("ErrorContainer", 0xFFFFDAD6),
            ("OnErrorContainer", 0xFF410002),
            ("Background", 0xFFFDF7FF),
            ("OnBackground", 0xFF1D1B20),
            ("Surface", 0xFFFDF7FF),
            ("OnSurface", 0xFF1D1B20),
            ("SurfaceVariant", 0xFFE7E0EB),
            ("OnSurfaceVariant", 0xFF49454E),
            ("Outline", 0xFF7A757F),
            ("OutlineVariant", 0xFFCAC4CF),
            ("InverseSurface", 0xFF322F35),
            ("InverseOnSurface", 0xFFF5EFF7),
            ("InversePrimary", 0xFFCFBDFE),
            ("Scrim", 0xFF000000),
            ("Shadow", 0xFF000000),
            ("SurfaceDim", 0xFFDED8E0),
            ("SurfaceBright", 0xFFFDF7FF),
            ("SurfaceContainerLowest", 0xFFFFFFFF),
            ("SurfaceContainerLow", 0xFFF8F2FA),
            ("SurfaceContainer", 0xFFF2ECF4),
            ("SurfaceContainerHigh", 0xFFECE6EE),
            ("SurfaceContainerHighest", 0xFFE6E0E9),
        });

        mismatches.Should().BeEmpty();
    }

    [Fact]
    public void Dark_Scheme_Of_Baseline_Seed_Matches_Official_TonalSpot_Baseline()
    {
        var scheme = Md3Scheme.FromSeed(BaselineSeed, isDark: true);

        var mismatches = CollectMismatches(scheme, new (string Role, uint Expected)[]
        {
            ("Primary", 0xFFCFBDFE),
            ("OnPrimary", 0xFF36275D),
            ("PrimaryContainer", 0xFF4D3D75),
            ("OnPrimaryContainer", 0xFFE9DDFF),
            ("Secondary", 0xFFCBC2DB),
            ("OnSecondary", 0xFF332D41),
            ("SecondaryContainer", 0xFF4A4458),
            ("OnSecondaryContainer", 0xFFE8DEF8),
            ("Tertiary", 0xFFEFB8C8),
            ("OnTertiary", 0xFF4A2532),
            ("TertiaryContainer", 0xFF633B48),
            ("OnTertiaryContainer", 0xFFFFD9E3),
            ("Error", 0xFFFFB4AB),
            ("OnError", 0xFF690005),
            ("ErrorContainer", 0xFF93000A),
            ("OnErrorContainer", 0xFFFFDAD6),
            ("Background", 0xFF141218),
            ("OnBackground", 0xFFE6E0E9),
            ("Surface", 0xFF141218),
            ("OnSurface", 0xFFE6E0E9),
            ("SurfaceVariant", 0xFF49454E),
            ("OnSurfaceVariant", 0xFFCAC4CF),
            ("Outline", 0xFF948F99),
            ("OutlineVariant", 0xFF49454E),
            ("InverseSurface", 0xFFE6E0E9),
            ("InverseOnSurface", 0xFF322F35),
            ("InversePrimary", 0xFF65558F),
            ("Scrim", 0xFF000000),
            ("Shadow", 0xFF000000),
            ("SurfaceDim", 0xFF141218),
            ("SurfaceBright", 0xFF3B383E),
            ("SurfaceContainerLowest", 0xFF0F0D13),
            ("SurfaceContainerLow", 0xFF1D1B20),
            ("SurfaceContainer", 0xFF211F24),
            ("SurfaceContainerHigh", 0xFF2B292F),
            ("SurfaceContainerHighest", 0xFF36343A),
        });

        mismatches.Should().BeEmpty();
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
        var light = Md3Scheme.FromSeed(0xFF00639B, isDark: false);
        var dark = Md3Scheme.FromSeed(0xFF00639B, isDark: true);

        foreach (var scheme in new[] { light, dark })
        {
            foreach (var color in AllRoles(scheme))
            {
                (color >> 24).Should().Be(0xFF);
            }
        }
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

    private static List<string> CollectMismatches(
        Md3Scheme scheme, (string Role, uint Expected)[] expected)
    {
        var actual = new Dictionary<string, uint>(StringComparer.Ordinal)
        {
            ["Primary"] = scheme.Primary,
            ["OnPrimary"] = scheme.OnPrimary,
            ["PrimaryContainer"] = scheme.PrimaryContainer,
            ["OnPrimaryContainer"] = scheme.OnPrimaryContainer,
            ["Secondary"] = scheme.Secondary,
            ["OnSecondary"] = scheme.OnSecondary,
            ["SecondaryContainer"] = scheme.SecondaryContainer,
            ["OnSecondaryContainer"] = scheme.OnSecondaryContainer,
            ["Tertiary"] = scheme.Tertiary,
            ["OnTertiary"] = scheme.OnTertiary,
            ["TertiaryContainer"] = scheme.TertiaryContainer,
            ["OnTertiaryContainer"] = scheme.OnTertiaryContainer,
            ["Error"] = scheme.Error,
            ["OnError"] = scheme.OnError,
            ["ErrorContainer"] = scheme.ErrorContainer,
            ["OnErrorContainer"] = scheme.OnErrorContainer,
            ["Background"] = scheme.Background,
            ["OnBackground"] = scheme.OnBackground,
            ["Surface"] = scheme.Surface,
            ["OnSurface"] = scheme.OnSurface,
            ["SurfaceVariant"] = scheme.SurfaceVariant,
            ["OnSurfaceVariant"] = scheme.OnSurfaceVariant,
            ["Outline"] = scheme.Outline,
            ["OutlineVariant"] = scheme.OutlineVariant,
            ["InverseSurface"] = scheme.InverseSurface,
            ["InverseOnSurface"] = scheme.InverseOnSurface,
            ["InversePrimary"] = scheme.InversePrimary,
            ["Scrim"] = scheme.Scrim,
            ["Shadow"] = scheme.Shadow,
            ["SurfaceDim"] = scheme.SurfaceDim,
            ["SurfaceBright"] = scheme.SurfaceBright,
            ["SurfaceContainerLowest"] = scheme.SurfaceContainerLowest,
            ["SurfaceContainerLow"] = scheme.SurfaceContainerLow,
            ["SurfaceContainer"] = scheme.SurfaceContainer,
            ["SurfaceContainerHigh"] = scheme.SurfaceContainerHigh,
            ["SurfaceContainerHighest"] = scheme.SurfaceContainerHighest,
        };

        return expected
            .Select(entry => (entry.Role, Actual: actual[entry.Role], entry.Expected))
            .Where(x => x.Actual != x.Expected)
            .Select(x => $"{x.Role}: expected {x.Expected:X8}, got {x.Actual:X8}")
            .ToList();
    }

    private static IEnumerable<uint> AllRoles(Md3Scheme s)
    {
        yield return s.Primary;
        yield return s.OnPrimary;
        yield return s.PrimaryContainer;
        yield return s.OnPrimaryContainer;
        yield return s.Secondary;
        yield return s.OnSecondary;
        yield return s.SecondaryContainer;
        yield return s.OnSecondaryContainer;
        yield return s.Tertiary;
        yield return s.OnTertiary;
        yield return s.TertiaryContainer;
        yield return s.OnTertiaryContainer;
        yield return s.Error;
        yield return s.OnError;
        yield return s.ErrorContainer;
        yield return s.OnErrorContainer;
        yield return s.Background;
        yield return s.OnBackground;
        yield return s.Surface;
        yield return s.OnSurface;
        yield return s.SurfaceVariant;
        yield return s.OnSurfaceVariant;
        yield return s.Outline;
        yield return s.OutlineVariant;
        yield return s.InverseSurface;
        yield return s.InverseOnSurface;
        yield return s.InversePrimary;
        yield return s.Scrim;
        yield return s.Shadow;
        yield return s.SurfaceDim;
        yield return s.SurfaceBright;
        yield return s.SurfaceContainerLowest;
        yield return s.SurfaceContainerLow;
        yield return s.SurfaceContainer;
        yield return s.SurfaceContainerHigh;
        yield return s.SurfaceContainerHighest;
    }

    private static double HueDistance(double a, double b)
    {
        var delta = Math.Abs(a - b) % 360.0;
        return delta > 180.0 ? 360.0 - delta : delta;
    }
}
