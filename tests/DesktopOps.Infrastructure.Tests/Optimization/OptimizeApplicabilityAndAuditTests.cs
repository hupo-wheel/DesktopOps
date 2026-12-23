using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Optimization;

/// <summary>适用性覆盖、冲突登记与仓库清单的版本/重复守卫。</summary>
public sealed class OptimizeApplicabilityAndAuditTests
{
    private const string ApplicabilityHeader = "schemaVersion: 1\nkind: 'optimize.applicability'\n";
    private const string ConflictHeader = "schemaVersion: 1\nkind: 'optimize.conflicts'\n";

    [Fact]
    public void Applicability_Parse_And_EffectiveCondition_Combines_Item_And_Catalog_Rules()
    {
        var map = OptimizeApplicabilityMap.Parse(
            ApplicabilityHeader
            + "catalogEntries:\n"
            + "  - catalog: 'xy'\n"
            + "    maxExclusive: '10.0.26100'\n"
            + "    reason: '24H2 起不可用'\n"
            + "entries:\n"
            + "  - id: 'i1'\n"
            + "    minVersion: '6.2'\n"
            + "    maxExclusive: '10.0.22000'\n"
            + "    reason: '旧版组件'\n",
            "applicability.yaml");
        var item = new OptimizeItem
        {
            Id = "i1",
            Condition = new OptimizeCondition { Kind = "os", Op = ">=", Version = "10.0" }
        };

        var condition = map.EffectiveCondition("xy", item);

        condition.Should().NotBeNull();
        OptimizeConditionEvaluator.IsVisible(condition, new ImageOsInfo(10, 0, 19045)).Should().BeTrue();
        OptimizeConditionEvaluator.IsVisible(condition, new ImageOsInfo(10, 0, 22000)).Should().BeFalse();
        OptimizeConditionEvaluator.IsVisible(condition, new ImageOsInfo(10, 0, 19045))
            .Should().BeTrue();

        var catalogOnly = map.EffectiveCondition("xy", new OptimizeItem { Id = "i2" });
        OptimizeConditionEvaluator.IsVisible(catalogOnly, new ImageOsInfo(10, 0, 26100)).Should().BeFalse();
        OptimizeConditionEvaluator.IsVisible(catalogOnly, new ImageOsInfo(10, 0, 22621)).Should().BeTrue();
    }

    [Fact]
    public void Applicability_Parse_Rejects_Duplicate_Invalid_And_Empty_Entries()
    {
        var duplicate = () => OptimizeApplicabilityMap.Parse(
            ApplicabilityHeader
            + "entries:\n"
            + "  - id: 'i1'\n    minVersion: '10.0'\n    reason: 'a'\n"
            + "  - id: 'i1'\n    maxExclusive: '11.0'\n    reason: 'b'\n",
            "applicability.yaml");
        duplicate.Should().Throw<OptimizeCatalogException>().WithMessage("*重复*");

        var badVersion = () => OptimizeApplicabilityMap.Parse(
            ApplicabilityHeader + "entries:\n  - id: 'i1'\n    minVersion: 'abc'\n    reason: 'a'\n",
            "applicability.yaml");
        badVersion.Should().Throw<OptimizeCatalogException>().WithMessage("*minVersion*");

        var noRange = () => OptimizeApplicabilityMap.Parse(
            ApplicabilityHeader + "entries:\n  - id: 'i1'\n    reason: 'a'\n",
            "applicability.yaml");
        noRange.Should().Throw<OptimizeCatalogException>().WithMessage("*至少提供一个*");

        var reversed = () => OptimizeApplicabilityMap.Parse(
            ApplicabilityHeader
            + "entries:\n  - id: 'i1'\n    minVersion: '10.0.22000'\n    maxExclusive: '10.0'\n    reason: 'a'\n",
            "applicability.yaml");
        reversed.Should().Throw<OptimizeCatalogException>().WithMessage("*minVersion 必须小于*");
    }

