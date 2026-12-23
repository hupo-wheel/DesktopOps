namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>量化后的壁纸主色簇：代表色、像素占比与 HCT 坐标。</summary>
/// <param name="Argb">簇代表色（不透明 0xFFRRGGBB）。</param>
/// <param name="PopulationShare">该簇在全部不透明像素中的占比（0–1）。</param>
/// <param name="Hct">代表色的 HCT 坐标。</param>
public readonly record struct WallpaperCluster(uint Argb, double PopulationShare, HctColor Hct);

/// <summary>
/// 壁纸颜色量化：将采样像素聚合为少量主色簇（CIELAB 空间的加权 k-means）。
/// 与 Android Monet 的 Celebi/WSMeans 思路一致：先按密度选初始中心，再迭代聚类，输出按人口占比排序的候选色。
/// </summary>
public static class WallpaperColorQuantizer
{
    /// <summary>最大聚类簇数。</summary>
    public const int ClusterCount = 16;

    private const int MaxIterations = 10;
    private const double ConvergenceEpsilon = 1e-3;

    /// <summary>把 ARGB 像素聚合成主色簇（仅统计不透明像素），按占比从高到低排序。</summary>
    /// <param name="pixelsArgb">采样像素（0xAARRGGBB，忽略透明像素）。</param>
    /// <returns>主色簇列表；没有不透明像素时为空。</returns>
    public static IReadOnlyList<WallpaperCluster> Quantize(ReadOnlySpan<uint> pixelsArgb)
    {
        var counts = new Dictionary<uint, int>();
        foreach (var pixel in pixelsArgb)
        {
            if ((pixel >> 24) == 0)
            {
                continue;
            }

            var opaque = 0xFF000000u | (pixel & 0x00FFFFFFu);
            counts[opaque] = counts.TryGetValue(opaque, out var count) ? count + 1 : 1;
        }

        if (counts.Count == 0)
        {
            return [];
        }

        // 按颜色键排序，保证与哈希种子和输入顺序无关的确定性。
        var keys = counts.Keys.ToArray();
        Array.Sort(keys);
        var points = new Point[keys.Length];
        var totalWeight = 0;
        for (var i = 0; i < keys.Length; i++)
        {
            var argb = keys[i];
            var count = counts[argb];
            totalWeight += count;
            var xyz = ColorUtils.XyzFromArgb(argb);
            var lab = LabFromXyz(xyz);
            points[i] = new Point(
                argb,
                count,
                lab.L,
                lab.A,
                lab.B,
                ColorUtils.Linearized(ColorUtils.Red(argb)),
                ColorUtils.Linearized(ColorUtils.Green(argb)),
                ColorUtils.Linearized(ColorUtils.Blue(argb)));
        }

        var clusterCount = Math.Min(ClusterCount, points.Length);
        var centers = InitialCenters(points, clusterCount);
        var assignment = new int[points.Length];
        Array.Fill(assignment, -1);

        var sums = new ClusterSums[clusterCount];
        for (var iteration = 0; iteration < MaxIterations; iteration++)
        {
            var changed = Assign(points, centers, assignment);
            Array.Clear(sums);
            Accumulate(points, assignment, sums);
            var moved = UpdateCenters(centers, sums);
            if (!changed && !moved)
            {
                break;
            }
        }

        // 用最终中心重新归簇并统计，避免迭代末轮分配与中心不同步。
        Assign(points, centers, assignment);
        Array.Clear(sums);
        Accumulate(points, assignment, sums);

        var clusters = new List<WallpaperCluster>(clusterCount);
        for (var c = 0; c < clusterCount; c++)
        {
            var sum = sums[c];
            if (sum.Weight == 0)
            {
                continue;
            }

            var argb = sum.DistinctMembers == 1
                ? sum.SingleArgb
                : ColorUtils.ArgbFromRgb(
                    ColorUtils.Delinearized(sum.LinearR / sum.Weight),
                    ColorUtils.Delinearized(sum.LinearG / sum.Weight),
                    ColorUtils.Delinearized(sum.LinearB / sum.Weight));
            var opaque = 0xFF000000u | (argb & 0x00FFFFFFu);
            clusters.Add(new WallpaperCluster(
                opaque,
                sum.Weight / (double)totalWeight,
                HctColor.FromArgb(opaque)));
        }

        clusters.Sort(static (left, right) =>
        {
            var byShare = right.PopulationShare.CompareTo(left.PopulationShare);
            return byShare != 0 ? byShare : left.Argb.CompareTo(right.Argb);
        });
        return clusters;
    }

