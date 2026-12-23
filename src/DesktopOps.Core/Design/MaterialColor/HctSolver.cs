namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// hct_solver.ts 的逐函数移植（Copyright 2021 Google LLC，Apache-2.0）。
/// 在 sRGB 立方体内求解给定 (H, C, L*) 的颜色。
/// </summary>
internal static class HctSolver
{
    private static readonly double[][] ScaledDiscountFromLinrgb =
    [
        [0.001200833568784504, 0.002389694492170889, 0.0002795742885861124],
        [0.0005891086651375999, 0.0029785502573438758, 0.0003270666104008398],
        [0.00010146692491640572, 0.0005364214359186694, 0.0032979401770712076],
    ];

    private static readonly double[][] LinrgbFromScaledDiscount =
    [
        [1373.2198709594231, -1100.4251190754821, -7.278681089101213],
        [-271.815969077903, 559.6580465940733, -32.46047482791194],
        [1.9622899599665666, -57.173814538844006, 308.7233197812385],
    ];

    private static readonly double[] YFromLinrgb = [0.2126, 0.7152, 0.0722];

    // 官方表 CRITICAL_PLANES[k] = 字节边界 k+0.5 对应的线性分量，按同一公式生成避免抄录误差。
    private static readonly double[] CriticalPlanes = BuildCriticalPlanes();

    public static uint SolveToInt(double hueDegrees, double chroma, double lstar)
    {
        if (chroma < 0.0001 || lstar < 0.0001 || lstar > 99.9999)
        {
            return ColorUtils.ArgbFromLstar(lstar);
        }

        hueDegrees = MaterialMath.SanitizeDegreesDouble(hueDegrees);
        var hueRadians = hueDegrees / 180.0 * Math.PI;
        var y = ColorUtils.YFromLstar(lstar);
        var exactAnswer = FindResultByJ(hueRadians, chroma, y);
        if (exactAnswer != 0)
        {
            return exactAnswer;
        }

        var linrgb = BisectToLimit(y, hueRadians);
        return ColorUtils.ArgbFromLinrgb(linrgb);
    }

    private static double[] BuildCriticalPlanes()
    {
        var planes = new double[255];
        for (var i = 0; i < planes.Length; i++)
        {
            planes[i] = LinearizedContinuous(i + 0.5);
        }

        return planes;
    }

    private static double LinearizedContinuous(double component)
    {
        var normalized = component / 255.0;
        if (normalized <= 0.040449936)
        {
            return normalized / 12.92 * 100.0;
        }

        return Math.Pow((normalized + 0.055) / 1.055, 2.4) * 100.0;
    }

    private static double SanitizeRadians(double angle) => (angle + Math.PI * 8) % (Math.PI * 2);

    private static double TrueDelinearized(double rgbComponent)
    {
        var normalized = rgbComponent / 100.0;
        var delinearized = normalized <= 0.0031308
            ? normalized * 12.92
            : 1.055 * Math.Pow(normalized, 1.0 / 2.4) - 0.055;
        return delinearized * 255.0;
    }

    private static double ChromaticAdaptation(double component)
    {
        var af = Math.Pow(Math.Abs(component), 0.42);
        return MaterialMath.Signum(component) * 400.0 * af / (af + 27.13);
    }

    private static double InverseChromaticAdaptation(double adapted)
    {
        var adaptedAbs = Math.Abs(adapted);
        var baseValue = Math.Max(0, 27.13 * adaptedAbs / (400.0 - adaptedAbs));
        return MaterialMath.Signum(adapted) * Math.Pow(baseValue, 1.0 / 0.42);
    }

    private static double HueOf(double[] linrgb)
    {
        var scaledDiscount = MaterialMath.MatrixMultiply(linrgb, ScaledDiscountFromLinrgb);
        var rA = ChromaticAdaptation(scaledDiscount[0]);
        var gA = ChromaticAdaptation(scaledDiscount[1]);
        var bA = ChromaticAdaptation(scaledDiscount[2]);
        var a = (11.0 * rA + -12.0 * gA + bA) / 11.0;
        var b = (rA + gA - 2.0 * bA) / 9.0;
        return Math.Atan2(b, a);
    }