    [Fact]
    public void Applicability_ValidateAgainst_Rejects_Unknown_Item_And_Catalog()
    {
        var map = OptimizeApplicabilityMap.Parse(
            ApplicabilityHeader
            + "catalogEntries:\n  - catalog: 'missing'\n    minVersion: '10.0'\n    reason: 'x'\n"
            + "entries:\n  - id: 'missing-item'\n    minVersion: '10.0'\n    reason: 'y'\n",
            "applicability.yaml");
        var catalogs = new List<OptimizeCatalog>
        {
            new()
            {
                SchemaVersion = 1,
                Kind = OptimizeCatalogLoader.ExpectedKind,
                Metadata = new OptimizeCatalogMetadata { Id = "c1", DisplayName = "C", Description = "D" },
                Groups = []
            }
        };

        var act = () => map.ValidateAgainst(catalogs);

        act.Should().Throw<OptimizeCatalogException>().WithMessage("*覆盖条目不存在*");
    }

    [Fact]
    public void ConflictMap_Parse_And_Contains_Is_Order_Insensitive_And_Rejects_Bad_Entries()
    {
        var map = OptimizeConflictMap.Parse(
            ConflictHeader
            + "entries:\n"
            + "  - items: ['b', 'a']\n    kind: 'opposite'\n    reason: '方向相反'\n",
            "conflicts.yaml");
        map.Contains("a", "b").Should().BeTrue();
        map.Contains("b", "a").Should().BeTrue();
        map.Contains("a", "c").Should().BeFalse();

        var duplicate = () => OptimizeConflictMap.Parse(
            ConflictHeader
            + "entries:\n"
            + "  - items: ['a', 'b']\n    kind: 'opposite'\n    reason: 'x'\n"
            + "  - items: ['b', 'a']\n    kind: 'opposite'\n    reason: 'y'\n",
            "conflicts.yaml");
        duplicate.Should().Throw<OptimizeCatalogException>().WithMessage("*重复*");

        var badKind = () => OptimizeConflictMap.Parse(
            ConflictHeader + "entries:\n  - items: ['a', 'b']\n    kind: 'same'\n    reason: 'x'\n",
            "conflicts.yaml");
        badKind.Should().Throw<OptimizeCatalogException>().WithMessage("*kind*");
    }

    [Fact]
    public void Repository_Overrides_Validate_And_No_Duplicate_Names_Or_Unregistered_Overlaps_Per_Os()
    {
        var (catalogs, mergeMap, applicability, conflicts) = LoadRepository();
        mergeMap.ValidateAgainst(catalogs);
        applicability.ValidateAgainst(catalogs);
        conflicts.ValidateAgainst(catalogs);
        foreach (var os in new[]
                 {
                     new ImageOsInfo(6, 1, 7601), new ImageOsInfo(6, 2, 9200), new ImageOsInfo(6, 3, 9600),
                     new ImageOsInfo(10, 0, 19045), new ImageOsInfo(10, 0, 22621), new ImageOsInfo(10, 0, 26100),
                     new ImageOsInfo(10, 0, 28000)
                 })
        {
            OptimizeConsistencyAudit.FindNameDuplicates(catalogs, mergeMap, applicability, os)
                .Should().BeEmpty($"{os.VersionText} 上不应出现同名重复项");
            OptimizeConsistencyAudit.FindTargetOverlaps(catalogs, mergeMap, applicability, os)
                .Where(pair => !conflicts.Contains(pair.Left, pair.Right))
                .Should().BeEmpty($"{os.VersionText} 上同目标重叠项必须登记到 conflicts.yaml");
        }
    }

    [Fact]
    public void Repository_Win10_Hides_Win11_Only_And_Legacy_Items_But_Keeps_Xiaoyuer()
    {
        var (catalogs, mergeMap, applicability, _) = LoadRepository();
        var ids = VisibleIds(catalogs, mergeMap, applicability, new ImageOsInfo(10, 0, 19045));

        ids.Should().Contain("xy-1-2", "Win10 上小鱼儿清单仍可用");
        ids.Should().NotContain(["g05-i24", "we-4-02", "we-4-03", "we-2-02", "we-2-05", "we-5-04"], "Win11 专属项不应出现在 Win10");
        ids.Should().NotContain(["g14-i07", "g14-i08", "g14-i09", "g06-i01", "g06-i02", "g09-i11", "g09-i07", "g09-i12", "g16-i04", "g05-i16"], "Win7/8/8.1 专属项不应出现在 Win10");
        ids.Should().Contain(["g11-i01", "g11-i15", "xy-6-4"], "Win10 仍带 IE11，相关 IE 设置可用");
    }

