namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// 官方 QuantizerCelebi（Copyright 2021 Google LLC，Apache-2.0）的移植：
/// 先经 Wu 量化得到初始中心，再用 WSMeans 精化。注意与官方一致：
/// 像素去重/计数包含透明像素（仅 Wu 阶段跳过非不透明像素）。
/// </summary>
public static class CelebiQuantizer
{
    public const int DefaultMaxColors = 128;

    public static IReadOnlyList<QuantizedColor> Quantize(ReadOnlySpan<uint> pixels, int maxColors = DefaultMaxColors)
    {
        var wuResult = WuQuantizer.Quantize(pixels, maxColors);
        return WsmeansQuantizer.Quantize(pixels, wuResult, maxColors);
    }
}
