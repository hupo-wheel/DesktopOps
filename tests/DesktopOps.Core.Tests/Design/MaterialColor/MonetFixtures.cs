using System.Text.Json;
using DesktopOps.Core.Tests.Ui;

namespace DesktopOps.Core.Tests.Design.MaterialColor;

internal static class MonetFixtures
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static ScoreFixture LoadScore()
        => Load<ScoreFixture>("score.json");

    public static KeyColorsFixture LoadKeyColors()
        => Load<KeyColorsFixture>("keycolors.json");

    public static SchemesFixture LoadSchemes()
        => Load<SchemesFixture>("schemes.json");

    private static T Load<T>(string fileName)
    {
        var path = Path.Combine(
            TestPaths.RepositoryRoot,
            "tests",
            "DesktopOps.Core.Tests",
            "Design",
            "MaterialColor",
            "Fixtures",
            fileName);
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options)
            ?? throw new InvalidOperationException($"Empty fixture {fileName}");
    }

    public static uint U(long value) => unchecked((uint)value);

    internal sealed class ScoreFixture
    {
        public List<ScoreCase> Cases { get; set; } = [];
    }

    internal sealed class ScoreCase
    {
        public string Name { get; set; } = string.Empty;
        public int Desired { get; set; }
        public bool Filter { get; set; }
        public List<ScoreColor> Colors { get; set; } = [];
        public List<long> Expected { get; set; } = [];
    }

    internal sealed class ScoreColor
    {
        public long Argb { get; set; }
        public int Population { get; set; }
    }

    internal sealed class KeyColorsFixture
    {
        public long RngSeed { get; set; }
        public List<KeyColorsCase> Cases { get; set; } = [];
    }

    internal sealed class KeyColorsCase
    {
        public string Name { get; set; } = string.Empty;
        public List<long> Pixels { get; set; } = [];
        public List<List<long>> Quantized { get; set; } = [];
        public List<long> Ranked { get; set; } = [];
    }

    internal sealed class SchemesFixture
    {
        public List<string> RoleOrder { get; set; } = [];
        public List<SchemeSeed> Seeds { get; set; } = [];
        public List<SchemeCase> Cases { get; set; } = [];
    }

    internal sealed class SchemeSeed
    {
        public string Name { get; set; } = string.Empty;
        public long Argb { get; set; }
    }

    internal sealed class SchemeCase
    {
        public string Seed { get; set; } = string.Empty;
        public string Variant { get; set; } = string.Empty;
        public bool IsDark { get; set; }
        public double ContrastLevel { get; set; }
        public List<long> Roles { get; set; } = [];
    }
}
