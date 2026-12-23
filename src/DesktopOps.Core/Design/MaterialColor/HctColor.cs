namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// HCT 颜色坐标：色相（CAM16）、彩度（CAM16）、明度（L*）。
/// </summary>
public readonly record struct HctColor(double Hue, double Chroma, double Tone)
{
    public static HctColor FromArgb(uint argb)
    {
        var cam = Cam16.FromArgb(argb);
        return new HctColor(cam.Hue, cam.Chroma, ColorUtils.LstarFromArgb(argb));
    }

    /// <summary>按 HCT 坐标求解 sRGB 颜色；彩度超出色域时收敛到该色相/明度下的最大可用彩度。</summary>
    public static uint SolveArgb(double hue, double chroma, double tone)
        => HctSolver.SolveToInt(hue, chroma, tone);

    /// <summary>从 HCT 坐标构造（不经过 sRGB）。</summary>
    public static HctColor FromHct(double hue, double chroma, double tone) => new(hue, chroma, tone);

    /// <summary>求解为不透明 ARGB。</summary>
    public uint ToArgb() => SolveArgb(Hue, Chroma, Tone);
}
