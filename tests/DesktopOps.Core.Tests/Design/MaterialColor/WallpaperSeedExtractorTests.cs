using DesktopOps.Core.Design.MaterialColor;
using DesktopOps.Core.Settings;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Design.MaterialColor;

public sealed class WallpaperSeedExtractorTests
{
    [Fact]
    public void ExtractSeed_Returns_Null_For_Grayscale_Or_Empty()
    {
        WallpaperSeedExtractor.ExtractSeed([]).Should().BeNull();
        WallpaperSeedExtractor.ExtractSeed([0xFF808080u, 0xFFFFFFFFu, 0xFF000000u]).Should().BeNull();
    }

    [Fact]
    public void ExtractSeed_Ignores_Transparent_Pixels()
    {
        WallpaperSeedExtractor.ExtractSeed([0x00FF0000u]).Should().BeNull();
    }

    [Fact]
    public void ExtractSeed_Prefers_More_Chromatic_Color()
    {
        var muted = 0xFF7A8A9Au;
        var vivid = 0xFF1E6FD9u;

        var seed = WallpaperSeedExtractor.ExtractSeed([muted, vivid, 0xFF9A9A9Au]);

        seed.Should().Be(vivid);
        (seed!.Value >> 24).Should().Be(0xFF);
    }

    [Fact]
    public void ExtractSeed_Is_Deterministic()
    {
        uint[] pixels = [0xFF2E7D32u, 0xFF1565C0u, 0xFF6A1B9Au, 0xFFEF6C00u];

        var first = WallpaperSeedExtractor.ExtractSeed(pixels);
        var second = WallpaperSeedExtractor.ExtractSeed(pixels);

        first.Should().NotBeNull();
        second.Should().Be(first);
    }

    [Fact]
    public void ExtractSeed_Rejects_Too_Dark_Or_Too_Bright()
    {
        WallpaperSeedExtractor.ExtractSeed([0xFF050505u, 0xFFFAFAFAu]).Should().BeNull();
    }

    [Fact]
    public void RankKeyColors_Returns_Ranked_Opaque_Candidates()
    {
        uint[] pixels = [0xFF6750A4u, 0xFF6750A4u, 0xFF6750A4u, 0xFFEF6C00u, 0xFF00639Bu];

        var ranked = WallpaperSeedExtractor.RankKeyColors(pixels);

        ranked.Should().NotBeEmpty();
        ranked.Should().OnlyContain(color => (color >> 24) == 0xFF);
        ranked[0].Should().Be(0xFF6750A4u);
    }

    [Fact]
    public void ResolveSeed_Falls_Back_In_Order_For_Wallpaper_Source()
    {
        var settings = new AppearanceSettings { PaletteSource = ThemePaletteSource.Wallpaper };

        Md3AppearanceResolver.ResolveSeed(settings, 0xFF112233u, 0xFF445566u).Should().Be(0xFF112233u);
        Md3AppearanceResolver.ResolveSeed(settings, null, 0xFF445566u).Should().Be(0xFF445566u);
        Md3AppearanceResolver.ResolveSeed(settings, null, null).Should().Be(Md3Tokens.DefaultSeed);
    }

    [Fact]
    public void ResolveSeed_Uses_System_Accent_Or_Default()
    {
        var settings = new AppearanceSettings { PaletteSource = ThemePaletteSource.SystemAccent };

        Md3AppearanceResolver.ResolveSeed(settings, 0xFF112233u, 0xFF445566u).Should().Be(0xFF445566u);
        Md3AppearanceResolver.ResolveSeed(settings, 0xFF112233u, null).Should().Be(Md3Tokens.DefaultSeed);
    }

    [Fact]
    public void ResolveSeed_Forces_Opaque_Custom_Seed()
    {
        var settings = new AppearanceSettings
        {
            PaletteSource = ThemePaletteSource.CustomSeed,
            CustomSeedArgb = 0x00112233u
        };

        Md3AppearanceResolver.ResolveSeed(settings, null, null).Should().Be(0xFF112233u);
    }
}
