using System.Collections.Concurrent;

namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// 固定色相/彩度的色调板：tone(0..100) → ARGB。
/// </summary>
public sealed class TonalPalette
{
    private readonly ConcurrentDictionary<double, uint> _cache = new();

    private TonalPalette(double hue, double chroma)
    {
        Hue = hue;
        Chroma = chroma;
    }

    public double Hue { get; }

    public double Chroma { get; }

    public static TonalPalette Of(double hue, double chroma) => new(hue, chroma);

    public static TonalPalette FromArgb(uint argb)
    {
        var hct = HctColor.FromArgb(argb);
        return new TonalPalette(hct.Hue, hct.Chroma);
    }

    public uint Get(double tone)
        => _cache.GetOrAdd(tone, t => HctColor.SolveArgb(Hue, Chroma, t));
}