    private static Center[] InitialCenters(Point[] points, int clusterCount)
    {
        // 先在粗粒度 Lab 网格上累计人口，取人口最多的网格中心作为起始中心（对应 Monet 的密度初始化）。
        var bins = new Dictionary<(int L, int A, int B), (double Weight, double L, double A, double B)>();
        foreach (var point in points)
        {
            var key = ((int)(point.L / 10.0), (int)Math.Floor(point.A / 16.0), (int)Math.Floor(point.B / 16.0));
            bins.TryGetValue(key, out var bin);
            bin.Weight += point.Count;
            bin.L += point.L * point.Count;
            bin.A += point.A * point.Count;
            bin.B += point.B * point.Count;
            bins[key] = bin;
        }

        var centers = new List<Center>(clusterCount);
        foreach (var bin in bins.Values.OrderByDescending(static b => b.Weight))
        {
            if (centers.Count >= clusterCount)
            {
                break;
            }

            centers.Add(new Center(bin.L / bin.Weight, bin.A / bin.Weight, bin.B / bin.Weight));
        }

        // 网格不足 k 个时，用最远点法补足（确定性遍历）。
        while (centers.Count < clusterCount)
        {
            var bestIndex = -1;
            var bestDistance = -1.0;
            for (var i = 0; i < points.Length; i++)
            {
                var candidate = new Center(points[i].L, points[i].A, points[i].B);
                var nearest = double.MaxValue;
                foreach (var center in centers)
                {
                    var distance = center.SquaredDistance(candidate);
                    if (distance < nearest)
                    {
                        nearest = distance;
                    }
                }

                if (nearest > bestDistance)
                {
                    bestDistance = nearest;
                    bestIndex = i;
                }
            }

            if (bestIndex < 0 || bestDistance <= 0)
            {
                break;
            }

            centers.Add(new Center(points[bestIndex].L, points[bestIndex].A, points[bestIndex].B));
        }

        while (centers.Count < clusterCount)
        {
            centers.Add(centers[^1]);
        }

        return [.. centers];
    }

    private static bool Assign(Point[] points, Center[] centers, int[] assignment)
    {
        var changed = false;
        for (var i = 0; i < points.Length; i++)
        {
            var best = 0;
            var bestDistance = double.MaxValue;
            for (var c = 0; c < centers.Length; c++)
            {
                var dL = points[i].L - centers[c].L;
                var dA = points[i].A - centers[c].A;
                var dB = points[i].B - centers[c].B;
                var distance = (dL * dL) + (dA * dA) + (dB * dB);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = c;
                }
            }

            if (assignment[i] != best)
            {
                assignment[i] = best;
                changed = true;
            }
        }

        return changed;
    }

    private static void Accumulate(Point[] points, int[] assignment, ClusterSums[] sums)
    {
        for (var i = 0; i < points.Length; i++)
        {
            var c = assignment[i];
            if (c < 0)
            {
                continue;
            }

            ref var sum = ref sums[c];
            var weight = points[i].Count;
            sum.Weight += weight;
            sum.SumL += points[i].L * weight;
            sum.SumA += points[i].A * weight;
            sum.SumB += points[i].B * weight;
            sum.LinearR += points[i].LinearR * weight;
            sum.LinearG += points[i].LinearG * weight;
            sum.LinearB += points[i].LinearB * weight;
            sum.DistinctMembers++;
            if (sum.DistinctMembers == 1)
            {
                sum.SingleArgb = points[i].Argb;
            }
            else
            {
                sum.SingleArgb = 0;
            }
        }
    }

    private static bool UpdateCenters(Center[] centers, ClusterSums[] sums)
    {
        var moved = false;
        for (var c = 0; c < centers.Length; c++)
        {
            if (sums[c].Weight == 0)
            {
                continue;
            }

            var next = new Center(
                sums[c].SumL / sums[c].Weight,
                sums[c].SumA / sums[c].Weight,
                sums[c].SumB / sums[c].Weight);
            if (centers[c].SquaredDistance(next) > ConvergenceEpsilon)
            {
                moved = true;
            }

            centers[c] = next;
        }

        return moved;
    }

    private static (double L, double A, double B) LabFromXyz(double[] xyz)
    {
        var fx = LabF(xyz[0] / ColorUtils.WhitePointD65[0]);
        var fy = LabF(xyz[1] / ColorUtils.WhitePointD65[1]);
        var fz = LabF(xyz[2] / ColorUtils.WhitePointD65[2]);
        return ((116.0 * fy) - 16.0, 500.0 * (fx - fy), 200.0 * (fy - fz));
    }

    private static double LabF(double t)
        => t > 0.008856 ? Math.Cbrt(t) : (7.787 * t) + (16.0 / 116.0);

    private readonly record struct Point(
        uint Argb, int Count, double L, double A, double B, double LinearR, double LinearG, double LinearB);

    private readonly record struct Center(double L, double A, double B)
    {
        public double SquaredDistance(Center other)
        {
            var dL = L - other.L;
            var dA = A - other.A;
            var dB = B - other.B;
            return (dL * dL) + (dA * dA) + (dB * dB);
        }
    }

    private struct ClusterSums
    {
        public int Weight;
        public double SumL;
        public double SumA;
        public double SumB;
        public double LinearR;
        public double LinearG;
        public double LinearB;
        public int DistinctMembers;
        public uint SingleArgb;
    }
}
