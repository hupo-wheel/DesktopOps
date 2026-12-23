namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// 官方 QuantizerWu（Copyright 2021 Google LLC，Apache-2.0）的移植：
/// 5-bit 直方图 + 方差最大盒切割，输出初始聚类中心供 WSMeans 使用。
/// </summary>
internal static class WuQuantizer
{
    private const int IndexBits = 5;
    private const int SideLength = 33;
    private const int TotalSize = 35937;

    public static List<uint> Quantize(ReadOnlySpan<uint> pixels, int maxColors)
    {
        var weights = new double[TotalSize];
        var momentsR = new double[TotalSize];
        var momentsG = new double[TotalSize];
        var momentsB = new double[TotalSize];
        var moments = new double[TotalSize];

        // QuantizerMap：仅统计不透明像素（alpha == 255）。
        var counts = new Dictionary<uint, int>();
        var order = new List<uint>();
        foreach (var pixel in pixels)
        {
            if ((pixel >> 24) != 0xFF)
            {
                continue;
            }

            if (counts.TryGetValue(pixel, out var existing))
            {
                counts[pixel] = existing + 1;
            }
            else
            {
                counts[pixel] = 1;
                order.Add(pixel);
            }
        }

        foreach (var pixel in order)
        {
            var count = counts[pixel];
            var red = ColorUtils.Red(pixel);
            var green = ColorUtils.Green(pixel);
            var blue = ColorUtils.Blue(pixel);
            var bitsToRemove = 8 - IndexBits;
            var iR = (red >> bitsToRemove) + 1;
            var iG = (green >> bitsToRemove) + 1;
            var iB = (blue >> bitsToRemove) + 1;
            var index = Index(iR, iG, iB);
            weights[index] += count;
            momentsR[index] += count * red;
            momentsG[index] += count * green;
            momentsB[index] += count * blue;
            moments[index] += count * ((red * red) + (green * green) + (blue * blue));
        }

        ComputeMoments(weights, momentsR, momentsG, momentsB, moments);

        var cubes = new Box[maxColors];
        for (var i = 0; i < maxColors; i++)
        {
            cubes[i] = new Box();
        }

        var resultCount = CreateBoxes(
            cubes, weights, momentsR, momentsG, momentsB, moments, maxColors);
        return CreateResult(cubes, resultCount, weights, momentsR, momentsG, momentsB);
    }

    private static void ComputeMoments(
        double[] weights, double[] momentsR, double[] momentsG, double[] momentsB, double[] moments)
    {
        for (var r = 1; r < SideLength; r++)
        {
            var area = new double[SideLength];
            var areaR = new double[SideLength];
            var areaG = new double[SideLength];
            var areaB = new double[SideLength];
            var area2 = new double[SideLength];
            for (var g = 1; g < SideLength; g++)
            {
                double line = 0, lineR = 0, lineG = 0, lineB = 0, line2 = 0;
                for (var b = 1; b < SideLength; b++)
                {
                    var index = Index(r, g, b);
                    line += weights[index];
                    lineR += momentsR[index];
                    lineG += momentsG[index];
                    lineB += momentsB[index];
                    line2 += moments[index];
                    area[b] += line;
                    areaR[b] += lineR;
                    areaG[b] += lineG;
                    areaB[b] += lineB;
                    area2[b] += line2;
                    var previousIndex = Index(r - 1, g, b);
                    weights[index] = weights[previousIndex] + area[b];
                    momentsR[index] = momentsR[previousIndex] + areaR[b];
                    momentsG[index] = momentsG[previousIndex] + areaG[b];
                    momentsB[index] = momentsB[previousIndex] + areaB[b];
                    moments[index] = moments[previousIndex] + area2[b];
                }
            }
        }
    }

    private static int CreateBoxes(
        Box[] cubes,
        double[] weights,
        double[] momentsR,
        double[] momentsG,
        double[] momentsB,
        double[] moments,
        int maxColors)
    {
        var volumeVariance = new double[maxColors];
        cubes[0].R0 = 0;
        cubes[0].G0 = 0;
        cubes[0].B0 = 0;
        cubes[0].R1 = SideLength - 1;
        cubes[0].G1 = SideLength - 1;
        cubes[0].B1 = SideLength - 1;
        var generatedColorCount = maxColors;
        var next = 0;
        for (var i = 1; i < maxColors; i++)
        {
            if (Cut(cubes[next], cubes[i], weights, momentsR, momentsG, momentsB))
            {
                volumeVariance[next] = cubes[next].Vol > 1
                    ? Variance(cubes[next], weights, momentsR, momentsG, momentsB, moments)
                    : 0.0;
                volumeVariance[i] = cubes[i].Vol > 1
                    ? Variance(cubes[i], weights, momentsR, momentsG, momentsB, moments)
                    : 0.0;
            }
            else
            {
                volumeVariance[next] = 0.0;
                i--;
            }

            next = 0;
            var temp = volumeVariance[0];
            for (var j = 1; j <= i; j++)
            {
                if (volumeVariance[j] > temp)
                {
                    temp = volumeVariance[j];
                    next = j;
                }
            }

            if (temp <= 0.0)
            {
                generatedColorCount = i + 1;
                break;
            }
        }

        return generatedColorCount;
    }

