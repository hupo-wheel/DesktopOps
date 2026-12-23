using DesktopOps.Core.Design.MaterialColor;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Design.MaterialColor;

public sealed class Md3TokensTests
{
    [Fact]
    public void Build_Contains_All_Roles_And_State_Tokens()
    {
        var tokens = Md3Tokens.Build(Md3Scheme.FromSeed(Md3Tokens.DefaultSeed, isDark: false));

        tokens.Should().ContainKey("Md3.Color.Primary");
        tokens.Should().ContainKey("Md3.Color.OnPrimaryContainer");
        tokens.Should().ContainKey("Md3.Color.SurfaceContainerHighest");
        tokens.Should().ContainKey("Md3.Color.PrimaryHover");
        tokens.Should().ContainKey("Md3.Color.SecondaryContainerPressed");
        tokens.Should().ContainKey("Md3.Color.OnSurfaceDisabled");
        tokens["Md3.Color.Transparent"].Should().Be(0x00000000u);
        tokens.Count.Should().Be(59);
    }

    [Fact]
    public void Hover_Blends_OnPrimary_Over_Primary_At_8_Percent()
    {
        // base (100, 150, 200)，overlay 白 (255,255,255)，alpha 0.08
        var result = Md3Tokens.Blend(0xFF6496C8, 0xFFFFFFFF, 0.08);

        // r=100+(255-100)*0.08=112.4→112, g=150+105*0.08=158.4→158, b=200+55*0.08=204.4→204
        result.Should().Be(0xFF709ECC);
    }

    [Fact]
    public void WithAlpha_Sets_Alpha_Channel_Only()
    {
        Md3Tokens.WithAlpha(0xFF181C20, 0.38).Should().Be(0x61181C20);
        Md3Tokens.WithAlpha(0xFF181C20, 0.08).Should().Be(0x14181C20);
        Md3Tokens.WithAlpha(0xFF181C20, 0.12).Should().Be(0x1F181C20);
    }

    [Fact]
    public void Default_Scheme_Produces_Blue_Primary_For_Both_Themes()
    {
        var light = Md3Tokens.Build(Md3Scheme.FromSeed(Md3Tokens.DefaultSeed, isDark: false));
        var dark = Md3Tokens.Build(Md3Scheme.FromSeed(Md3Tokens.DefaultSeed, isDark: true));

        light["Md3.Color.Primary"].Should().Be(0xFF2F628C);
        dark["Md3.Color.Primary"].Should().Be(0xFF9BCBFB);
    }
}
