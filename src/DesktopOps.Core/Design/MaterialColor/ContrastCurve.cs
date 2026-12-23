namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>官方 ContrastCurve 的移植：按对比度档位（-1 / 0 / 0.5 / 1）插值目标对比度。</summary>
internal sealed class ContrastCurve
{
    private readonly double _low;
    private readonly double _normal;
    private readonly double _medium;
    private readonly double _high;

    public ContrastCurve(double low, double normal, double medium, double high)
    {
        _low = low;
        _normal = normal;
        _medium = medium;
        _high = high;
    }

    public double Get(double contrastLevel)
    {
        if (contrastLevel <= -1.0)
        {
            return _low;
        }

        if (contrastLevel < 0.0)
        {
            return MaterialMath.Lerp(_low, _normal, (contrastLevel - (-1.0)) / 1.0);
        }

        if (contrastLevel < 0.5)
        {
            return MaterialMath.Lerp(_normal, _medium, (contrastLevel - 0.0) / 0.5);
        }

        if (contrastLevel < 1.0)
        {
            return MaterialMath.Lerp(_medium, _high, (contrastLevel - 0.5) / 0.5);
        }

        return _high;
    }
}
