namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>带原始 ARGB 的 HCT 节点（官方 Hct 保留 toInt 的原始 ARGB）。</summary>
internal readonly record struct TemperatureColor(HctColor Hct, uint Argb);

/// <summary>
/// 官方 TemperatureCache（Copyright 2023 Google LLC，Apache-2.0）的移植：
/// 按 LAB 色温对 0..360 色相排序，用于 Fidelity 的补色与 Content 的类似色。
/// </summary>
internal sealed class TemperatureCache
{
    private readonly TemperatureColor _input;
    private List<TemperatureColor>? _hctsByHue;
    private List<TemperatureColor>? _hctsByTemp;
    private Dictionary<TemperatureColor, double>? _tempsByHct;
    private double _inputRelativeTemperature = -1.0;
    private TemperatureColor? _complement;

    public TemperatureCache(HctColor input, uint inputArgb)
    {
        _input = new TemperatureColor(input, inputArgb);
    }

    public TemperatureColor Complement
    {
        get
        {
            if (_complement is { } cached)
            {
                return cached;
            }

            var coldest = Coldest;
            var coldestHue = coldest.Hct.Hue;
            var coldestTemp = TempsByHct[coldest];
            var warmest = Warmest;
            var warmestHue = warmest.Hct.Hue;
            var warmestTemp = TempsByHct[warmest];
            var range = warmestTemp - coldestTemp;
            var startHueIsColdestToWarmest = IsBetween(_input.Hct.Hue, coldestHue, warmestHue);
            var startHue = startHueIsColdestToWarmest ? warmestHue : coldestHue;
            var endHue = startHueIsColdestToWarmest ? coldestHue : warmestHue;
            const double directionOfRotation = 1.0;
            var smallestError = 1000.0;
            var answer = HctsByHue[(int)MaterialMath.RoundHalfUp(_input.Hct.Hue)];
            var complementRelativeTemp = 1.0 - InputRelativeTemperature;
            for (var hueAddend = 0.0; hueAddend <= 360.0; hueAddend += 1.0)
            {
                var hue = MaterialMath.SanitizeDegreesDouble(startHue + (directionOfRotation * hueAddend));
                if (!IsBetween(hue, startHue, endHue))
                {
                    continue;
                }

                var possibleAnswer = HctsByHue[(int)MaterialMath.RoundHalfUp(hue)];
                var relativeTemp = (TempsByHct[possibleAnswer] - coldestTemp) / range;
                var error = Math.Abs(complementRelativeTemp - relativeTemp);
                if (error < smallestError)
                {
                    smallestError = error;
                    answer = possibleAnswer;
                }
            }

            _complement = answer;
            return answer;
        }
    }

    public IReadOnlyList<TemperatureColor> Analogous(int count = 5, int divisions = 12)
    {
        var startHue = (int)MaterialMath.RoundHalfUp(_input.Hct.Hue);
        var startHct = HctsByHue[startHue];
        var lastTemp = RelativeTemperature(startHct);
        var allColors = new List<TemperatureColor> { startHct };
        var absoluteTotalTempDelta = 0.0;
        for (var i = 0; i < 360; i++)
        {
            var hue = MaterialMath.SanitizeDegreesInt(startHue + i);
            var hct = HctsByHue[hue];
            var temp = RelativeTemperature(hct);
            var tempDelta = Math.Abs(temp - lastTemp);
            lastTemp = temp;
            absoluteTotalTempDelta += tempDelta;
        }

        var hueAddend = 1;
        var tempStep = absoluteTotalTempDelta / divisions;
        var totalTempDelta = 0.0;
        lastTemp = RelativeTemperature(startHct);
        while (allColors.Count < divisions)
        {
            var hue = MaterialMath.SanitizeDegreesInt(startHue + hueAddend);
            var hct = HctsByHue[hue];
            var temp = RelativeTemperature(hct);
            var tempDelta = Math.Abs(temp - lastTemp);
            totalTempDelta += tempDelta;
            var desiredTotalTempDeltaForIndex = allColors.Count * tempStep;
            var indexSatisfied = totalTempDelta >= desiredTotalTempDeltaForIndex;
            var indexAddend = 1;
            while (indexSatisfied && allColors.Count < divisions)
            {
                allColors.Add(hct);
                var desiredInner = (allColors.Count + indexAddend) * tempStep;
                indexSatisfied = totalTempDelta >= desiredInner;
                indexAddend++;
            }

            lastTemp = temp;
            hueAddend++;
            if (hueAddend > 360)
            {
                while (allColors.Count < divisions)
                {
                    allColors.Add(hct);
                }

                break;
            }
        }

        var answers = new List<TemperatureColor> { _input };
        var increaseHueCount = (int)Math.Floor((count - 1) / 2.0);
        for (var i = 1; i < increaseHueCount + 1; i++)
        {
            var index = 0 - i;
            while (index < 0)
            {
                index = allColors.Count + index;
            }

            if (index >= allColors.Count)
            {
                index %= allColors.Count;
            }

            answers.Insert(0, allColors[index]);
        }

        var decreaseHueCount = count - increaseHueCount - 1;
        for (var i = 1; i < decreaseHueCount + 1; i++)
        {
            var index = i;
            while (index < 0)
            {
                index = allColors.Count + index;
            }

            if (index >= allColors.Count)
            {
                index %= allColors.Count;
            }

            answers.Add(allColors[index]);
        }

        return answers;
    }

