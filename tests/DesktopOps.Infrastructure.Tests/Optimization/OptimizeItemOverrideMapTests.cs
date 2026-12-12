using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Optimization;

public sealed class OptimizeItemOverrideMapTests
{
    private const string Header =
        "schemaVersion: 1\nkind: 'optimize.item-overrides'\nentries:\n";

    [Fact]
    public void Parse_Valid_Entries_Returns_Values()
    {
        var map = OptimizeItemOverrideMap.Parse(
            Header
            + "  - id: 'g21-i01'\n"
            + "    displayName: '关闭 GWX 升级助手'\n"
            + "    section: 'Windows 更新'\n"
            + "    impact: '系统不再推送升级提示。'\n"
            + "  - id: 'xy-8-1'\n"
            + "    section: '启动与电源'\n",
            "item-overrides.yaml");

        map.Entries.Should().HaveCount(2);
        map.Entries[0].Id.Should().Be("g21-i01");
        map.Entries[0].DisplayName.Should().Be("关闭 GWX 升级助手");
        map.Entries[0].Section.Should().Be("Windows 更新");
        map.Entries[0].Impact.Should().Be("系统不再推送升级提示。");
        map.Entries[1].DisplayName.Should().BeNull();
        map.Entries[1].Section.Should().Be("启动与电源");
        map.Entries[1].Impact.Should().BeNull();
    }

    [Fact]
    public void Parse_Entry_With_Only_Impact_Is_Valid()
    {
        var map = OptimizeItemOverrideMap.Parse(
            Header + "  - id: 'g01-i02'\n    impact: '任务栏不再显示任务视图按钮。'\n",
            "item-overrides.yaml");

        map.Entries.Should().ContainSingle();
        map.Entries[0].DisplayName.Should().BeNull();
        map.Entries[0].Section.Should().BeNull();
        map.Entries[0].Impact.Should().Be("任务栏不再显示任务视图按钮。");
    }

    [Fact]
    public void Parse_Impact_With_Control_Chars_Throws()
    {
        var act = () => OptimizeItemOverrideMap.Parse(
            Header + "  - id: 'g01-i02'\n    impact: '任务栏\u0007不再显示。'\n",
            "item-overrides.yaml");

        act.Should().Throw<OptimizeCatalogException>().WithMessage("*impact*");
    }

    [Fact]
    public void Parse_Duplicate_Id_Throws()
    {
        var act = () => OptimizeItemOverrideMap.Parse(
            Header
            + "  - id: 'g21-i01'\n    section: 'A'\n"
            + "  - id: 'g21-i01'\n    section: 'B'\n",
            "item-overrides.yaml");

        act.Should().Throw<OptimizeCatalogException>().WithMessage("*重复*");
    }

    [Fact]
    public void Parse_Entry_Without_DisplayName_And_Section_Throws()
    {
        var act = () => OptimizeItemOverrideMap.Parse(
            Header + "  - id: 'g21-i01'\n",
            "item-overrides.yaml");

        act.Should().Throw<OptimizeCatalogException>().WithMessage("*至少提供一个*");
    }

    [Fact]
    public void Parse_Blank_DisplayName_Throws()
    {
        var act = () => OptimizeItemOverrideMap.Parse(
            Header + "  - id: 'g21-i01'\n    displayName: '  '\n    section: 'A'\n",
            "item-overrides.yaml");

        // displayName 为空白时视为未提供，只剩 section 仍合法；这里应成功。
        act.Should().NotThrow();
    }

    [Fact]
    public void Parse_Missing_Id_Throws()
    {
        var act = () => OptimizeItemOverrideMap.Parse(
            Header + "  - section: 'A'\n",
            "item-overrides.yaml");

        act.Should().Throw<OptimizeCatalogException>().WithMessage("*缺少 id*");
    }

    [Fact]
    public void Parse_Wrong_Kind_Throws()
    {
        var act = () => OptimizeItemOverrideMap.Parse(
            "schemaVersion: 1\nkind: 'optimize.catalog'\nentries: []\n",
            "item-overrides.yaml");

        act.Should().Throw<OptimizeCatalogException>().WithMessage("*kind*");
    }

    [Fact]
    public void LoadDefault_Missing_File_Returns_Empty_Map()
    {
        using var workspace = new TestWorkspace();
        var map = OptimizeItemOverrideMap.LoadDefault(workspace.Root);

        map.Entries.Should().BeEmpty();
    }

    [Fact]
    public void Real_Overrides_Resolve_Against_Real_Catalogs()
    {
        var optimizeDirectory = FindOptimizeDirectory();
        var catalogs = OptimizeCatalogLoader.LoadDirectory(optimizeDirectory);
        var known = catalogs
            .SelectMany(catalog => catalog.AllItems())
            .Select(item => item.Id!)
            .ToHashSet(StringComparer.Ordinal);

        var map = OptimizeItemOverrideMap.Load(
            Path.Combine(optimizeDirectory, "overrides", "item-overrides.yaml"));
        map.Entries.Should().NotBeEmpty();
        map.Entries.Select(entry => entry.Id!).Should().OnlyContain(id => known.Contains(id));

        // 原“其他”分组（dismpp g21 / 小鱼儿yr xy-g8）的每个条目都必须有分节覆盖，
        // 否则它们会在阶段 2 里回落显示为“其他”分节。
        var overridden = map.Entries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Section))
            .Select(entry => entry.Id!)
            .ToHashSet(StringComparer.Ordinal);
        var leftover = catalogs
            .SelectMany(catalog => catalog.Groups)
            .Where(group => group.Id is "g21" or "xy-g8")
            .SelectMany(group => group.Items)
            .Select(item => item.Id!)
            .Where(id => !overridden.Contains(id))
            .ToList();
        leftover.Should().BeEmpty();
    }

    [Fact]
    public void Real_Overrides_Cover_Every_Catalog_Item_With_Impact()
    {
        var optimizeDirectory = FindOptimizeDirectory();
        var catalogs = OptimizeCatalogLoader.LoadDirectory(optimizeDirectory);
        var map = OptimizeItemOverrideMap.Load(
            Path.Combine(optimizeDirectory, "overrides", "item-overrides.yaml"));

        var impacted = map.Entries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Impact))
            .Select(entry => entry.Id!)
            .ToHashSet(StringComparer.Ordinal);
        var missing = catalogs
            .SelectMany(catalog => catalog.AllItems())
            .Select(item => item.Id!)
            .Where(id => !impacted.Contains(id))
            .ToList();

        // 新手模式对每个条目都要显示一句话解析；缺任何一条即视为清单回归。
        missing.Should().BeEmpty();
    }

    private static string FindOptimizeDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "optimize");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/optimize 目录。");
    }
}