    private static List<uint> CreateResult(
        Box[] cubes, int colorCount, double[] weights, double[] momentsR, double[] momentsG, double[] momentsB)
    {
        var colors = new List<uint>(colorCount);
        for (var i = 0; i < colorCount; i++)
        {
            var cube = cubes[i];
            var weight = Volume(cube, weights);
            if (weight > 0)
            {
                var r = (int)Math.Floor((Volume(cube, momentsR) / weight) + 0.5);
                var g = (int)Math.Floor((Volume(cube, momentsG) / weight) + 0.5);
                var b = (int)Math.Floor((Volume(cube, momentsB) / weight) + 0.5);
                colors.Add((255u << 24) | ((uint)(r & 0xFF) << 16) | ((uint)(g & 0xFF) << 8) | (uint)(b & 0xFF));
            }
        }

        return colors;
    }

    private static double Variance(
        Box cube, double[] weights, double[] momentsR, double[] momentsG, double[] momentsB, double[] moments)
    {
        var dr = Volume(cube, momentsR);
        var dg = Volume(cube, momentsG);
        var db = Volume(cube, momentsB);
        var xx = moments[Index(cube.R1, cube.G1, cube.B1)]
            - moments[Index(cube.R1, cube.G1, cube.B0)]
            - moments[Index(cube.R1, cube.G0, cube.B1)]
            + moments[Index(cube.R1, cube.G0, cube.B0)]
            - moments[Index(cube.R0, cube.G1, cube.B1)]
            + moments[Index(cube.R0, cube.G1, cube.B0)]
            + moments[Index(cube.R0, cube.G0, cube.B1)]
            - moments[Index(cube.R0, cube.G0, cube.B0)];
        var hypotenuse = (dr * dr) + (dg * dg) + (db * db);
        var volume = Volume(cube, weights);
        return xx - (hypotenuse / volume);
    }

    private static bool Cut(
        Box one, Box two, double[] weights, double[] momentsR, double[] momentsG, double[] momentsB)
    {
        var wholeR = Volume(one, momentsR);
        var wholeG = Volume(one, momentsG);
        var wholeB = Volume(one, momentsB);
        var wholeW = Volume(one, weights);
        var maxR = Maximize(one, Direction.Red, one.R0 + 1, one.R1, wholeR, wholeG, wholeB, wholeW, weights, momentsR, momentsG, momentsB);
        var maxG = Maximize(one, Direction.Green, one.G0 + 1, one.G1, wholeR, wholeG, wholeB, wholeW, weights, momentsR, momentsG, momentsB);
        var maxB = Maximize(one, Direction.Blue, one.B0 + 1, one.B1, wholeR, wholeG, wholeB, wholeW, weights, momentsR, momentsG, momentsB);

        Direction direction;
        if (maxR.Maximum >= maxG.Maximum && maxR.Maximum >= maxB.Maximum)
        {
            if (maxR.CutLocation < 0)
            {
                return false;
            }

            direction = Direction.Red;
        }
        else if (maxG.Maximum >= maxR.Maximum && maxG.Maximum >= maxB.Maximum)
        {
            direction = Direction.Green;
        }
        else
        {
            direction = Direction.Blue;
        }

        two.R1 = one.R1;
        two.G1 = one.G1;
        two.B1 = one.B1;
        switch (direction)
        {
            case Direction.Red:
                one.R1 = maxR.CutLocation;
                two.R0 = one.R1;
                two.G0 = one.G0;
                two.B0 = one.B0;
                break;
            case Direction.Green:
                one.G1 = maxG.CutLocation;
                two.R0 = one.R0;
                two.G0 = one.G1;
                two.B0 = one.B0;
                break;
            default:
                one.B1 = maxB.CutLocation;
                two.R0 = one.R0;
                two.G0 = one.G0;
                two.B0 = one.B1;
                break;
        }

        one.Vol = (one.R1 - one.R0) * (one.G1 - one.G0) * (one.B1 - one.B0);
        two.Vol = (two.R1 - two.R0) * (two.G1 - two.G0) * (two.B1 - two.B0);
        return true;
    }

