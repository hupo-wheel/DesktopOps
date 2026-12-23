namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// 从壁纸采样像素中挑选一个用于生成 MD3 方案的种子色。
/// 轻量版莫奈（Monet）管线：CIELAB 加权 k-means 量化出主色簇，再按人口占比 + HCT 彩度/明度打分选种。
/// </summary>
public static class WallpaperSeedExtractor
{
    /// <summary>从 ARGB 像素中选出最有代表性的种子色；没有合格像素时返回 null。</summary>
    /// <param name="pixelsArgb">采样像素（0xAARRGGBB，忽略透明像素）。</param>
    /// <returns>不透明种子色；无法提取时为 null。</returns>
    public static uint? ExtractSeed(ReadOnlySpan<uint> pixelsArgb)
    {
        var clusters = WallpaperColorQuantizer.Quantize(pixelsArgb);
        return clusters.Count == 0 ? null : MonetSeedScorer.SelectSeed(clusters);
    }
}