    private static bool AreInCyclicOrder(double a, double b, double c)
    {
        var deltaAB = SanitizeRadians(b - a);
        var deltaAC = SanitizeRadians(c - a);
        return deltaAB < deltaAC;
    }

    private static double Intercept(double source, double mid, double target)
        => (mid - source) / (target - source);

    private static double[] LerpPoint(double[] source, double t, double[] target) =>
    [
        source[0] + (target[0] - source[0]) * t,
        source[1] + (target[1] - source[1]) * t,
        source[2] + (target[2] - source[2]) * t,
    ];

    private static double[] SetCoordinate(double[] source, double coordinate, double[] target, int axis)
    {
        var t = Intercept(source[axis], coordinate, target[axis]);
        return LerpPoint(source, t, target);
    }

    private static bool IsBounded(double x) => x is >= 0.0 and <= 100.0;

    private static double[] NthVertex(double y, int n)
    {
        var kR = YFromLinrgb[0];
        var kG = YFromLinrgb[1];
        var kB = YFromLinrgb[2];
        var coordA = n % 4 <= 1 ? 0.0 : 100.0;
        var coordB = n % 2 == 0 ? 0.0 : 100.0;
        if (n < 4)
        {
            var g = coordA;
            var b = coordB;
            var r = (y - g * kG - b * kB) / kR;
            return IsBounded(r) ? [r, g, b] : [-1.0, -1.0, -1.0];
        }

        if (n < 8)
        {
            var b = coordA;
            var r = coordB;
            var g = (y - r * kR - b * kB) / kG;
            return IsBounded(g) ? [r, g, b] : [-1.0, -1.0, -1.0];
        }

        {
            var r = coordA;
            var g = coordB;
            var b = (y - r * kR - g * kG) / kB;
            return IsBounded(b) ? [r, g, b] : [-1.0, -1.0, -1.0];
        }
    }

    private static double[][] BisectToSegment(double y, double targetHue)
    {
        var left = new[] { -1.0, -1.0, -1.0 };
        var right = left;
        var leftHue = 0.0;
        var rightHue = 0.0;
        var initialized = false;
        var uncut = true;
        for (var n = 0; n < 12; n++)
        {
            var mid = NthVertex(y, n);
            if (mid[0] < 0)
            {
                continue;
            }

            var midHue = HueOf(mid);
            if (!initialized)
            {
                left = mid;
                right = mid;
                leftHue = midHue;
                rightHue = midHue;
                initialized = true;
                continue;
            }

            if (uncut || AreInCyclicOrder(leftHue, midHue, rightHue))
            {
                uncut = false;
                if (AreInCyclicOrder(leftHue, targetHue, midHue))
                {
                    right = mid;
                    rightHue = midHue;
                }
                else
                {
                    left = mid;
                    leftHue = midHue;
                }
            }
        }

        return [left, right];
    }

    private static double[] Midpoint(double[] a, double[] b) =>
        [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2, (a[2] + b[2]) / 2];

    private static int CriticalPlaneBelow(double x) => (int)Math.Floor(x - 0.5);

    private static int CriticalPlaneAbove(double x) => (int)Math.Ceiling(x - 0.5);

