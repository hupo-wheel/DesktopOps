using DesktopOps.Core.Design.MaterialColor;

namespace DesktopOps.Core.Tests.Design.MaterialColor;

/// <summary>
/// 官方 hct_test.ts 测试向量的移植，校验 CAM16/HCT 内核口径。
/// </summary>
public sealed class HctEngineTests
{
    [Theory]
    [InlineData(0xFFFF0000, 27.408, 113.358)]
    [InlineData(0xFF00FF00, 142.140, 108.410)]
    [InlineData(0xFF0000FF, 282.788, 87.231)]
    [InlineData(0xFFFFFFFF, 209.492, 2.869)]
    [InlineData(0xFF000000, 0.0, 0.0)]
    public void Cam16_Vectors_Match_Official(uint argb, double expectedHue, double expectedChroma)
    {
        var hct = HctColor.FromArgb(argb);

        Assert.Equal(expectedHue, hct.Hue, 2);
        Assert.Equal(expectedChroma, hct.Chroma, 2);
    }

    [Theory]
    [InlineData(0xFF00FF00, 142.139, 108.410, 87.737)]
    [InlineData(0xFF0000FF, 282.788, 87.230, 32.302)]
    public void Argb_To_Hct_Vectors_Match_Official(
        uint argb, double expectedHue, double expectedChroma, double expectedTone)
    {
        var hct = HctColor.FromArgb(argb);

        Assert.Equal(expectedHue, hct.Hue, 1);
        Assert.Equal(expectedChroma, hct.Chroma, 1);
        Assert.Equal(expectedTone, hct.Tone, 1);
    }

    [Fact]
    public void Solve_Blue_Tone90_Matches_Official()
    {
        var argb = HctColor.SolveArgb(282.788, 87.230, 90.0);
        var hct = HctColor.FromArgb(argb);

        Assert.Equal(282.239, hct.Hue, 1);
        Assert.Equal(19.144, hct.Chroma, 1);
        Assert.Equal(90.035, hct.Tone, 1);
    }

    [Fact]
    public void CamSolver_Returns_Sufficiently_Close_Color_Across_Space()
    {
        var failures = new List<string>();
        for (var hue = 15; hue < 360; hue += 30)
        {
            for (var chroma = 0; chroma <= 100; chroma += 10)
            {
                for (var tone = 20; tone <= 80; tone += 10)
                {
                    var argb = HctColor.SolveArgb(hue, chroma, tone);
                    var hct = HctColor.FromArgb(argb);

                    if (chroma > 0 && HueDistance(hct.Hue, hue) > 4.0)
                    {
                        failures.Add($"hue({hue},{chroma},{tone}): got {hct.Hue:F2}");
                    }

                    if (hct.Chroma < 0 || hct.Chroma > chroma + 2.5)
                    {
                        failures.Add($"chroma({hue},{chroma},{tone}): got {hct.Chroma:F2}");
                    }

                    if (hct.Chroma < chroma - 2.5 && !IsOnBoundary(argb))
                    {
                        failures.Add($"boundary({hue},{chroma},{tone}): {argb:X8}");
                    }

                    if (Math.Abs(hct.Tone - tone) > 0.5)
                    {
                        failures.Add($"tone({hue},{chroma},{tone}): got {hct.Tone:F2}");
                    }
                }
            }
        }

        Assert.Empty(failures);
    }

    [Fact]
    public void Extreme_Tones_Fall_Back_To_Grayscale()
    {
        Assert.Equal(0xFF000000, HctColor.SolveArgb(250.0, 40.0, 0.0));
        Assert.Equal(0xFFFFFFFF, HctColor.SolveArgb(250.0, 40.0, 100.0));
    }

    private static bool IsOnBoundary(uint argb)
        => ((argb >> 16) & 0xFF) is 0 or 255
           || ((argb >> 8) & 0xFF) is 0 or 255
           || (argb & 0xFF) is 0 or 255;

    private static double HueDistance(double a, double b)
    {
        var delta = Math.Abs(a - b) % 360.0;
        return delta > 180.0 ? 360.0 - delta : delta;
    }
}
