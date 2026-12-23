using DesktopOps.Core.Design.MaterialColor;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Design.MaterialColor;

public sealed class MonetScoreGoldenTests
{
    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var item in MonetFixtures.LoadScore().Cases)
        {
            data.Add(item.Name);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Score_Matches_Official_Oracle(string caseName)
    {
        var testCase = MonetFixtures.LoadScore().Cases.Single(c => c.Name == caseName);
        var input = testCase.Colors
            .Select(c => new QuantizedColor(MonetFixtures.U(c.Argb), c.Population))
            .ToList();

        var result = MonetScore.Score(input, testCase.Desired, testCase.Filter);

        result.Colors.Should().Equal(testCase.Expected.Select(MonetFixtures.U));
    }

    [Fact]
    public void Score_Falls_Back_To_Google_Blue_When_Nothing_Qualifies()
    {
        var result = MonetScore.Score([new QuantizedColor(0xFF808080u, 10)]);

        result.UsedFallback.Should().BeTrue();
        result.Colors.Should().Equal(MonetScore.FallbackColor);
    }
}
