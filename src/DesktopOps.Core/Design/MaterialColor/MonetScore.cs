namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>官方 Score 的结果；<see cref="UsedFallback"/> 表示没有合格候选、返回了默认蓝。</summary>
/// <param name="Colors">按适合度从高到低排列的种子候选。</param>
/// <param name="UsedFallback">是否退回到 fallbackColorARGB。</param>
public readonly record struct MonetScoreResult(IReadOnlyList<uint> Colors, bool UsedFallback);

/// <summary>
/// 官方 Score（Copyright 2021 Google LLC，Apache-2.0）的移植：
/// 按 ±14° 邻域色相人口占比与 HCT 彩度打分，并强制输出色相间隔（90°→15° 递减），
/// 选出适合作为 UI 主题种子的颜色。
/// </summary>
public static class MonetScore
{
    public const uint FallbackColor = 0xFF4285F4u;
    public const double TargetChroma = 48.0;
    public const double WeightProportion = 0.7;
    public const double WeightChromaAbove = 0.3;
    public const double WeightChromaBelow = 0.1;
    public const double CutoffChroma = 5.0;
    public const double CutoffExcitedProportion = 0.01;

    /// <summary>对“颜色→人口”映射打分排序；输入顺序需保持插入顺序（与官方 Map 一致）。</summary>
    /// <param name="colorsToPopulation">量化后的颜色与人口计数。</param>
    /// <param name="desired">期望返回的候选数量。</param>
    /// <param name="filter">是否过滤低彩度/低占比颜色。</param>
    /// <param name="fallbackColorArgb">无合格候选时的回退色。</param>
    public static MonetScoreResult Score(
        IReadOnlyList<QuantizedColor> colorsToPopulation,
        int desired = 4,
        bool filter = true,
        uint fallbackColorArgb = FallbackColor)
    {
        ArgumentNullException.ThrowIfNull(colorsToPopulation);

        var colorsHct = new (HctColor Hct, uint Argb)[colorsToPopulation.Count];
        var huePopulation = new double[360];
        var populationSum = 0.0;
        for (var i = 0; i < colorsToPopulation.Count; i++)
        {
            var entry = colorsToPopulation[i];
            var hct = HctColor.FromArgb(entry.Argb);
            colorsHct[i] = (hct, entry.Argb);
            var hue = (int)Math.Floor(hct.Hue);
            if (hue >= 0 && hue < 360)
            {
                huePopulation[hue] += entry.Count;
            }

            populationSum += entry.Count;
        }

        var hueExcitedProportions = new double[360];
        for (var hue = 0; hue < 360; hue++)
        {
            var proportion = populationSum == 0 ? 0 : huePopulation[hue] / populationSum;
            for (var i = hue - 14; i < hue + 16; i++)
            {
                var neighborHue = MaterialMath.SanitizeDegreesInt(i);
                hueExcitedProportions[neighborHue] += proportion;
            }
        }

        var scored = new List<(HctColor Hct, uint Argb, double Score, int Index)>(colorsHct.Length);
        for (var index = 0; index < colorsHct.Length; index++)
        {
            var (hct, argb) = colorsHct[index];
            var hue = MaterialMath.SanitizeDegreesInt((int)MaterialMath.RoundHalfUp(hct.Hue));
            var proportion = hueExcitedProportions[hue];
            if (filter && (hct.Chroma < CutoffChroma || proportion <= CutoffExcitedProportion))
            {
                continue;
            }

            var proportionScore = proportion * 100.0 * WeightProportion;
            var chromaWeight = hct.Chroma < TargetChroma ? WeightChromaBelow : WeightChromaAbove;
            var chromaScore = (hct.Chroma - TargetChroma) * chromaWeight;
            scored.Add((hct, argb, proportionScore + chromaScore, index));
        }

        var ordered = scored
            .OrderByDescending(static entry => entry.Score)
            .ThenBy(static entry => entry.Index)
            .ToList();

        var chosen = new List<(HctColor Hct, uint Argb)>();
        for (var differenceDegrees = 90; differenceDegrees >= 15; differenceDegrees--)
        {
            chosen.Clear();
            foreach (var entry in ordered)
            {
                var duplicateHue = chosen.Any(
                    chosenEntry => MaterialMath.DifferenceDegrees(entry.Hct.Hue, chosenEntry.Hct.Hue) < differenceDegrees);
                if (!duplicateHue)
                {
                    chosen.Add((entry.Hct, entry.Argb));
                }

                if (chosen.Count >= desired)
                {
                    break;
                }
            }

            if (chosen.Count >= desired)
            {
                break;
            }
        }

        if (chosen.Count == 0)
        {
            return new MonetScoreResult([fallbackColorArgb], UsedFallback: true);
        }

        var colors = new List<uint>(chosen.Count);
        foreach (var entry in chosen)
        {
            colors.Add(entry.Argb);
        }

        return new MonetScoreResult(colors, UsedFallback: false);
    }
}
