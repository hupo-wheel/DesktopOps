namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>量化结果：颜色与像素计数（保持插入顺序）。</summary>
/// <param name="Argb">0xAARRGGBB。</param>
/// <param name="Count">像素计数。</param>
public readonly record struct QuantizedColor(uint Argb, int Count);

/// <summary>
/// 官方 QuantizerWsmeans（Copyright 2021 Google LLC，Apache-2.0）的移植：
/// 以 Wu 输出为初始中心的加权平方均值 k-means，带三角不等式剪枝。
/// 随机初始化使用 <see cref="DeterministicRandom"/>，结果与黄金向量一致。
/// </summary>
internal static class WsmeansQuantizer
{
    private const int MaxIterations = 10;
    private const double MinMovementDistance = 3.0;

    public static IReadOnlyList<QuantizedColor> Quantize(
        ReadOnlySpan<uint> inputPixels, IReadOnlyList<uint> startingClusters, int maxColors)
    {
        var pixelToCount = new Dictionary<uint, int>();
        var pixels = new List<uint>();
        var points = new List<LabPoint>();
        foreach (var inputPixel in inputPixels)
        {
            if (pixelToCount.TryGetValue(inputPixel, out var pixelCount))
            {
                pixelToCount[inputPixel] = pixelCount + 1;
            }
            else
            {
                pixels.Add(inputPixel);
                points.Add(LabPoint.FromArgb(inputPixel));
                pixelToCount[inputPixel] = 1;
            }
        }

        var pointCount = pixels.Count;
        var counts = new int[pointCount];
        for (var i = 0; i < pointCount; i++)
        {
            counts[i] = pixelToCount[pixels[i]];
        }

        var clusterCount = Math.Min(maxColors, pointCount);
        if (startingClusters.Count > 0)
        {
            clusterCount = Math.Min(clusterCount, startingClusters.Count);
        }

        var clusters = new List<LabPoint>(clusterCount);
        for (var i = 0; i < startingClusters.Count; i++)
        {
            clusters.Add(LabPoint.FromArgb(startingClusters[i]));
        }

        var random = new DeterministicRandom();
        var additionalClustersNeeded = clusterCount - clusters.Count;
        if (startingClusters.Count == 0 && additionalClustersNeeded > 0)
        {
            for (var i = 0; i < additionalClustersNeeded; i++)
            {
                var l = random.NextDouble() * 100.0;
                var a = (random.NextDouble() * (100.0 - (-100.0) + 1)) + -100;
                var b = (random.NextDouble() * (100.0 - (-100.0) + 1)) + -100;
                clusters.Add(new LabPoint(l, a, b));
            }
        }

        var clusterIndices = new int[pointCount];
        for (var i = 0; i < pointCount; i++)
        {
            clusterIndices[i] = (int)Math.Floor(random.NextDouble() * clusterCount);
        }

        var distanceMatrix = new double[clusterCount, clusterCount];
        for (var i = 0; i < clusterCount; i++)
        {
            for (var j = 0; j < clusterCount; j++)
            {
                distanceMatrix[i, j] = -1.0;
            }
        }

        var pixelCountSums = new int[clusterCount];
        for (var iteration = 0; iteration < MaxIterations; iteration++)
        {
            for (var i = 0; i < clusterCount; i++)
            {
                for (var j = i + 1; j < clusterCount; j++)
                {
                    var distance = clusters[i].Distance(clusters[j]);
                    distanceMatrix[j, i] = distance;
                    distanceMatrix[i, j] = distance;
                }
            }

            var pointsMoved = 0;
            for (var i = 0; i < pointCount; i++)
            {
                var point = points[i];
                var previousClusterIndex = clusterIndices[i];
                var previousCluster = clusters[previousClusterIndex];
                var previousDistance = point.Distance(previousCluster);
                var minimumDistance = previousDistance;
                var newClusterIndex = -1;
                for (var j = 0; j < clusterCount; j++)
                {
                    if (distanceMatrix[previousClusterIndex, j] >= 4 * previousDistance)
                    {
                        continue;
                    }

                    var distance = point.Distance(clusters[j]);
                    if (distance < minimumDistance)
                    {
                        minimumDistance = distance;
                        newClusterIndex = j;
                    }
                }

                if (newClusterIndex != -1)
                {
                    var distanceChange = Math.Abs(Math.Sqrt(minimumDistance) - Math.Sqrt(previousDistance));
                    if (distanceChange > MinMovementDistance)
                    {
                        pointsMoved++;
                        clusterIndices[i] = newClusterIndex;
                    }
                }
            }

            if (pointsMoved == 0 && iteration != 0)
            {
                break;
            }

            var componentASums = new double[clusterCount];
            var componentBSums = new double[clusterCount];
            var componentCSums = new double[clusterCount];
            Array.Clear(pixelCountSums);
            for (var i = 0; i < pointCount; i++)
            {
                var clusterIndex = clusterIndices[i];
                var point = points[i];
                var count = counts[i];
                pixelCountSums[clusterIndex] += count;
                componentASums[clusterIndex] += point.L * count;
                componentBSums[clusterIndex] += point.A * count;
                componentCSums[clusterIndex] += point.B * count;
            }

            for (var i = 0; i < clusterCount; i++)
            {
                var count = pixelCountSums[i];
                if (count == 0)
                {
                    clusters[i] = new LabPoint(0.0, 0.0, 0.0);
                    continue;
                }

                clusters[i] = new LabPoint(
                    componentASums[i] / count,
                    componentBSums[i] / count,
                    componentCSums[i] / count);
            }
        }

        var result = new List<QuantizedColor>(clusterCount);
        var seen = new HashSet<uint>();
        for (var i = 0; i < clusterCount; i++)
        {
            var count = pixelCountSums[i];
            if (count == 0)
            {
                continue;
            }

            var possibleNewCluster = clusters[i].ToArgb();
            if (!seen.Add(possibleNewCluster))
            {
                continue;
            }

            result.Add(new QuantizedColor(possibleNewCluster, count));
        }

        return result;
    }

    private readonly record struct LabPoint(double L, double A, double B)
    {
        public static LabPoint FromArgb(uint argb)
        {
            var (l, a, b) = ColorUtils.LabFromArgb(argb);
            return new LabPoint(l, a, b);
        }

        public uint ToArgb() => ColorUtils.ArgbFromLab(L, A, B);

        public double Distance(LabPoint other)
        {
            var dL = L - other.L;
            var dA = A - other.A;
            var dB = B - other.B;
            return (dL * dL) + (dA * dA) + (dB * dB);
        }
    }
}
