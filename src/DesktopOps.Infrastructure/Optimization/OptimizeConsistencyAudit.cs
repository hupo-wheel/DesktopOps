using System.Text.RegularExpressions;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>按目标镜像可见性审计：重名重复项与同目标冲突。</summary>
public static partial class OptimizeConsistencyAudit
{
    /// <summary>返回指定目标系统下可见且未合并的条目。</summary>
    public static IReadOnlyList<OptimizeItem> VisibleItems(
        IReadOnlyList<OptimizeCatalog> catalogs,
        OptimizeMergeMap? mergeMap,
        OptimizeApplicabilityMap? applicability,
        Images.ImageOsInfo? imageOs)
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        var result = new List<OptimizeItem>();
        foreach (var catalog in catalogs)
        {
            var catalogId = catalog.Metadata?.Id;
            foreach (var item in catalog.AllItems())
            {
                if (item.Id is null || mergeMap?.IsMerged(item.Id) == true)
                {
                    continue;
                }

                var condition = applicability?.EffectiveCondition(catalogId, item) ?? item.Condition;
                if (OptimizeConditionEvaluator.IsVisible(condition, imageOs))
                {
                    result.Add(item);
                }
            }
        }

        return result;
    }

    /// <summary>按目标系统可见性过滤用户选择（隐藏项与不可见组合项不再进入首登脚本）。</summary>
    public static OptimizeCatalogSelection FilterSelection(
        IReadOnlyList<OptimizeCatalog> catalogs,
        OptimizeCatalogSelection selection,
        OptimizeMergeMap? mergeMap,
        OptimizeApplicabilityMap? applicability,
        Images.ImageOsInfo? imageOs)
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        ArgumentNullException.ThrowIfNull(selection);
        var visible = new HashSet<string>(StringComparer.Ordinal);
        foreach (var catalog in catalogs)
        {
            var catalogId = catalog.Metadata?.Id;
            foreach (var item in catalog.AllItems())
            {
                if (item.Id is null || mergeMap?.IsMerged(item.Id) == true)
                {
                    continue;
                }

                var condition = applicability?.EffectiveCondition(catalogId, item) ?? item.Condition;
                if (OptimizeConditionEvaluator.IsVisible(condition, imageOs))
                {
                    visible.Add(item.Id);
                }
            }
        }

        var result = new OptimizeCatalogSelection
        {
            EnabledItems = selection.EnabledItems.Where(visible.Contains).Distinct(StringComparer.Ordinal).ToList()
        };
        foreach (var (itemId, optionId) in selection.ComboOptions)
        {
            if (visible.Contains(itemId))
            {
                result.ComboOptions[itemId] = optionId;
            }
        }

        return result;
    }

    /// <summary>规范化显示名：移除作者括号、前导星号与标点空白并转小写。</summary>
    public static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var text = AuthorRegex().Replace(name, string.Empty);
        text = ParenthesisRegex().Replace(text, string.Empty);
        text = text.TrimStart('*', ' ');
        text = PunctuationRegex().Replace(text, string.Empty);
        return text.ToLowerInvariant();
    }

    /// <summary>查找同一目标系统下规范名重复的可见条目。</summary>
    public static IReadOnlyList<string> FindNameDuplicates(
        IReadOnlyList<OptimizeCatalog> catalogs,
        OptimizeMergeMap? mergeMap,
        OptimizeApplicabilityMap? applicability,
        Images.ImageOsInfo? imageOs)
    {
        var duplicates = new List<string>();
        foreach (var group in VisibleItems(catalogs, mergeMap, applicability, imageOs)
            .GroupBy(item => NormalizeName(item.Name))
            .Where(group => group.Key.Length > 0 && group.Count() > 1))
        {
            duplicates.Add(group.Key + "：" + string.Join("/", group.Select(item => item.Id)));
        }

        return duplicates;
    }

    /// <summary>查找同注册表目标（key + value）重叠的可见复选框条目对。</summary>
    public static IReadOnlyList<(string Left, string Right, string Target)> FindTargetOverlaps(
        IReadOnlyList<OptimizeCatalog> catalogs,
        OptimizeMergeMap? mergeMap,
        OptimizeApplicabilityMap? applicability,
        Images.ImageOsInfo? imageOs)
    {
        var targets = new Dictionary<(string Hive, string Key, string Name), HashSet<string>>();
        foreach (var item in VisibleItems(catalogs, mergeMap, applicability, imageOs)
            .Where(item => item.Kind == "checkbox"))
        {
            foreach (var operation in item.Operations)
            {
                if (operation.Kind is not ("regWrite" or "regDelete"))
                {
                    continue;
                }

                var key = ((operation.Hive ?? string.Empty).ToLowerInvariant(),
                    (operation.Key ?? string.Empty).ToLowerInvariant(),
                    (operation.Name ?? string.Empty).ToLowerInvariant());
                if (!targets.TryGetValue(key, out var ids))
                {
                    ids = new HashSet<string>(StringComparer.Ordinal);
                    targets[key] = ids;
                }

                ids.Add(item.Id!);
            }
        }

        var pairs = new Dictionary<(string Left, string Right), List<string>>();
        foreach (var (target, ids) in targets)
        {
            var list = ids.OrderBy(id => id, StringComparer.Ordinal).ToList();
            for (var i = 0; i < list.Count; i++)
            for (var j = i + 1; j < list.Count; j++)
            {
                var pair = (list[i], list[j]);
                if (!pairs.TryGetValue(pair, out var targetList))
                {
                    targetList = [];
                    pairs[pair] = targetList;
                }

                targetList.Add(target.Hive + "\\" + target.Key + "\\" + target.Name);
            }
        }

        return pairs
            .Select(pair => (pair.Key.Left, pair.Key.Right, string.Join("；", pair.Value.Distinct())))
            .OrderBy(item => item.Left, StringComparer.Ordinal)
            .ThenBy(item => item.Right, StringComparer.Ordinal)
            .ToList();
    }

    [GeneratedRegex(@"[（(]\s*(by|作者)[^）)]*[）)]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuthorRegex();

    [GeneratedRegex(@"[（(][^）)]*[）)]", RegexOptions.CultureInvariant)]
    private static partial Regex ParenthesisRegex();

    [GeneratedRegex(@"[\s\p{P}\p{S}]", RegexOptions.CultureInvariant)]
    private static partial Regex PunctuationRegex();
}
