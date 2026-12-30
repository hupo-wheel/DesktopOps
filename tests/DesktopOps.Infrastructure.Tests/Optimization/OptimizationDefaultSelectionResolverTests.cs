using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Manifests.Debloat;
using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Optimization;

/// <summary>未配置系统优化时的默认选择解析：与优化页默认规则保持一致。</summary>
public sealed class OptimizationDefaultSelectionResolverTests
{
    [Fact]
    public void BuildDefaultDebloatSelection_UsesManifestRemovals_And_ExcludesDisabledGroups()
    {
        var root = FindRepoRoot();
        var set = DebloatManifestLoader.Load(Path.Combine(root, "manifests", "debloat"));
        var defaults = OptimizeDefaultsMap.LoadDefault(root);

        var selection = OptimizationDefaultSelectionResolver.BuildDefaultDebloatSelection(set, defaults);

        selection.AppxEnabled.Should().BeTrue();
        selection.AppxPackages.Should().Equal(DebloatCatalog.AppxRemovalNames(set));
        selection.OptimizeEnabled.Should().BeTrue();
        selection.OptimizeGroups.Should().NotContain("搜索与联机内容");
        selection.OptimizeGroups.Should().Contain(DebloatCatalog.OptimizeGroups(set)
            .Where(group => group != "搜索与联机内容"));
        selection.DefenderEnabled.Should().BeTrue();
        selection.DefenderGroups.Should().Equal(DebloatCatalog.DefenderGroups);
    }

    [Fact]
    public void ResolveDebloatSelection_DistinguishesUnconfigured_From_ExplicitEmpty()
    {
        var root = FindRepoRoot();
        var set = DebloatManifestLoader.Load(Path.Combine(root, "manifests", "debloat"));
        var defaults = OptimizeDefaultsMap.LoadDefault(root);
        var explicitSelection = new DebloatSelection(true, ["Microsoft.BingNews"], true, ["UI"], false, []);

        var unconfigured = OptimizationDefaultSelectionResolver.ResolveDebloatSelection(null, false, set, defaults);
        var configuredEmpty = OptimizationDefaultSelectionResolver.ResolveDebloatSelection(null, true, set, defaults);
        var explicitResult = OptimizationDefaultSelectionResolver.ResolveDebloatSelection(
            explicitSelection,
            false,
            set,
            defaults);

        unconfigured.AppxPackages.Should().NotBeEmpty();
        configuredEmpty.Should().BeSameAs(OptimizationDefaultSelectionResolver.EmptyDebloatSelection);
        configuredEmpty.AppxEnabled.Should().BeFalse();
        configuredEmpty.OptimizeEnabled.Should().BeFalse();
        configuredEmpty.DefenderEnabled.Should().BeFalse();
        explicitResult.Should().BeSameAs(explicitSelection);
    }

    [Fact]
    public void BuildDefaultCatalogSelection_IsNonEmpty_And_RespectsVisibility_And_Merge()
    {
        var root = FindRepoRoot();
        var optimizeDirectory = Path.Combine(root, "manifests", "optimize");
        var catalogs = OptimizeCatalogLoader.LoadDirectory(optimizeDirectory).ToList();
        var defaults = OptimizeDefaultsMap.LoadDefault(root);
        var mergeMap = OptimizeMergeMap.LoadDefault(root);
        var applicability = OptimizeApplicabilityMap.LoadDefault(root);
        var taxonomy = OptimizeTaxonomyMap.LoadDefault(root);
        var imageOs = new ImageOsInfo(10, 0, 19045, "Windows 10", false);

        var selection = OptimizationDefaultSelectionResolver.BuildDefaultCatalogSelection(
            catalogs,
            defaults,
            mergeMap,
            applicability,
            taxonomy,
            imageOs);
        var visible = OptimizeConsistencyAudit.VisibleItems(catalogs, mergeMap, applicability, imageOs);
        var visibleIds = visible.Where(item => item.Id is not null).Select(item => item.Id!).ToHashSet(StringComparer.Ordinal);

        selection.IsEmpty.Should().BeFalse();
        selection.EnabledItems.Should().NotBeEmpty();
        selection.ComboOptions.Should().NotBeEmpty();
        selection.EnabledItems.Should().OnlyContain(id => visibleIds.Contains(id));
        selection.ComboOptions.Keys.Should().OnlyContain(id => visibleIds.Contains(id));
        selection.EnabledItems.Should().Contain(defaults.EnabledItems.Where(visibleIds.Contains));
        foreach (var (itemId, optionId) in defaults.ComboOptions.Where(pair => visibleIds.Contains(pair.Key)))
        {
            selection.ComboOptions.Should().ContainKey(itemId).WhoseValue.Should().Be(optionId);
        }
    }

    [Fact]
    public void BuildDefaultCatalogSelection_Does_Not_Expose_Hidden_System_Files()
    {
        var root = FindRepoRoot();
        var optimizeDirectory = Path.Combine(root, "manifests", "optimize");
        var catalogs = OptimizeCatalogLoader.LoadDirectory(optimizeDirectory).ToList();
        var defaults = OptimizeDefaultsMap.LoadDefault(root);
        var mergeMap = OptimizeMergeMap.LoadDefault(root);
        var applicability = OptimizeApplicabilityMap.LoadDefault(root);
        var taxonomy = OptimizeTaxonomyMap.LoadDefault(root);
        var imageOs = new ImageOsInfo(10, 0, 19045, "Windows 10", false);

        var selection = OptimizationDefaultSelectionResolver.BuildDefaultCatalogSelection(
            catalogs,
            defaults,
            mergeMap,
            applicability,
            taxonomy,
            imageOs);

        catalogs.Should().Contain(catalog => catalog.AllItems().Any(item => item.Id == "g05-i03"));
        defaults.EnabledItems.Should().NotContain("g05-i03");
        selection.EnabledItems.Should().NotContain("g05-i03");
    }

    [Fact]
    public void ResolveCatalogSelection_DistinguishesUnconfigured_From_ExplicitEmpty()
    {
        var root = FindRepoRoot();
        var optimizeDirectory = Path.Combine(root, "manifests", "optimize");
        var catalogs = OptimizeCatalogLoader.LoadDirectory(optimizeDirectory).ToList();
        var defaults = OptimizeDefaultsMap.LoadDefault(root);
        var mergeMap = OptimizeMergeMap.LoadDefault(root);
        var applicability = OptimizeApplicabilityMap.LoadDefault(root);
        var taxonomy = OptimizeTaxonomyMap.LoadDefault(root);
        var imageOs = new ImageOsInfo(10, 0, 19045, "Windows 10", false);

        var unconfigured = OptimizationDefaultSelectionResolver.ResolveCatalogSelection(
            null, false, catalogs, defaults, mergeMap, applicability, taxonomy, imageOs);
        var configuredEmpty = OptimizationDefaultSelectionResolver.ResolveCatalogSelection(
            null, true, catalogs, defaults, mergeMap, applicability, taxonomy, imageOs);

        unconfigured.IsEmpty.Should().BeFalse();
        configuredEmpty.IsEmpty.Should().BeTrue();
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var debloat = Path.Combine(directory.FullName, "manifests", "debloat", "appx-selection.yaml");
            var optimize = Path.Combine(directory.FullName, "manifests", "optimize", "dismpp-catalog.yaml");
            if (File.Exists(debloat) && File.Exists(optimize))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到仓库 manifests 目录。");
    }
}
