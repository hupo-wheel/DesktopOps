using DesktopOps.Core.Design.MaterialColor;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Design.MaterialColor;

public sealed class DynamicSchemeGoldenTests
{
    private static readonly Dictionary<string, System.Reflection.PropertyInfo> RoleProperties =
        typeof(Md3Scheme)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(uint))
            .ToDictionary(p => p.Name, StringComparer.Ordinal);

    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var item in MonetFixtures.LoadSchemes().Cases)
        {
            data.Add(CaseKey(item));
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Scheme_Matches_Official_Oracle(string caseKey)
    {
        var fixture = MonetFixtures.LoadSchemes();
        var schemeCase = fixture.Cases.Single(c => CaseKey(c) == caseKey);
        var seed = fixture.Seeds.Single(s => s.Name == schemeCase.Seed).Argb;

        var actual = Md3Scheme.FromSeed(
            MonetFixtures.U(seed),
            schemeCase.IsDark,
            Enum.Parse<DynamicSchemeVariant>(schemeCase.Variant),
            schemeCase.ContrastLevel);

        var mismatches = new List<string>();
        for (var i = 0; i < fixture.RoleOrder.Count; i++)
        {
            var role = fixture.RoleOrder[i];
            RoleProperties.Should().ContainKey(role);
            var actualValue = (uint)RoleProperties[role].GetValue(actual)!;
            var expectedValue = MonetFixtures.U(schemeCase.Roles[i]);
            if (actualValue != expectedValue)
            {
                mismatches.Add($"{role}: expected {expectedValue:X8}, got {actualValue:X8}");
            }
        }

        mismatches.Should().BeEmpty();
    }

    private static string CaseKey(MonetFixtures.SchemeCase c)
        => $"{c.Seed}|{c.Variant}|{(c.IsDark ? "dark" : "light")}|{c.ContrastLevel:0.##}";
}
