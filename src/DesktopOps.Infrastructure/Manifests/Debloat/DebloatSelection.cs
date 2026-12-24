namespace DesktopOps.Infrastructure.Manifests.Debloat;

/// <summary>三个阶段的用户选择：阶段开关 + 阶段内条目。</summary>
/// <param name="AppxEnabled">是否执行 AppX 清理。</param>
/// <param name="AppxPackages">选中的 AppX 包名（逐应用选择）。</param>
/// <param name="OptimizeEnabled">是否执行系统优化（注册表与计划任务）。</param>
/// <param name="OptimizeGroups">选中的优化分组。</param>
/// <param name="DefenderEnabled">是否执行 Defender 停用。</param>
/// <param name="DefenderGroups">选中的 Defender 子分组（tamperProtection/policies/services）。</param>
public sealed record DebloatSelection(
    bool AppxEnabled,
    IReadOnlyList<string> AppxPackages,
    bool OptimizeEnabled,
    IReadOnlyList<string> OptimizeGroups,
    bool DefenderEnabled,
    IReadOnlyList<string> DefenderGroups)
{
    /// <summary>判断 AppX 包是否被选中。</summary>
    /// <param name="packageName">包名。</param>
    /// <returns>是否选中。</returns>
    public bool IsAppxPackageSelected(string? packageName)
        => AppxEnabled && ContainsValue(AppxPackages, packageName);

    /// <summary>判断优化分组是否被选中。</summary>
    /// <param name="group">分组名。</param>
    /// <returns>是否选中。</returns>
    public bool IsOptimizeGroupSelected(string? group)
        => OptimizeEnabled && ContainsValue(OptimizeGroups, group);

    /// <summary>判断 Defender 子分组是否被选中。</summary>
    /// <param name="group">子分组名。</param>
    /// <returns>是否选中。</returns>
    public bool IsDefenderGroupSelected(string group)
        => DefenderEnabled && ContainsValue(DefenderGroups, group);

    private static bool ContainsValue(IReadOnlyList<string> values, string? value)
        => !string.IsNullOrWhiteSpace(value)
            && values.Contains(value, StringComparer.OrdinalIgnoreCase);
}

/// <summary>清单分组目录与选择过滤；过滤结果仅供脚本构建使用，不回写清单文件。</summary>
public static class DebloatCatalog
{
    /// <summary>Defender 篡改保护子分组。</summary>
    public const string DefenderTamperGroup = "tamperProtection";

    /// <summary>Defender 策略注册表子分组。</summary>
    public const string DefenderPoliciesGroup = "policies";

    /// <summary>Defender 服务子分组。</summary>
    public const string DefenderServicesGroup = "services";

    /// <summary>全部 Defender 子分组（固定顺序）。</summary>
    public static IReadOnlyList<string> DefenderGroups { get; } =
        [DefenderTamperGroup, DefenderPoliciesGroup, DefenderServicesGroup];

    /// <summary>枚举 AppX 分组（按清单出现顺序，仅包含 remove:true 的包）。</summary>
    /// <param name="set">清单集合。</param>
    /// <returns>分组名列表。</returns>
    public static IReadOnlyList<string> AppxGroups(DebloatManifestSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return DistinctOrdered(set.AppxSelection.Packages
            .Where(static package => package.Remove == true)
            .Select(static package => package.Group));
    }

    /// <summary>枚举可移除的 AppX 包（remove:true，按清单出现顺序）。</summary>
    /// <param name="set">清单集合。</param>
    /// <returns>可移除的包列表。</returns>
    public static IReadOnlyList<AppxPackageSelection> AppxRemovals(DebloatManifestSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return set.AppxSelection.Packages
            .Where(static package => package.Remove == true)
            .ToList();
    }

    /// <summary>枚举可移除的 AppX 包名（按清单出现顺序）。</summary>
    /// <param name="set">清单集合。</param>
    /// <returns>包名列表。</returns>
    public static IReadOnlyList<string> AppxRemovalNames(DebloatManifestSet set)
        => AppxRemovals(set).Select(static package => package.Name!).ToList();

