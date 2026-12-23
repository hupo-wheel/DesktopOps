using DesktopOps.Core.Design.MaterialColor;
using DesktopOps.Core.Settings;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Design.MaterialColor;

public sealed class Md3AppearanceResolverTests
{
    private const uint Wallpaper = 0xFF112233;
    private const uint Accent = 0xFF445566;

    [Fact]
    public void Wallpaper_Source_Prefers_Wallpaper_Seed()
    {
        var seed = Md3AppearanceResolver.ResolveSeed(
            new AppearanceSettings { PaletteSource = ThemePaletteSource.Wallpaper }, Wallpaper, Accent);

        seed.Should().Be(Wallpaper);
    }

    [Fact]
    public void Wallpaper_Source_Falls_Back_To_System_Accent_When_Wallpaper_Missing()
    {
        var seed = Md3AppearanceResolver.ResolveSeed(
            new AppearanceSettings { PaletteSource = ThemePaletteSource.Wallpaper }, null, Accent);

        seed.Should().Be(Accent);
    }

    [Fact]
    public void Wallpaper_Source_Falls_Back_To_Default_Seed_When_All_Missing()
    {
        var seed = Md3AppearanceResolver.ResolveSeed(
            new AppearanceSettings { PaletteSource = ThemePaletteSource.Wallpaper }, null, null);

        seed.Should().Be(Md3Tokens.DefaultSeed);
    }

    [Fact]
    public void SystemAccent_Source_Ignores_Wallpaper_And_Falls_Back_To_Default()
    {
        var settings = new AppearanceSettings { PaletteSource = ThemePaletteSource.SystemAccent };

        Md3AppearanceResolver.ResolveSeed(settings, Wallpaper, Accent).Should().Be(Accent);
        Md3AppearanceResolver.ResolveSeed(settings, Wallpaper, null).Should().Be(Md3Tokens.DefaultSeed);
    }

    [Fact]
    public void CustomSeed_Source_Forces_Opaque_Alpha()
    {
        var seed = Md3AppearanceResolver.ResolveSeed(
            new AppearanceSettings { PaletteSource = ThemePaletteSource.CustomSeed, CustomSeedArgb = 0x00123456 },
            Wallpaper,
            Accent);

        seed.Should().Be(0xFF123456);
    }
}
