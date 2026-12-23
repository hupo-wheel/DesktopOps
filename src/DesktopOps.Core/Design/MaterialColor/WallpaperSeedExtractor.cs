namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// 从壁纸采样像素中挑选一个用于生成 MD3 方案的种子色。
/// 采用简化的 Material Score 思路：过滤近灰/过暗/过亮像素，按彩度与明度适中性打分。
/// </summary>
public static class WallpaperSeedExtractor
{
    private const double MinChroma = 10.0;
    private const double MinTone = 15.0;
    private const double MaxTone = 92.0;
    private const double IdealTone = 60.0;

    /// <summary>从 ARGB 像素中选出最有代表性的种子色；没有合格像素时返回 null。</summary>
    /// <param name="pixelsArgb">采样像素（0xAARRGGBB，忽略透明像素）。</param>
    /// <returns>不透明种子色；无法提取时为 null。</returns>
    public static uint? ExtractSeed(ReadOnlySpan<uint> pixelsArgb)
    {
        uint? best = null;
        var bestScore = 0.0;

        foreach (var pixel in pixelsArgb)
        {
            if ((pixel >> 24) == 0)
            {
                continue;
            }

            var opaque = 0xFF000000u | (pixel & 0x00FFFFFFu);
            var hct = HctColor.FromArgb(opaque);
            if (hct.Chroma < MinChroma || hct.Tone < MinTone || hct.Tone > MaxTone)
            {
                continue;
            }

            var toneWeight = 1.0 - Math.Abs(hct.Tone - IdealTone) / 60.0;
            if (toneWeight < 0.35)
            {
                toneWeight = 0.35;
            }

            var score = hct.Chroma * toneWeight;
            if (score > bestScore)
            {
                bestScore = score;
                best = opaque;
            }
        }

        return best;
    }
}
