namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>官方 DislikeAnalyzer 的移植：回避厌恶色（黄绿区间的中彩度暗色）。</summary>
internal static class DislikeAnalyzer
{
    public static bool IsDisliked(HctColor hct)
    {
        var hue = MaterialMath.RoundHalfUp(hct.Hue);
        var chroma = MaterialMath.RoundHalfUp(hct.Chroma);
        var tone = MaterialMath.RoundHalfUp(hct.Tone);
        var huePasses = hue >= 90.0 && hue <= 111.0;
        var chromaPasses = chroma > 16.0;
        var tonePasses = tone < 65.0;
        return huePasses && chromaPasses && tonePasses;
    }

    public static HctColor FixIfDisliked(HctColor hct)
        => IsDisliked(hct)
            ? HctColor.FromArgb(HctSolver.SolveToInt(hct.Hue, hct.Chroma, 70.0))
            : hct;

    public static TemperatureColor FixIfDisliked(TemperatureColor color)
    {
        if (!IsDisliked(color.Hct))
        {
            return color;
        }

        var argb = HctSolver.SolveToInt(color.Hct.Hue, color.Hct.Chroma, 70.0);
        return new TemperatureColor(HctColor.FromArgb(argb), argb);
    }
}