    private static MaximizeResult Maximize(
        Box cube,
        Direction direction,
        int first,
        int last,
        double wholeR,
        double wholeG,
        double wholeB,
        double wholeW,
        double[] weights,
        double[] momentsR,
        double[] momentsG,
        double[] momentsB)
    {
        var bottomR = Bottom(cube, direction, momentsR);
        var bottomG = Bottom(cube, direction, momentsG);
        var bottomB = Bottom(cube, direction, momentsB);
        var bottomW = Bottom(cube, direction, weights);
        var max = 0.0;
        var cut = -1;
        for (var i = first; i < last; i++)
        {
            var halfR = bottomR + Top(cube, direction, i, momentsR);
            var halfG = bottomG + Top(cube, direction, i, momentsG);
            var halfB = bottomB + Top(cube, direction, i, momentsB);
            var halfW = bottomW + Top(cube, direction, i, weights);
            if (halfW == 0)
            {
                continue;
            }

            var temp = ((halfR * halfR) + (halfG * halfG) + (halfB * halfB)) / halfW;
            halfR = wholeR - halfR;
            halfG = wholeG - halfG;
            halfB = wholeB - halfB;
            halfW = wholeW - halfW;
            if (halfW == 0)
            {
                continue;
            }

            temp += ((halfR * halfR) + (halfG * halfG) + (halfB * halfB)) / halfW;
            if (temp > max)
            {
                max = temp;
                cut = i;
            }
        }

        return new MaximizeResult(cut, max);
    }

    private static double Volume(Box cube, double[] moment)
        => moment[Index(cube.R1, cube.G1, cube.B1)]
            - moment[Index(cube.R1, cube.G1, cube.B0)]
            - moment[Index(cube.R1, cube.G0, cube.B1)]
            + moment[Index(cube.R1, cube.G0, cube.B0)]
            - moment[Index(cube.R0, cube.G1, cube.B1)]
            + moment[Index(cube.R0, cube.G1, cube.B0)]
            + moment[Index(cube.R0, cube.G0, cube.B1)]
            - moment[Index(cube.R0, cube.G0, cube.B0)];

    private static double Bottom(Box cube, Direction direction, double[] moment)
        => direction switch
        {
            Direction.Red => -moment[Index(cube.R0, cube.G1, cube.B1)]
                + moment[Index(cube.R0, cube.G1, cube.B0)]
                + moment[Index(cube.R0, cube.G0, cube.B1)]
                - moment[Index(cube.R0, cube.G0, cube.B0)],
            Direction.Green => -moment[Index(cube.R1, cube.G0, cube.B1)]
                + moment[Index(cube.R1, cube.G0, cube.B0)]
                + moment[Index(cube.R0, cube.G0, cube.B1)]
                - moment[Index(cube.R0, cube.G0, cube.B0)],
            _ => -moment[Index(cube.R1, cube.G1, cube.B0)]
                + moment[Index(cube.R1, cube.G0, cube.B0)]
                + moment[Index(cube.R0, cube.G1, cube.B0)]
                - moment[Index(cube.R0, cube.G0, cube.B0)],
        };

    private static double Top(Box cube, Direction direction, int position, double[] moment)
        => direction switch
        {
            Direction.Red => moment[Index(position, cube.G1, cube.B1)]
                - moment[Index(position, cube.G1, cube.B0)]
                - moment[Index(position, cube.G0, cube.B1)]
                + moment[Index(position, cube.G0, cube.B0)],
            Direction.Green => moment[Index(cube.R1, position, cube.B1)]
                - moment[Index(cube.R1, position, cube.B0)]
                - moment[Index(cube.R0, position, cube.B1)]
                + moment[Index(cube.R0, position, cube.B0)],
            _ => moment[Index(cube.R1, cube.G1, position)]
                - moment[Index(cube.R1, cube.G0, position)]
                - moment[Index(cube.R0, cube.G1, position)]
                + moment[Index(cube.R0, cube.G0, position)],
        };

    private static int Index(int r, int g, int b)
        => (r << (IndexBits * 2)) + (r << (IndexBits + 1)) + r + (g << IndexBits) + g + b;

    private enum Direction
    {
        Red,
        Green,
        Blue,
    }

    private sealed class Box
    {
        public int R0;
        public int R1;
        public int G0;
        public int G1;
        public int B0;
        public int B1;
        public int Vol;
    }

    private readonly record struct MaximizeResult(int CutLocation, double Maximum);
}
