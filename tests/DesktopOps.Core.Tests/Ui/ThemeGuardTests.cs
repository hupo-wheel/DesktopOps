using System.Text.RegularExpressions;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Ui;

public sealed partial class ThemeGuardTests
{
    private static readonly Regex KeyDefRegex = new("x:Key=\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex ResourceRefRegex = new(
        "\\{(?:StaticResource|ThemeResource)\\s+([^}\\s]+)\\s*\\}", RegexOptions.Compiled);

    [Fact]
    public void All_App_Xaml_Resource_References_Resolve()
    {
        var files = AppXamlFiles().ToList();
        var defined = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            foreach (Match match in KeyDefRegex.Matches(StripComments(File.ReadAllText(file))))
            {
                defined.Add(match.Groups[1].Value);
            }
        }

        var external = LoadWinUiGenericKeys();
        if (external is null)
        {
            // 缺少 WinUI generic.xaml 时无法校验 SDK 资源键，仅保证项目自身键存在。
            external = new HashSet<string>(StringComparer.Ordinal);
        }

        var unresolved = new List<string>();
        foreach (var file in files)
        {
            var content = StripComments(File.ReadAllText(file));
            foreach (Match match in ResourceRefRegex.Matches(content))
            {
                var key = match.Groups[1].Value;
                if (!defined.Contains(key) && !external.Contains(key))
                {
                    unresolved.Add($"{Path.GetFileName(file)} → {key}");
                }
            }
        }

        unresolved.Should().BeEmpty();
    }

    [Fact]
    public void GnomeTheme_Light_And_Dark_Dictionaries_Define_Same_Keys()
    {
        var content = StripComments(File.ReadAllText(TestPaths.AppSource("Themes/GnomeTheme.xaml")));
        var light = ExtractDictionaryKeys(content, "Light");
        var dark = ExtractDictionaryKeys(content, "Dark");

        light.Should().NotBeEmpty();
        dark.Should().NotBeEmpty();
        dark.Should().BeEquivalentTo(light);
    }

    [Fact]
    public void Md3BrushAliases_Match_GnomeTheme()
    {
        var content = StripComments(File.ReadAllText(TestPaths.AppSource("Themes/GnomeTheme.xaml")));
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in AliasRegex().Matches(content))
        {
            var key = match.Groups[1].Value;
            var role = match.Groups[2].Value;
            if (expected.TryGetValue(key, out var existing))
            {
                existing.Should().Be(role, $"画刷 {key} 在亮/暗词典中必须映射同一 token");
            }
            else
            {
                expected[key] = role;
            }
        }

        expected.Should().NotBeEmpty();
        DesktopOps.Core.Design.MaterialColor.Md3BrushAliases.TokenByBrushKey
            .Should().BeEquivalentTo(expected);
    }

    [Fact]
    public void Views_And_Controls_Do_Not_Hardcode_Color_Literals()
    {
        var targets = Directory
            .EnumerateFiles(TestPaths.AppSource("Views"), "*.xaml", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(TestPaths.AppSource("Controls"), "*.xaml", SearchOption.AllDirectories))
            .Concat(new[] { TestPaths.AppSource("MainWindow.xaml"), TestPaths.AppSource("App.xaml") });

        var offenders = new List<string>();
        foreach (var file in targets)
        {
            var content = StripComments(File.ReadAllText(file));
            if (HexColorRegex().IsMatch(content))
            {
                offenders.Add(Path.GetFileName(file));
            }
        }

        offenders.Should().BeEmpty("视图层颜色必须来自 Md3.*/Gnome.* 主题资源");
    }

    private static IEnumerable<string> AppXamlFiles()
        => Directory
            .EnumerateFiles(TestPaths.AppSource(string.Empty), "*.xaml", SearchOption.AllDirectories)
            .Where(path =>
            {
                var segments = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return !segments.Contains("bin") && !segments.Contains("obj");
            });

    private static HashSet<string>? LoadWinUiGenericKeys()
    {
        var candidates = new List<string>();
        var cacheRoot = Path.Combine(TestPaths.RepositoryRoot, "packages", "NuGetCache", "microsoft.windowsappsdk.winui");
        if (Directory.Exists(cacheRoot))
        {
            candidates.AddRange(Directory.EnumerateFiles(
                cacheRoot, "generic.xaml", SearchOption.AllDirectories));
        }

        var file = candidates.FirstOrDefault();
        if (file is null)
        {
            return null;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in KeyDefRegex.Matches(File.ReadAllText(file)))
        {
            keys.Add(match.Groups[1].Value);
        }

        return keys;
    }

    private static HashSet<string> ExtractDictionaryKeys(string content, string dictionaryKey)
    {
        var block = DictionaryRegex(dictionaryKey).Match(content);
        block.Success.Should().BeTrue($"GnomeTheme.xaml 应包含 {dictionaryKey} 词典");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in KeyDefRegex.Matches(block.Groups[1].Value))
        {
            keys.Add(match.Groups[1].Value);
        }

        return keys;
    }

    private static string StripComments(string content)
        => Regex.Replace(content, "<!--[\\s\\S]*?-->", string.Empty);

    private static Regex DictionaryRegex(string key)
        => new($"<ResourceDictionary x:Key=\"{key}\">([\\s\\S]*?)</ResourceDictionary>", RegexOptions.Compiled);

    [GeneratedRegex("\"#[0-9A-Fa-f]{3,8}\"")]
    private static partial Regex HexColorRegex();

    [GeneratedRegex("<SolidColorBrush x:Key=\"([^\"]+)\" Color=\"\\{ThemeResource Md3\\.Color\\.([A-Za-z]+)\\}\"")]
    private static partial Regex AliasRegex();
}