    /// <summary>枚举系统优化分组（注册表 + 计划任务，按清单出现顺序）。</summary>
    /// <param name="set">清单集合。</param>
    /// <returns>分组名列表。</returns>
    public static IReadOnlyList<string> OptimizeGroups(DebloatManifestSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return DistinctOrdered(
            set.Optimizations.RegistryValues.Select(static item => item.Group)
                .Concat(set.Optimizations.ScheduledTasks.Select(static task => task.Group)));
    }

    /// <summary>把用户选择应用到清单，得到过滤后的集合。</summary>
    /// <param name="set">原始清单集合。</param>
    /// <param name="selection">用户选择。</param>
    /// <returns>过滤后的新集合；原集合不被修改。</returns>
    public static DebloatManifestSet Apply(DebloatManifestSet set, DebloatSelection selection)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(selection);

        var known = new Dictionary<string, AppxPackageSelection>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in set.AppxSelection.Packages)
        {
            if (package.Remove == true && package.Name is not null)
            {
                known[package.Name] = package;
            }
        }

        var protectedNames = new HashSet<string>(
            set.AppxSelection.Protected.Where(static name => !string.IsNullOrWhiteSpace(name)),
            StringComparer.OrdinalIgnoreCase);
        var appxPackages = new List<AppxPackageSelection>();
        if (selection.AppxEnabled)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in selection.AppxPackages)
            {
                if (string.IsNullOrWhiteSpace(name)
                    || protectedNames.Contains(name)
                    || !seen.Add(name))
                {
                    continue;
                }

                appxPackages.Add(known.TryGetValue(name, out var manifest)
                    ? manifest
                    : new AppxPackageSelection
                    {
                        Name = name,
                        DisplayName = name,
                        Remove = true,
                        Group = "其他应用",
                        Note = "probed"
                    });
            }
        }

        var appx = new AppxSelectionManifest
        {
            SchemaVersion = set.AppxSelection.SchemaVersion,
            Kind = set.AppxSelection.Kind,
            Metadata = set.AppxSelection.Metadata,
            Protected = set.AppxSelection.Protected,
            Packages = appxPackages
        };

        var optimizations = new OptimizationsManifest
        {
            SchemaVersion = set.Optimizations.SchemaVersion,
            Kind = set.Optimizations.Kind,
            Metadata = set.Optimizations.Metadata,
            DefenderPolicy = BuildDefender(set.Optimizations.DefenderPolicy, selection),
            RegistryValues = selection.OptimizeEnabled
                ? set.Optimizations.RegistryValues
                    .Where(item => selection.IsOptimizeGroupSelected(item.Group))
                    .ToList()
                : [],
            ScheduledTasks = selection.OptimizeEnabled
                ? set.Optimizations.ScheduledTasks
                    .Where(task => selection.IsOptimizeGroupSelected(task.Group))
                    .ToList()
                : []
        };

        return new DebloatManifestSet
        {
            RootDirectory = set.RootDirectory,
            AppxSelection = appx,
            Optimizations = optimizations
        };
    }

    private static DefenderPolicySection? BuildDefender(
        DefenderPolicySection? source,
        DebloatSelection selection)
    {
        if (!selection.DefenderEnabled || source is null || source.Enabled != true)
        {
            return null;
        }

        return new DefenderPolicySection
        {
            Enabled = source.Enabled,
            Mode = source.Mode,
            Note = source.Note,
            Order = source.Order,
            SecHealthUi = source.SecHealthUi,
            SecHealthUiNote = source.SecHealthUiNote,
            TamperProtection = selection.IsDefenderGroupSelected(DefenderTamperGroup)
                ? source.TamperProtection
                : null,
            Policies = selection.IsDefenderGroupSelected(DefenderPoliciesGroup)
                ? source.Policies
                : [],
            Services = selection.IsDefenderGroupSelected(DefenderServicesGroup)
                ? source.Services
                : [],
            DriversNotTouched = source.DriversNotTouched,
            DriversNote = source.DriversNote,
            RebootRequired = source.RebootRequired,
            Rollback = source.Rollback
        };
    }

    private static List<string> DistinctOrdered(IEnumerable<string?> groups)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var group in groups)
        {
            if (!string.IsNullOrWhiteSpace(group) && seen.Add(group))
            {
                result.Add(group);
            }
        }

        return result;
    }
}
