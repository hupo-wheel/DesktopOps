using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Manifests.Debloat;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>
/// 系统优化“未配置时”的有效默认选择解析：把清单默认项、基础优化默认分组与安全阶段默认项统一到一处，
/// 供优化页显示与部署计划/首登命令生成共用，避免两边默认规则漂移。
/// </summary>
public static class OptimizationDefaultSelectionResolver
{
    /// <summary>用户明确全不选时使用的空去臃肿选择。</summary>
    public static DebloatSelection EmptyDebloatSelection { get; } =
        new(false, [], false, [], false, []);

    /// <summary>判断基础优化分组是否默认勾选（不在 defaults.yaml 的 disabledDebloatGroups 中即默认勾选）。</summary>
    /// <param name="defaults">默认勾选配置（可为空）。</param>
    /// <param name="groupKey">基础优化分组名。</param>
    /// <returns>默认勾选时返回 true。</returns>
    public static bool IsDefaultDebloatGroupEnabled(OptimizeDefaultsMap? defaults, string? groupKey)
        => defaults is null
            || !defaults.DisabledDebloatGroups.Contains(groupKey ?? string.Empty, StringComparer.Ordinal);

    /// <summary>构造未配置时的默认去臃肿选择：AppX 删除名单去掉保护项、基础优化排除默认禁用分组、Defender 全选。</summary>
    /// <param name="set">已校验的 debloat 清单。</param>
    /// <param name="defaults">默认勾选配置（可为空）。</param>
    /// <returns>默认选择。</returns>
    public static DebloatSelection BuildDefaultDebloatSelection(
        DebloatManifestSet set,
        OptimizeDefaultsMap? defaults)
    {
        ArgumentNullException.ThrowIfNull(set);
        var protectedNames = new HashSet<string>(
            set.AppxSelection.Protected.Where(static name => !string.IsNullOrWhiteSpace(name)),
            StringComparer.OrdinalIgnoreCase);
        var appxPackages = set.AppxSelection.Packages
            .Where(static package => package.Remove == true && !string.IsNullOrWhiteSpace(package.Name))
            .Select(static package => package.Name!)
            .Where(name => !protectedNames.Contains(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var optimizeGroups = DebloatCatalog.OptimizeGroups(set)
            .Where(group => IsDefaultDebloatGroupEnabled(defaults, group))
            .ToList();
        return new DebloatSelection(
            AppxEnabled: appxPackages.Count > 0,
            AppxPackages: appxPackages,
            OptimizeEnabled: optimizeGroups.Count > 0,
            OptimizeGroups: optimizeGroups,
            DefenderEnabled: true,
            DefenderGroups: DebloatCatalog.DefenderGroups.ToList());
    }

    /// <summary>解析有效去臃肿选择：显式选择优先；null + 已配置视为全不选；null + 未配置取默认值。</summary>
    /// <param name="selection">会话中的选择。</param>
    /// <param name="configured">是否已在优化页配置过。</param>
    /// <param name="set">已校验的 debloat 清单。</param>
    /// <param name="defaults">默认勾选配置（可为空）。</param>
    /// <returns>有效选择。</returns>
    public static DebloatSelection ResolveDebloatSelection(
        DebloatSelection? selection,
        bool configured,
        DebloatManifestSet set,
        OptimizeDefaultsMap? defaults)
    {
        ArgumentNullException.ThrowIfNull(set);
        if (selection is not null)
        {
            return selection;
        }

        return configured
            ? EmptyDebloatSelection
            : BuildDefaultDebloatSelection(set, defaults);
    }

    /// <summary>判断目录复选条目是否默认勾选（安全阶段默认全选，其余看 defaults.yaml 的 enabledItems）。</summary>
    /// <param name="defaults">默认勾选配置（可为空）。</param>
    /// <param name="itemId">条目标识。</param>
    /// <param name="securityPhase">条目是否属于安全阶段。</param>
    /// <returns>默认勾选时返回 true。</returns>
    public static bool IsDefaultCatalogCheckboxEnabled(
        OptimizeDefaultsMap? defaults,
        string? itemId,
        bool securityPhase)
    {
        if (securityPhase)
        {
            return true;
        }

        return defaults is not null
            && itemId is not null
            && defaults.EnabledItems.Contains(itemId, StringComparer.Ordinal);
    }

    /// <summary>解析目录组合条目的默认选项（安全阶段取第二个选项，缺省取第一个；其余看 defaults.yaml 的 comboOptions）。</summary>
    /// <param name="defaults">默认勾选配置（可为空）。</param>
    /// <param name="itemId">条目标识。</param>
    /// <param name="securityPhase">条目是否属于安全阶段。</param>
    /// <param name="optionIds">条目选项标识（按显示顺序）。</param>
    /// <returns>默认选项标识；无可用选项时返回 null。</returns>
    public static string? ResolveDefaultComboOptionId(
        OptimizeDefaultsMap? defaults,
        string? itemId,
        bool securityPhase,
        IReadOnlyList<string?> optionIds)
    {
        ArgumentNullException.ThrowIfNull(optionIds);
        if (securityPhase)
        {
            return optionIds.Skip(1).FirstOrDefault(static id => !string.IsNullOrWhiteSpace(id))
                ?? optionIds.FirstOrDefault(static id => !string.IsNullOrWhiteSpace(id));
        }

        if (defaults is not null
            && itemId is not null
            && defaults.ComboOptions.TryGetValue(itemId, out var configured)
            && optionIds.Contains(configured, StringComparer.Ordinal))
        {
            return configured;
        }

        return null;
    }

    /// <summary>构造未配置时的默认优化目录选择（defaults.yaml + 安全阶段默认 + 可见性/合并归一）。</summary>
    /// <param name="catalogs">已加载的优化目录。</param>
    /// <param name="defaults">默认勾选配置（可为空）。</param>
    /// <param name="mergeMap">合并表（可为空）。</param>
    /// <param name="applicability">适用性覆盖（可为空）。</param>
    /// <param name="taxonomy">阶段分类映射（可为空；为空时无法识别安全阶段）。</param>
    /// <param name="imageOs">目标镜像版本（可为空）。</param>
    /// <returns>默认选择（已归一）。</returns>
    public static OptimizeCatalogSelection BuildDefaultCatalogSelection(
        IReadOnlyList<OptimizeCatalog> catalogs,
        OptimizeDefaultsMap? defaults,
        OptimizeMergeMap? mergeMap,
        OptimizeApplicabilityMap? applicability,
        OptimizeTaxonomyMap? taxonomy,
        ImageOsInfo? imageOs)
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        var visible = OptimizeConsistencyAudit.VisibleItems(catalogs, mergeMap, applicability, imageOs);
        var visibleById = visible
            .Where(static item => !string.IsNullOrWhiteSpace(item.Id))
            .ToDictionary(static item => item.Id!, StringComparer.Ordinal);
        var securityIds = ResolveSecurityItemIds(catalogs, taxonomy);
        var selection = new OptimizeCatalogSelection();
        var enabled = new HashSet<string>(StringComparer.Ordinal);

        foreach (var id in defaults?.EnabledItems ?? [])
        {
            if (!visibleById.TryGetValue(id, out var item)
                || !string.Equals(item.Kind, "checkbox", StringComparison.Ordinal))
            {
                continue;
            }

            if (enabled.Add(id))
            {
                selection.EnabledItems.Add(id);
            }
        }

        foreach (var (id, optionId) in defaults?.ComboOptions ?? [])
        {
            if (visibleById.TryGetValue(id, out var item)
                && string.Equals(item.Kind, "combo", StringComparison.Ordinal)
                && item.Options.Any(option => string.Equals(option.Id, optionId, StringComparison.Ordinal)))
            {
                selection.ComboOptions[id] = optionId;
            }
        }

        foreach (var item in visible)
        {
            if (item.Id is null || !securityIds.Contains(item.Id))
            {
                continue;
            }

            if (string.Equals(item.Kind, "combo", StringComparison.Ordinal))
            {
                if (!selection.ComboOptions.ContainsKey(item.Id))
                {
                    var optionId = ResolveDefaultComboOptionId(
                        defaults,
                        item.Id,
                        securityPhase: true,
                        item.Options.Select(static option => option.Id).ToList());
                    if (optionId is not null)
                    {
                        selection.ComboOptions[item.Id] = optionId;
                    }
                }

                continue;
            }

            if (string.Equals(item.Kind, "checkbox", StringComparison.Ordinal) && enabled.Add(item.Id))
            {
                selection.EnabledItems.Add(item.Id);
            }
        }

        var normalized = mergeMap?.Normalize(selection) ?? selection;
        return OptimizeConsistencyAudit.FilterSelection(catalogs, normalized, mergeMap, applicability, imageOs);
    }

    /// <summary>解析有效优化目录选择：显式选择优先；null + 已配置视为全不选；null + 未配置取默认值。</summary>
    /// <param name="selection">会话中的选择。</param>
    /// <param name="configured">是否已在优化页配置过。</param>
    /// <param name="catalogs">已加载的优化目录。</param>
    /// <param name="defaults">默认勾选配置（可为空）。</param>
    /// <param name="mergeMap">合并表（可为空）。</param>
    /// <param name="applicability">适用性覆盖（可为空）。</param>
    /// <param name="taxonomy">阶段分类映射（可为空）。</param>
    /// <param name="imageOs">目标镜像版本（可为空）。</param>
    /// <returns>有效选择。</returns>
    public static OptimizeCatalogSelection ResolveCatalogSelection(
        OptimizeCatalogSelection? selection,
        bool configured,
        IReadOnlyList<OptimizeCatalog> catalogs,
        OptimizeDefaultsMap? defaults,
        OptimizeMergeMap? mergeMap,
        OptimizeApplicabilityMap? applicability,
        OptimizeTaxonomyMap? taxonomy,
        ImageOsInfo? imageOs)
        => selection ?? (configured
            ? new OptimizeCatalogSelection()
            : BuildDefaultCatalogSelection(catalogs, defaults, mergeMap, applicability, taxonomy, imageOs));

    private static HashSet<string> ResolveSecurityItemIds(
        IReadOnlyList<OptimizeCatalog> catalogs,
        OptimizeTaxonomyMap? taxonomy)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (taxonomy is null)
        {
            return ids;
        }

        foreach (var catalog in catalogs)
        {
            var catalogId = catalog.Metadata?.Id;
            foreach (var group in catalog.Groups)
            {
                var groupPhase = taxonomy.ResolveGroup(catalogId, group.Id)?.Phase;
                foreach (var item in group.Items)
                {
                    if (item.Id is null)
                    {
                        continue;
                    }

                    var phase = taxonomy.ResolveItem(item.Id)?.Phase ?? groupPhase;
                    if (string.Equals(phase, "security", StringComparison.Ordinal))
                    {
                        ids.Add(item.Id);
                    }
                }
            }
        }

        return ids;
    }
}
