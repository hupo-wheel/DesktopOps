namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>官方 dynamiccolor/dynamic_color.js 的移植：按方案与对比度自适应解析色调。</summary>
internal sealed class DynamicColor
{
    private readonly string _name;
    private readonly Func<DynamicScheme, TonalPalette> _palette;
    private readonly Func<DynamicScheme, double> _tone;
    private readonly bool _isBackground;
    private readonly Func<DynamicScheme, DynamicColor>? _background;
    private readonly Func<DynamicScheme, DynamicColor>? _secondBackground;
    private readonly ContrastCurve? _contrastCurve;
    private readonly Func<DynamicScheme, ToneDeltaPair>? _toneDeltaPair;

    private DynamicColor(
        string name,
        Func<DynamicScheme, TonalPalette> palette,
        Func<DynamicScheme, double> tone,
        bool isBackground,
        Func<DynamicScheme, DynamicColor>? background,
        Func<DynamicScheme, DynamicColor>? secondBackground,
        ContrastCurve? contrastCurve,
        Func<DynamicScheme, ToneDeltaPair>? toneDeltaPair)
    {
        _name = name;
        _palette = palette;
        _tone = tone;
        _isBackground = isBackground;
        _background = background;
        _secondBackground = secondBackground;
        _contrastCurve = contrastCurve;
        _toneDeltaPair = toneDeltaPair;
        if (background is null && secondBackground is not null)
        {
            throw new InvalidOperationException($"Color {name} has secondBackground defined, but background is not defined.");
        }

        if (background is null && contrastCurve is not null)
        {
            throw new InvalidOperationException($"Color {name} has contrastCurve defined, but background is not defined.");
        }

        if (background is not null && contrastCurve is null)
        {
            throw new InvalidOperationException($"Color {name} has background defined, but contrastCurve is not defined.");
        }
    }

    public string Name => _name;

    public static DynamicColor FromPalette(
        string name,
        Func<DynamicScheme, TonalPalette> palette,
        Func<DynamicScheme, double> tone,
        bool isBackground = false,
        Func<DynamicScheme, DynamicColor>? background = null,
        Func<DynamicScheme, DynamicColor>? secondBackground = null,
        ContrastCurve? contrastCurve = null,
        Func<DynamicScheme, ToneDeltaPair>? toneDeltaPair = null)
        => new(name, palette, tone, isBackground, background, secondBackground, contrastCurve, toneDeltaPair);

    public uint GetArgb(DynamicScheme scheme) => _palette(scheme).Get(GetTone(scheme));

    /// <summary>原始色调函数值（对应官方 `.tone(scheme)`，不做对比度/配对调整）。</summary>
    public double GetRawTone(DynamicScheme scheme) => _tone(scheme);

