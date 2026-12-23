namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>官方 contrast/contrast.js 的移植：HCT 明度对之间的 WCAG 对比度计算。</summary>
internal static class Contrast
{
    public static double RatioOfTones(double toneA, double toneB)
    {
        toneA = MaterialMath.ClampDouble(0.0, 100.0, toneA);
        toneB = MaterialMath.ClampDouble(0.0, 100.0, toneB);
        return RatioOfYs(ColorUtils.YFromLstar(toneA), ColorUtils.YFromLstar(toneB));
    }

    public static double RatioOfYs(double y1, double y2)
    {
        var lighter = y1 > y2 ? y1 : y2;
        var darker = lighter == y2 ? y1 : y2;
        return (lighter + 5.0) / (darker + 5.0);
    }

    public static double Lighter(double tone, double ratio)
    {
        if (tone < 0.0 || tone > 100.0)
        {
            return -1.0;
        }

        var darkY = ColorUtils.YFromLstar(tone);
        var lightY = (ratio * (darkY + 5.0)) - 5.0;
        var realContrast = RatioOfYs(lightY, darkY);
        var delta = Math.Abs(realContrast - ratio);
        if (realContrast < ratio && delta > 0.04)
        {
            return -1;
        }

        var returnValue = ColorUtils.LstarFromY(lightY) + 0.4;
        if (returnValue < 0 || returnValue > 100)
        {
            return -1;
        }

        return returnValue;
    }

    public static double Darker(double tone, double ratio)
    {
        if (tone < 0.0 || tone > 100.0)
        {
            return -1.0;
        }

        var lightY = ColorUtils.YFromLstar(tone);
        var darkY = ((lightY + 5.0) / ratio) - 5.0;
        var realContrast = RatioOfYs(lightY, darkY);
        var delta = Math.Abs(realContrast - ratio);
        if (realContrast < ratio && delta > 0.04)
        {
            return -1;
        }

        var returnValue = ColorUtils.LstarFromY(darkY) - 0.4;
        if (returnValue < 0 || returnValue > 100)
        {
            return -1;
        }

        return returnValue;
    }

    public static double LighterUnsafe(double tone, double ratio)
    {
        var lighterSafe = Lighter(tone, ratio);
        return lighterSafe < 0.0 ? 100.0 : lighterSafe;
    }

    public static double DarkerUnsafe(double tone, double ratio)
    {
        var darkerSafe = Darker(tone, ratio);
        return darkerSafe < 0.0 ? 0.0 : darkerSafe;
    }
}