    private TemperatureColor Warmest => HctsByTemp[^1];

    private TemperatureColor Coldest => HctsByTemp[0];

    private double InputRelativeTemperature
    {
        get
        {
            if (_inputRelativeTemperature >= 0.0)
            {
                return _inputRelativeTemperature;
            }

            _inputRelativeTemperature = RelativeTemperature(_input);
            return _inputRelativeTemperature;
        }
    }

    private Dictionary<TemperatureColor, double> TempsByHct
    {
        get
        {
            if (_tempsByHct is not null)
            {
                return _tempsByHct;
            }

            var map = new Dictionary<TemperatureColor, double>();
            foreach (var node in HctsByHue.Append(_input))
            {
                map[node] = RawTemperature(node.Argb);
            }

            _tempsByHct = map;
            return map;
        }
    }

    private List<TemperatureColor> HctsByHue
    {
        get
        {
            if (_hctsByHue is not null)
            {
                return _hctsByHue;
            }

            var hcts = new List<TemperatureColor>(361);
            for (var hue = 0.0; hue <= 360.0; hue += 1.0)
            {
                var argb = HctSolver.SolveToInt(hue, _input.Hct.Chroma, _input.Hct.Tone);
                hcts.Add(new TemperatureColor(HctColor.FromArgb(argb), argb));
            }

            _hctsByHue = hcts;
            return hcts;
        }
    }

    private List<TemperatureColor> HctsByTemp
    {
        get
        {
            if (_hctsByTemp is not null)
            {
                return _hctsByTemp;
            }

            var temperaturesByHct = TempsByHct;
            var hcts = HctsByHue.Append(_input).OrderBy(node => temperaturesByHct[node]).ToList();
            _hctsByTemp = hcts;
            return hcts;
        }
    }

    private double RelativeTemperature(TemperatureColor color)
    {
        var range = TempsByHct[Warmest] - TempsByHct[Coldest];
        var differenceFromColdest = TempsByHct[color] - TempsByHct[Coldest];
        if (range == 0.0)
        {
            return 0.5;
        }

        return differenceFromColdest / range;
    }

    private static bool IsBetween(double angle, double a, double b)
        => a < b ? a <= angle && angle <= b : a <= angle || angle <= b;

    private static double RawTemperature(uint argb)
    {
        var (_, labA, labB) = ColorUtils.LabFromArgb(argb);
        var hue = MaterialMath.SanitizeDegreesDouble(Math.Atan2(labB, labA) * 180.0 / Math.PI);
        var chroma = Math.Sqrt((labA * labA) + (labB * labB));
        return -0.5 + (0.02 * Math.Pow(chroma, 1.07) * Math.Cos(MaterialMath.SanitizeDegreesDouble(hue - 50.0) * Math.PI / 180.0));
    }
}