    [Fact]
    public void Repository_Win11_23H2_Hides_Win10Only_And_Keeps_Xiaoyuer()
    {
        var (catalogs, mergeMap, applicability, _) = LoadRepository();
        var ids = VisibleIds(catalogs, mergeMap, applicability, new ImageOsInfo(10, 0, 22621));

        ids.Should().Contain("xy-1-2", "Win11 23H2 仍可用小鱼儿清单");
        ids.Should().Contain("g05-i24", "Win11 新右键菜单项应显示");
        ids.Should().NotContain(["g01-i01", "g01-i09", "xy-7-3", "xy-1-37", "g11-i01", "g11-i15", "xy-6-4", "xy-6-30", "g06-i04", "g15-i01"], "Win11 已移除的 Win10/IE 项应隐藏");
    }

    [Fact]
    public void Repository_Win11_24H2_And_Later_Hide_Entire_Xiaoyuer_Catalog()
    {
        var (catalogs, mergeMap, applicability, _) = LoadRepository();
        foreach (var build in new[] { 26100, 28000 })
        {
            var ids = VisibleIds(catalogs, mergeMap, applicability, new ImageOsInfo(10, 0, build));
            ids.Where(id => id.StartsWith("xy-", StringComparison.Ordinal))
                .Should().BeEmpty($"Win11 24H2+ (build {build}) 小鱼儿yr 一键优化不可用，整份清单应隐藏");
            ids.Should().Contain("g05-i24");
        }
    }

    [Fact]
    public void FilterSelection_Drops_Hidden_And_Xiaoyuer_24H2_Selections()
    {
        var (catalogs, mergeMap, applicability, _) = LoadRepository();
        var selection = new OptimizeCatalogSelection
        {
            EnabledItems = ["xy-1-2", "g11-i01", "g05-i24"],
            ComboOptions = { ["g14-i05"] = "g14-i05-o01" }
        };

        var win11 = OptimizeConsistencyAudit.FilterSelection(
            catalogs, selection, mergeMap, applicability, new ImageOsInfo(10, 0, 26100));
        win11.EnabledItems.Should().Equal(["g05-i24"]);
        win11.ComboOptions.Should().BeEmpty();

        var win10 = OptimizeConsistencyAudit.FilterSelection(
            catalogs, selection, mergeMap, applicability, new ImageOsInfo(10, 0, 19045));
        win10.EnabledItems.Should().Equal(["xy-1-2", "g11-i01"]);
    }

    [Fact]
    public void Unknown_ImageOs_Hides_Conditioned_Items_And_Shows_Unconditional_Items()
    {
        OptimizeConditionEvaluator.IsVisible(null, null).Should().BeTrue();
        OptimizeConditionEvaluator.IsVisible(
            new OptimizeCondition { Kind = "os", Op = ">=", Version = "10.0" }, null).Should().BeFalse();
        OptimizeConditionEvaluator.IsVisible(
            new OptimizeCondition { Kind = "os", Op = ">=", Version = "10.0" }, new ImageOsInfo(10, 0, 19045))
            .Should().BeTrue();
    }

    private static HashSet<string> VisibleIds(
        IReadOnlyList<OptimizeCatalog> catalogs,
        OptimizeMergeMap mergeMap,
        OptimizeApplicabilityMap applicability,
        ImageOsInfo os)
        => OptimizeConsistencyAudit.VisibleItems(catalogs, mergeMap, applicability, os)
            .Select(item => item.Id!)
            .ToHashSet(StringComparer.Ordinal);

    private static (
        IReadOnlyList<OptimizeCatalog> Catalogs,
        OptimizeMergeMap MergeMap,
        OptimizeApplicabilityMap Applicability,
        OptimizeConflictMap Conflicts) LoadRepository()
    {
        var root = FindOptimizeRoot();
        var overrideRoot = Path.Combine(root, "overrides");
        return (
            OptimizeCatalogLoader.LoadDirectory(root),
            OptimizeMergeMap.Load(Path.Combine(overrideRoot, "merges.yaml")),
            OptimizeApplicabilityMap.Load(Path.Combine(overrideRoot, "applicability.yaml")),
            OptimizeConflictMap.Load(Path.Combine(overrideRoot, "conflicts.yaml")));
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

        throw new InvalidOperationException("未找到 manifests/optimize。");
    }
}