    public double GetTone(DynamicScheme scheme)
    {
        var decreasingContrast = scheme.ContrastLevel < 0;
        if (_toneDeltaPair is not null)
        {
            var toneDeltaPair = _toneDeltaPair(scheme);
            var roleA = toneDeltaPair.RoleA;
            var roleB = toneDeltaPair.RoleB;
            var delta = toneDeltaPair.Delta;
            var polarity = toneDeltaPair.Polarity;
            var stayTogether = toneDeltaPair.StayTogether;
            var bg = _background!(scheme);            var bgTone = bg.GetTone(scheme);
            var aIsNearer = polarity == ToneDeltaPolarity.Nearer
                || (polarity == ToneDeltaPolarity.Lighter && !scheme.IsDark)
                || (polarity == ToneDeltaPolarity.Darker && scheme.IsDark);
            var nearer = aIsNearer ? roleA : roleB;
            var farther = aIsNearer ? roleB : roleA;
            var amNearer = _name == nearer.Name;
            var expansionDir = scheme.IsDark ? 1 : -1;

            var nContrast = nearer._contrastCurve!.Get(scheme.ContrastLevel);
            var fContrast = farther._contrastCurve!.Get(scheme.ContrastLevel);

            var nInitialTone = nearer._tone(scheme);
            var nTone = Contrast.RatioOfTones(bgTone, nInitialTone) >= nContrast
                ? nInitialTone
                : ForegroundTone(bgTone, nContrast);

            var fInitialTone = farther._tone(scheme);
            var fTone = Contrast.RatioOfTones(bgTone, fInitialTone) >= fContrast
                ? fInitialTone
                : ForegroundTone(bgTone, fContrast);

            if (decreasingContrast)
            {
                nTone = ForegroundTone(bgTone, nContrast);
                fTone = ForegroundTone(bgTone, fContrast);
            }

            if ((fTone - nTone) * expansionDir < delta)
            {
                fTone = MaterialMath.ClampDouble(0, 100, nTone + (delta * expansionDir));
                if ((fTone - nTone) * expansionDir < delta)
                {
                    nTone = MaterialMath.ClampDouble(0, 100, fTone - (delta * expansionDir));
                }
            }

            if (50 <= nTone && nTone < 60)
            {
                if (expansionDir > 0)
                {
                    nTone = 60;
                    fTone = Math.Max(fTone, nTone + (delta * expansionDir));
                }
                else
                {
                    nTone = 49;
                    fTone = Math.Min(fTone, nTone + (delta * expansionDir));
                }
            }
            else if (50 <= fTone && fTone < 60)
            {
                if (stayTogether)
                {
                    if (expansionDir > 0)
                    {
                        nTone = 60;
                        fTone = Math.Max(fTone, nTone + (delta * expansionDir));
                    }
                    else
                    {
                        nTone = 49;
                        fTone = Math.Min(fTone, nTone + (delta * expansionDir));
                    }
                }
                else
                {
                    fTone = expansionDir > 0 ? 60 : 49;
                }
            }

            return amNearer ? nTone : fTone;
        }

        var answer = _tone(scheme);
        if (_background is null)
        {
            return answer;
        }

        var backgroundTone = _background(scheme).GetTone(scheme);
        var desiredRatio = _contrastCurve!.Get(scheme.ContrastLevel);
        if (Contrast.RatioOfTones(backgroundTone, answer) < desiredRatio)
        {
            answer = ForegroundTone(backgroundTone, desiredRatio);
        }

        if (decreasingContrast)
        {
            answer = ForegroundTone(backgroundTone, desiredRatio);
        }

        if (_isBackground && 50 <= answer && answer < 60)
        {
            answer = Contrast.RatioOfTones(49, backgroundTone) >= desiredRatio ? 49 : 60;
        }

        if (_secondBackground is not null)
        {
            var bgTone1 = _background(scheme).GetTone(scheme);
            var bgTone2 = _secondBackground(scheme).GetTone(scheme);
            var upper = Math.Max(bgTone1, bgTone2);
            var lower = Math.Min(bgTone1, bgTone2);
            if (Contrast.RatioOfTones(upper, answer) >= desiredRatio
                && Contrast.RatioOfTones(lower, answer) >= desiredRatio)
            {
                return answer;
            }

            var lightOption = Contrast.Lighter(upper, desiredRatio);
            var darkOption = Contrast.Darker(lower, desiredRatio);
            var availables = new List<double>();
            if (lightOption != -1)
            {
                availables.Add(lightOption);
            }

            if (darkOption != -1)
            {
                availables.Add(darkOption);
            }

            var prefersLight = TonePrefersLightForeground(bgTone1)
                || TonePrefersLightForeground(bgTone2);
            if (prefersLight)
            {
                return lightOption < 0 ? 100 : lightOption;
            }

            if (availables.Count == 1)
            {
                return availables[0];
            }

            return darkOption < 0 ? 0 : darkOption;
        }

        return answer;
    }

    public static double ForegroundTone(double bgTone, double ratio)
    {
        var lighterTone = Contrast.LighterUnsafe(bgTone, ratio);
        var darkerTone = Contrast.DarkerUnsafe(bgTone, ratio);
        var lighterRatio = Contrast.RatioOfTones(lighterTone, bgTone);
        var darkerRatio = Contrast.RatioOfTones(darkerTone, bgTone);
        var preferLighter = TonePrefersLightForeground(bgTone);
        if (preferLighter)
        {
            var negligibleDifference = Math.Abs(lighterRatio - darkerRatio) < 0.1
                && lighterRatio < ratio
                && darkerRatio < ratio;
            return lighterRatio >= ratio || lighterRatio >= darkerRatio || negligibleDifference
                ? lighterTone
                : darkerTone;
        }

        return darkerRatio >= ratio || darkerRatio >= lighterRatio ? darkerTone : lighterTone;
    }

    public static bool TonePrefersLightForeground(double tone)
        => MaterialMath.RoundHalfUp(tone) < 60.0;

    public static bool ToneAllowsLightForeground(double tone)
        => MaterialMath.RoundHalfUp(tone) <= 49.0;

    public static double EnableLightForeground(double tone)
        => TonePrefersLightForeground(tone) && !ToneAllowsLightForeground(tone) ? 49.0 : tone;
}
