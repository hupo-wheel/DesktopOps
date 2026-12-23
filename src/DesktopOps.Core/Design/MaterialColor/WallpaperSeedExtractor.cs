namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// 从壁纸采样像素中挑选用于生成 MD3 方案的种子色。
/// 官方莫奈（Monet）管线：QuantizerCelebi 量化 → Score 打分排序取首个候选。
/// </summary>
public static class WallpaperSeedExtractor
{
    /// <summary>从 ARGB 像素中选出最有代表性的种子色；没有合格像素时返回 null。</summary>
    /// <param name="pixelsArgb">采样像素（0xAARRGGBB，忽略非不透明像素）。</param>
    /// <returns>不透明种子色；无法提取时为 null。</returns>
    public static uint? ExtractSeed(ReadOnlySpan<uint> pixelsArgb)
    {
        var ranked = RankKeyColors(pixelsArgb);
        return ranked.Count == 0 ? null : ranked[0];
    }

    /// <summary>按 Score 适合度从高到低返回最多 <paramref name="desired"/> 个种子候选。</summary>
    /// <param name="pixelsArgb">采样像素（0xAARRGGBB，忽略非不透明像素）。</param>
    /// <param name="desired">候选数量。</param>
    public static IReadOnlyList<uint> RankKeyColors(ReadOnlySpan<uint> pixelsArgb, int desired = 4)
    {
        var opaque = new List<uint>(pixelsArgb.Length);
        foreach (var pixel in pixelsArgb)
        {
            if ((pixel >> 24) == 0xFF)
            {
                opaque.Add(pixel);
            }
        }

        if (opaque.Count == 0 || desired <= 0)
        {
            return [];
        }

        var quantized = CelebiQuantizer.Quantize(opaque.ToArray());
        var scored = MonetScore.Score(quantized, desired);
        return scored.UsedFallback ? [] : scored.Colors;
    }
}
