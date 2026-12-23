namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// cam16.ts 的移植（Copyright 2021 Google LLC，Apache-2.0），仅保留 HCT 所需维度。
/// </summary>
internal readonly record struct Cam16(double Hue, double Chroma, double J)
{
    public static Cam16 FromArgb(uint argb) => FromArgbInViewingConditions(argb, ViewingConditions.Default);

    public static Cam16 FromArgbInViewingConditions(uint argb, ViewingConditions viewingConditions)
    {
        var redL = ColorUtils.Linearized(ColorUtils.Red(argb));
        var greenL = ColorUtils.Linearized(ColorUtils.Green(argb));
        var blueL = ColorUtils.Linearized(ColorUtils.Blue(argb));
        var x = 0.41233895 * redL + 0.35762064 * greenL + 0.18051042 * blueL;
        var y = 0.2126 * redL + 0.7152 * greenL + 0.0722 * blueL;
        var z = 0.01932141 * redL + 0.11916382 * greenL + 0.95034478 * blueL;
        return FromXyzInViewingConditions(x, y, z, viewingConditions);
    }

    public static Cam16 FromXyzInViewingConditions(
        double x, double y, double z, ViewingConditions viewingConditions)
    {
        var rC = 0.401288 * x + 0.650173 * y - 0.051461 * z;
        var gC = -0.250268 * x + 1.204414 * y + 0.045854 * z;
        var bC = -0.002079 * x + 0.048952 * y + 0.953127 * z;

        var rD = viewingConditions.RgbD[0] * rC;
        var gD = viewingConditions.RgbD[1] * gC;
        var bD = viewingConditions.RgbD[2] * bC;

        var rAF = Math.Pow(viewingConditions.Fl * Math.Abs(rD) / 100.0, 0.42);
        var gAF = Math.Pow(viewingConditions.Fl * Math.Abs(gD) / 100.0, 0.42);
        var bAF = Math.Pow(viewingConditions.Fl * Math.Abs(bD) / 100.0, 0.42);

        var rA = MaterialMath.Signum(rD) * 400.0 * rAF / (rAF + 27.13);
        var gA = MaterialMath.Signum(gD) * 400.0 * gAF / (gAF + 27.13);
        var bA = MaterialMath.Signum(bD) * 400.0 * bAF / (bAF + 27.13);

        var a = (11.0 * rA + -12.0 * gA + bA) / 11.0;
        var b = (rA + gA - 2.0 * bA) / 9.0;
        var u = (20.0 * rA + 20.0 * gA + 21.0 * bA) / 20.0;
        var p2 = (40.0 * rA + 20.0 * gA + bA) / 20.0;

        var atan2 = Math.Atan2(b, a);
        var atanDegrees = atan2 * 180.0 / Math.PI;
        var hue = atanDegrees < 0
            ? atanDegrees + 360.0
            : atanDegrees >= 360 ? atanDegrees - 360.0 : atanDegrees;
        var hueRadians = hue * Math.PI / 180.0;

        var ac = p2 * viewingConditions.Nbb;
        var j = 100.0 * Math.Pow(ac / viewingConditions.Aw, viewingConditions.C * viewingConditions.Z);

        var huePrime = hue < 20.14 ? hue + 360.0 : hue;
        var eHue = 0.25 * (Math.Cos(huePrime * Math.PI / 180.0 + 2.0) + 3.8);
        var p1 = 50000.0 / 13.0 * eHue * viewingConditions.Nc * viewingConditions.Ncb;
        var t = p1 * Math.Sqrt(a * a + b * b) / (u + 0.305);
        var alpha = Math.Pow(t, 0.9) * Math.Pow(1.64 - Math.Pow(0.29, viewingConditions.N), 0.73);
        var chroma = alpha * Math.Sqrt(j / 100.0);

        return new Cam16(hue, chroma, j);
    }
}
