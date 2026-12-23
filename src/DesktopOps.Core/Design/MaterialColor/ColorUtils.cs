namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// color_utils.ts 的移植（Copyright 2021 Google LLC，Apache-2.0）。
/// </summary>
internal static class ColorUtils
{
    public static readonly double[] WhitePointD65 = [95.047, 100.0, 108.883];

    private static readonly double[][] SrgbToXyz =
    [
        [0.41233895, 0.35762064, 0.18051042],
        [0.2126, 0.7152, 0.0722],
        [0.01932141, 0.11916382, 0.95034478],
    ];

    public static int Red(uint argb) => (int)((argb >> 16) & 255);

    public static int Green(uint argb) => (int)((argb >> 8) & 255);

    public static int Blue(uint argb) => (int)(argb & 255);

    public static uint ArgbFromRgb(int red, int green, int blue)
        => 0xFF000000u | ((uint)(red & 255) << 16) | ((uint)(green & 255) << 8) | (uint)(blue & 255);

    public static uint ArgbFromLinrgb(double[] linrgb)
    {
        var r = Delinearized(linrgb[0]);
        var g = Delinearized(linrgb[1]);
        var b = Delinearized(linrgb[2]);
        return ArgbFromRgb(r, g, b);
    }

    public static double[] XyzFromArgb(uint argb)
    {
        var r = Linearized(Red(argb));
        var g = Linearized(Green(argb));
        var b = Linearized(Blue(argb));
        return MaterialMath.MatrixMultiply([r, g, b], SrgbToXyz);
    }

    public static double LstarFromArgb(uint argb)
    {
        var y = XyzFromArgb(argb)[1];
        return 116.0 * LabF(y / 100.0) - 16.0;
    }

    public static uint ArgbFromLstar(double lstar)
    {
        var y = YFromLstar(lstar);
        var component = Delinearized(y);
        return ArgbFromRgb(component, component, component);
    }

    public static double YFromLstar(double lstar) => 100.0 * LabInvf((lstar + 16.0) / 116.0);

    public static double LstarFromY(double y) => LabF(y / 100.0) * 116.0 - 16.0;

    public static double Linearized(int rgbComponent)
    {
        var normalized = rgbComponent / 255.0;
        if (normalized <= 0.040449936)
        {
            return normalized / 12.92 * 100.0;
        }

        return Math.Pow((normalized + 0.055) / 1.055, 2.4) * 100.0;
    }

    public static int Delinearized(double rgbComponent)
    {
        var normalized = rgbComponent / 100.0;
        var delinearized = normalized <= 0.0031308
            ? normalized * 12.92
            : 1.055 * Math.Pow(normalized, 1.0 / 2.4) - 0.055;
        var rounded = (int)Math.Floor(delinearized * 255.0 + 0.5);
        return MaterialMath.ClampInt(0, 255, rounded);
    }

    private static double LabF(double t)
    {
        const double e = 216.0 / 24389.0;
        const double kappa = 24389.0 / 27.0;
        if (t > e)
        {
            return Math.Pow(t, 1.0 / 3.0);
        }

        return (kappa * t + 16.0) / 116.0;
    }

    private static double LabInvf(double ft)
    {
        const double e = 216.0 / 24389.0;
        const double kappa = 24389.0 / 27.0;
        var ft3 = ft * ft * ft;
        if (ft3 > e)
        {
            return ft3;
        }

        return (116.0 * ft - 16.0) / kappa;
    }
}
