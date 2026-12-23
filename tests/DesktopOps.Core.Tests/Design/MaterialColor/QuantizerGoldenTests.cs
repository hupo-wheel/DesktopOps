using DesktopOps.Core.Design.MaterialColor;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Design.MaterialColor;

public sealed class QuantizerGoldenTests
{
    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var item in MonetFixtures.LoadKeyColors().Cases)
        {
            data.Add(item.Name);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Celebi_Quantizer_Matches_Official_Oracle(string caseName)
    {
        var testCase = MonetFixtures.LoadKeyColors().Cases.Single(c => c.Name == caseName);
        var pixels = testCase.Pixels.Select(MonetFixtures.U).ToArray();

        var quantized = CelebiQuantizer.Quantize(pixels);
        var ranked = MonetScore.Score(quantized).Colors;

        quantized.Select(q => new[] { (long)q.Argb, q.Count }).Should().BeEquivalentTo(
            testCase.Quantized.Select(pair => new[] { pair[0], pair[1] }),
            options => options.WithStrictOrdering());
        ranked.Select(value => (long)value).Should().Equal(testCase.Ranked);
    }

    [Fact]
    public void Celebi_Quantizer_Produces_At_Most_MaxColors()
    {
        var pixels = new uint[4096];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = 0xFF000000u | ((uint)((i * 7) & 0xFF) << 16) | ((uint)((i * 13) & 0xFF) << 8) | (uint)((i * 29) & 0xFF);
        }

        CelebiQuantizer.Quantize(pixels).Count.Should().BeLessThanOrEqualTo(CelebiQuantizer.DefaultMaxColors);
    }
}
