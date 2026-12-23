using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Optimization;

public sealed class OptimizeTaxonomyMapTests
{
    private const string Header = "schemaVersion: 1\nkind: 'optimize.taxonomy'\n";

    private const string ValidFixture = Header
        + "phases:\n"
        + "  - id: 'ui'\n"
        + "    name: '界面与体验'\n"
        + "    description: '界面设置。'\n"
        + "    categories:\n"
        + "      - '任务栏'\n"
        + "      - '右键菜单'\n"
        + "  - id: 'security'\n"
        + "    name: '安全'\n"
        + "    description: '安全设置。'\n"
        + "    categories:\n"
        + "      - '系统安全防护'\n"
        + "groups:\n"
        + "  - catalog: 'fixture'\n"
        + "    group: 'g01'\n"
        + "    phase: 'ui'\n"
        + "    category: '任务栏'\n"
        + "items:\n"
        + "  - id: 'g01-i02'\n"
        + "    phase: 'ui'\n"
        + "    category: '右键菜单'\n"
        + "builtin:\n"
        + "  - key: 'immunity'\n"
        + "    phase: 'security'\n"
        + "    category: '系统安全防护'\n";

    [Fact]
    public void Parse_Valid_Fixture_Resolves_Phase_Group_Item_And_Builtin()
    {
        var map = OptimizeTaxonomyMap.Parse(ValidFixture, "taxonomy.yaml");

        map.Phases.Should().HaveCount(2);
        map.FindPhase("security")!.Name.Should().Be("安全");
        map.ResolveGroup("fixture", "g01")!.Category.Should().Be("任务栏");
        map.ResolveItem("g01-i02")!.Category.Should().Be("右键菜单");
        map.ResolveItem("g01-i01").Should().BeNull();
        map.ResolveBuiltin("immunity")!.Phase.Should().Be("security");
        map.ResolveBuiltin("missing").Should().BeNull();
    }

    [Fact]
    public void Parse_Duplicate_Phase_Id_Throws()
    {
        var text = Header
            + "phases:\n"
            + "  - id: 'ui'\n"
            + "    name: 'A'\n"
            + "    description: 'D'\n"
            + "    categories: ['X']\n"
            + "  - id: 'ui'\n"
            + "    name: 'B'\n"
            + "    description: 'D'\n"
            + "    categories: ['Y']\n";

        var act = () => OptimizeTaxonomyMap.Parse(text, "taxonomy.yaml");

        act.Should().Throw<OptimizeCatalogException>().WithMessage("*重复*");
    }

    [Fact]
    public void Parse_Unknown_Category_In_Item_Rule_Throws()
    {
        var text = ValidFixture.Replace("category: '右键菜单'", "category: '不存在的分类'", StringComparison.Ordinal);

        var act = () => OptimizeTaxonomyMap.Parse(text, "taxonomy.yaml");

        act.Should().Throw<OptimizeCatalogException>().WithMessage("*分类不在阶段*");
    }

    [Fact]
    public void Parse_Duplicate_Group_Rule_Throws()
    {
        var text = ValidFixture.Replace(
            "items:\n",
            "  - catalog: 'fixture'\n    group: 'g01'\n    phase: 'security'\n    category: '系统安全防护'\nitems:\n",
            StringComparison.Ordinal);

        var act = () => OptimizeTaxonomyMap.Parse(text, "taxonomy.yaml");

        act.Should().Throw<OptimizeCatalogException>().WithMessage("*重复*");
    }

    [Fact]
    public void ValidateAgainst_Repository_Manifests_Cover_Every_Group_And_Item()
    {
        var root = FindOptimizeRoot();
        var catalogs = OptimizeCatalogLoader.LoadDirectory(root);
        var taxonomy = OptimizeTaxonomyMap.Load(Path.Combine(root, "overrides", "taxonomy.yaml"));

        var act = () => taxonomy.ValidateAgainst(catalogs);

        act.Should().NotThrow();
        foreach (var catalog in catalogs)
        {
            foreach (var group in catalog.Groups)
            {
                taxonomy.ResolveGroup(catalog.Metadata!.Id, group.Id).Should().NotBeNull();
            }
        }
    }

    [Fact]
    public void ValidateAgainst_Missing_Group_Mapping_Throws()
    {
        var map = OptimizeTaxonomyMap.Parse(ValidFixture, "taxonomy.yaml");
        var catalog = OptimizeCatalogLoader.Parse(
            "schemaVersion: 1\nkind: 'optimize.catalog'\n"
            + "metadata: { id: 'fixture', displayName: '夹具', description: '测试' }\n"
            + "groups:\n  - id: 'g01'\n    name: 'A'\n    items:\n"
            + "      - id: 'g01-i01'\n        name: 'X'\n        kind: 'checkbox'\n        operations:\n"
            + "          - kind: 'hibernate'\n            enabled: false\n"
            + "  - id: 'g02'\n    name: 'B'\n    items:\n"
            + "      - id: 'g02-i01'\n        name: 'Y'\n        kind: 'checkbox'\n        operations:\n"
            + "          - kind: 'hibernate'\n            enabled: false\n",
            "fixture.yaml");

        var act = () => map.ValidateAgainst([catalog]);

        act.Should().Throw<OptimizeCatalogException>().WithMessage("*缺少阶段分类映射*fixture/g02*");
    }

    private static string FindOptimizeRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "optimize");
            if (File.Exists(Path.Combine(candidate, "dismpp-catalog.yaml")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/optimize 目录。");
    }
}
