namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// 莫奈（Monet）风格种子色打分器：对量化出的壁纸主色簇按
/// 人口占比（占比越高越有代表性）、HCT 彩度（高彩度优先并饱和衰减）、
/// HCT 明度（中高明度为宜，过暗/过亮淘汰）综合打分，选出最佳种子色。
/// </summary>
public static class MonetSeedScorer
{
    private const double MinChroma = 10.0;
    private const double MinTone = 15.0;
    private const double MaxTone = 92.0;
    private const double IdealTone = 58.0;
    private const double ToneFalloff = 45.0;
    private const double ChromaHalfSaturation = 24.0;

    /// <summary>从主色簇中挑选种子色；没有合格候选时返回 null。</summary>
    /// <param name="clusters">量化后的主色簇（可乱序）。</param>
    /// <returns>不透明种子色；无法选出时为 null。</returns>
    public static uint? SelectSeed(IReadOnlyList<WallpaperCluster> clusters)
    {
        ArgumentNullException.ThrowIfNull(clusters);

        WallpaperCluster? best = null;
        var bestScore = 0.0;
        foreach (var cluster in clusters)
        {
            var score = Score(cluster);
            if (score <= 0)
            {
                continue;
            }

            // 同分时保留占比更高的候选，保证确定性。
            if (score > bestScore
                || (score == bestScore && best is { } current && cluster.PopulationShare > current.PopulationShare))
            {
                bestScore = score;
                best = cluster;
            }
        }

        return best?.Argb;
    }

    /// <summary>单个候选簇的得分；不合格（近灰/过暗/过亮/无占比）时返回 0。</summary>
    public static double Score(WallpaperCluster cluster)
    {
        if (cluster.PopulationShare <= 0
            || cluster.Hct.Chroma < MinChroma
            || cluster.Hct.Tone < MinTone
            || cluster.Hct.Tone > MaxTone)
        {
            return 0;
        }

        var chromaTerm = cluster.Hct.Chroma / (cluster.Hct.Chroma + ChromaHalfSaturation);
        var toneTerm = Math.Clamp(1.0 - (Math.Abs(cluster.Hct.Tone - IdealTone) / ToneFalloff), 0.25, 1.0);
        var populationTerm = Math.Sqrt(cluster.PopulationShare);
        return chromaTerm * toneTerm * populationTerm;
    }
}