    private static double[] BisectToLimit(double y, double targetHue)
    {
        var segment = BisectToSegment(y, targetHue);
        var left = segment[0];
        var leftHue = HueOf(left);
        var right = segment[1];
        for (var axis = 0; axis < 3; axis++)
        {
            if (left[axis] == right[axis])
            {
                continue;
            }

            int lPlane;
            int rPlane;
            if (left[axis] < right[axis])
            {
                lPlane = CriticalPlaneBelow(TrueDelinearized(left[axis]));
                rPlane = CriticalPlaneAbove(TrueDelinearized(right[axis]));
            }
            else
            {
                lPlane = CriticalPlaneAbove(TrueDelinearized(left[axis]));
                rPlane = CriticalPlaneBelow(TrueDelinearized(right[axis]));
            }

            for (var i = 0; i < 8; i++)
            {
                if (Math.Abs(rPlane - lPlane) <= 1)
                {
                    break;
                }

                var mPlane = (int)Math.Floor((lPlane + rPlane) / 2.0);
                var midPlaneCoordinate = CriticalPlanes[mPlane];
                var mid = SetCoordinate(left, midPlaneCoordinate, right, axis);
                var midHue = HueOf(mid);
                if (AreInCyclicOrder(leftHue, targetHue, midHue))
                {
                    right = mid;
                    rPlane = mPlane;
                }
                else
                {
                    left = mid;
                    leftHue = midHue;
                    lPlane = mPlane;
                }
            }
        }

        return Midpoint(left, right);
    }

    private static uint FindResultByJ(double hueRadians, double chroma, double y)
    {
        var j = Math.Sqrt(y) * 11.0;
        var viewingConditions = ViewingConditions.Default;
        var tInnerCoeff = 1 / Math.Pow(1.64 - Math.Pow(0.29, viewingConditions.N), 0.73);
        var eHue = 0.25 * (Math.Cos(hueRadians + 2.0) + 3.8);
        var p1 = eHue * (50000.0 / 13.0) * viewingConditions.Nc * viewingConditions.Ncb;
        var hSin = Math.Sin(hueRadians);
        var hCos = Math.Cos(hueRadians);
        for (var iterationRound = 0; iterationRound < 5; iterationRound++)
        {
            var jNormalized = j / 100.0;
            var alpha = chroma == 0.0 || j == 0.0 ? 0.0 : chroma / Math.Sqrt(jNormalized);
            var t = Math.Pow(alpha * tInnerCoeff, 1.0 / 0.9);
            var ac = viewingConditions.Aw
                * Math.Pow(jNormalized, 1.0 / viewingConditions.C / viewingConditions.Z);
            var p2 = ac / viewingConditions.Nbb;
            var gamma = 23.0 * (p2 + 0.305) * t
                / (23.0 * p1 + 11.0 * t * hCos + 108.0 * t * hSin);
            var a = gamma * hCos;
            var b = gamma * hSin;
            var rA = (460.0 * p2 + 451.0 * a + 288.0 * b) / 1403.0;
            var gA = (460.0 * p2 - 891.0 * a - 261.0 * b) / 1403.0;
            var bA = (460.0 * p2 - 220.0 * a - 6300.0 * b) / 1403.0;
            var rCScaled = InverseChromaticAdaptation(rA);
            var gCScaled = InverseChromaticAdaptation(gA);
            var bCScaled = InverseChromaticAdaptation(bA);
            var linrgb = MaterialMath.MatrixMultiply(
                [rCScaled, gCScaled, bCScaled], LinrgbFromScaledDiscount);
            if (linrgb[0] < 0 || linrgb[1] < 0 || linrgb[2] < 0)
            {
                return 0;
            }

            var kR = YFromLinrgb[0];
            var kG = YFromLinrgb[1];
            var kB = YFromLinrgb[2];
            var fnj = kR * linrgb[0] + kG * linrgb[1] + kB * linrgb[2];
            if (fnj <= 0)
            {
                return 0;
            }

            if (iterationRound == 4 || Math.Abs(fnj - y) < 0.002)
            {
                if (linrgb[0] > 100.01 || linrgb[1] > 100.01 || linrgb[2] > 100.01)
                {
                    return 0;
                }

                return ColorUtils.ArgbFromLinrgb(linrgb);
            }

            j -= (fnj - y) * j / (2 * fnj);
        }

        return 0;
    }
}
