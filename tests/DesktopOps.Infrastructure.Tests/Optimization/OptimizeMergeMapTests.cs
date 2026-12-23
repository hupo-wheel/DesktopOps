using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Optimization;

public sealed class OptimizeMergeMapTests
{
    private const string Header = "schemaVersion: 1\nkind: 'optimize.merges'\nentries:\n";

    [Fact]
    public void Parse_And_Normalize_Maps_Merged_Items_To_Keep_With_Dedupe()
    {
        var map = OptimizeMergeMap.Parse(
            Header
            + "  - keep: 'xy-1-2'\n"
            + "    merged: ['g03-i03', 'g03-i04']\n",
            "merges.yaml");
        var original = new OptimizeCatalogSelection
        {
            EnabledItems = ["g03-i03", "g09-i15", "xy-1-2", "g03-i04"]
        };

        var normalized = map.Normalize(original);

        map.IsMerged("g03-i03").Should().BeTrue();
        map.FindKeep("g03-i04").Should().Be("xy-1-2");
        map.FindKeep("g09-i15").Should().BeNull();
        normalized.EnabledItems.Should().Equal("xy-1-2", "g09-i15");
        original.EnabledItems.Should().Equal("g03-i03", "g09-i15", "xy-1-2", "g03-i04");
    }

    [Fact]
    public void Normalize_Returns_Same_Selection_When_Nothing_Merged()
    {
        var map = OptimizeMergeMap.Parse(Header + "  - keep: 'a'\n    merged: ['b']\n", "merges.yaml");
        var selection = new OptimizeCatalogSelection { EnabledItems = ["c"] };

        map.Normalize(selection).Should().BeSameAs(selection);
    }

    [Fact]
    public void Parse_Duplicate_Id_Across_Entries_Throws()
    {
        var act = () => OptimizeMergeMap.Parse(
            Header
            + "  - keep: 'a'\n    merged: ['b']\n"
            + "  - keep: 'c'\n    merged: ['b']\n",
            "merges.yaml");

        act.Should().Throw<OptimizeCatalogException>().WithMessage("*重复*");
    }

    [Fact]
    public void Parse_Keep_Appearing_In_Merged_Throws()
    {
        var act = () => OptimizeMergeMap.Parse(
            Header + "  - keep: 'a'\n    merged: ['a']\n",
            "merges.yaml");

        act.Should().Throw<OptimizeCatalogException>().WithMessage("*keep 不能同时出现在 merged*");
    }

    [Fact]
    public void Parse_Empty_Merged_Throws()
    {
        var act = () => OptimizeMergeMap.Parse(Header + "  - keep: 'a'\n    merged: []\n", "merges.yaml");

        act.Should().Throw<OptimizeCatalogException>().WithMessage("*merged 不能为空*");
    }

    [Fact]
    public void Repository_Merges_Reference_Existing_Checkbox_Items_And_Cover_All_Merged_Ids()
    {
        var root = FindOptimizeRoot();
        var catalogs = OptimizeCatalogLoader.LoadDirectory(root);
        var map = OptimizeMergeMap.Load(Path.Combine(root, "overrides", "merges.yaml"));

        var act = () => map.ValidateAgainst(catalogs);

        act.Should().NotThrow();
        map.MergedToKeep.Should().NotBeEmpty();
        map.MergedToKeep.Values.Should().OnlyContain(keep => !map.IsMerged(keep), "保留项本身不能再被合并隐藏");
    }

    [Fact]
    public void Repository_Merges_Keep_Policy_Implementation_When_Both_Sides_Exist()
    {
        var root = FindOptimizeRoot();
        var map = OptimizeMergeMap.Load(Path.Combine(root, "overrides", "merges.yaml"));

        map.FindKeep("g03-i03").Should().Be("xy-1-2", "SmartScreen 保留含 Policies 分支写入的实现");
        map.FindKeep("g04-i04").Should().Be("xy-1-13");
        map.FindKeep("g16-i02").Should().Be("xy-1-20");
        map.FindKeep("xy-1-27").Should().Be("xy-1-31");
        map.IsMerged("g09-i15").Should().BeFalse();
    }

    [Fact]
    public void BuildScript_With_MergeMap_Executes_Keep_Item_Instead_Of_Merged()
    {
        var catalog = OptimizeCatalogLoader.Parse(
            """
            schemaVersion: 1
            kind: 'optimize.catalog'
            metadata: { id: 'fixture', displayName: '夹具', description: '测试夹具' }
            groups:
              - id: 'g01'
                name: 'A'
                items:
                  - id: 'g03-i03'
                    name: '旧项'
                    kind: 'checkbox'
                    operations:
                      - kind: 'hibernate'
                        enabled: false
                  - id: 'xy-1-2'
                    name: '保留项'
                    kind: 'checkbox'
                    operations:
                      - kind: 'wfpNetworkEvents'
                        enabled: false
            """,
            "fixture.yaml");
        var map = OptimizeMergeMap.Parse(Header + "  - keep: 'xy-1-2'\n    merged: ['g03-i03']\n", "merges.yaml");
        var selection = new OptimizeCatalogSelection { EnabledItems = ["g03-i03"] };

        var script = OptimizeScriptBuilder.BuildScript([catalog], selection, "test", null, map);

        script.Should().Contain("# xy-1-2");
        script.Should().NotContain("# g03-i03");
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
