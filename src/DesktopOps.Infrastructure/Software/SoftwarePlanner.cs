using DesktopOps.Core.Software;

namespace DesktopOps.Infrastructure.Software;

/// <summary>根据清单规则展开依赖、自动随带、互斥校验并生成有序安装计划。</summary>
public sealed class SoftwarePlanner : ISoftwarePlanner
{
    private readonly string _manifestPath;

    /// <summary>创建计划生成器。</summary>
    public SoftwarePlanner(string manifestPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        _manifestPath = manifestPath;
    }

    /// <inheritdoc />
    public Task<SoftwareInstallPlan> PlanAsync(
        SoftwareSelectionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var index = SoftwareCatalogIndex.Load(_manifestPath);
            return Task.FromResult(BuildPlan(index, request));
        }
        catch (Exception exception) when (exception is SoftwareCatalogException or IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(new SoftwareInstallPlan(
                false,
                "软件清单加载失败：" + exception.Message,
                Array.Empty<string>(),
                Array.Empty<SoftwarePlanStep>(),
                Array.Empty<string>()));
        }
    }

    internal static SoftwareInstallPlan BuildPlan(SoftwareCatalogIndex index, SoftwareSelectionRequest request)
    {
        var selected = new HashSet<string>(StringComparer.Ordinal);
        var excluded = new HashSet<string>(request.ExcludedIds ?? Array.Empty<string>(), StringComparer.Ordinal);
        var warnings = new List<string>();
        var unknown = new List<string>();
        foreach (var id in request.SelectedIds ?? Array.Empty<string>())
        {
            if (!index.ById.ContainsKey(id))
            {
                unknown.Add(id);
            }
            else if (!excluded.Contains(id))
            {
                selected.Add(id);
            }
        }

        if (unknown.Count > 0)
        {
            return Invalid("包含未知的软件标识：" + string.Join("、", unknown));
        }

        foreach (var id in excluded)
        {
            if (!index.ById.ContainsKey(id))
            {
                return Invalid("包含未知的排除标识：" + id);
            }
        }

        var autoAdded = new HashSet<string>(StringComparer.Ordinal);
        bool changed;
        do
        {
            changed = false;
            foreach (var item in index.Document.Items)
            {
                if (selected.Contains(item.Id!) || excluded.Contains(item.Id!))
                {
                    continue;
                }

                if (item.AutoSelectWith.Any(selected.Contains))
                {
                    selected.Add(item.Id!);
                    autoAdded.Add(item.Id!);
                    changed = true;
                }
            }

            foreach (var id in selected.ToArray())
            {
                var item = index.ById[id];
                foreach (var dependency in item.DependsOn)
                {
                    if (excluded.Contains(dependency))
                    {
                        return Invalid($"“{item.Name}”依赖“{index.ById[dependency].Name}”，但该依赖已被取消勾选。");
                    }

                    if (selected.Add(dependency))
                    {
                        autoAdded.Add(dependency);
                        changed = true;
                    }
                }
            }
        }
        while (changed);

        var groupViolations = selected
            .Select(id => index.ById[id])
            .Where(item => !string.IsNullOrWhiteSpace(item.SelectionGroup))
            .GroupBy(item => item.SelectionGroup!, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .ToList();
        if (groupViolations.Count > 0)
        {
            var first = groupViolations[0];
            return Invalid($"以下软件为互斥单选，只能勾选一个：{string.Join("、", first.Select(item => item.Name))}");
        }

        var ordered = index.OrderedItems().ToList();
        var selectedItems = ordered.Where(item => selected.Contains(item.Id!)).ToList();
        var sortedItems = SortByDependencies(selectedItems, index);
        if (sortedItems is null)
        {
            return Invalid("软件依赖关系存在循环，无法生成安装计划。");
        }

        var steps = new List<SoftwarePlanStep>();
        foreach (var item in sortedItems)
        {
            var phase = item.Phase ?? 0;
            var downloadKind = item.Download?.Type ?? string.Empty;
            var installKind = item.Install?.Kind ?? string.Empty;
            var action = ResolveAction(downloadKind, installKind);
            var note = item.Note ?? string.Empty;
            if (action == "manual")
            {
                note = string.IsNullOrWhiteSpace(note) ? "需用户从官方入口手动下载并安装。" : note + " 需用户从官方入口手动下载并安装。";
            }
            else if (string.Equals(installKind, "interactive", StringComparison.OrdinalIgnoreCase))
            {
                note = string.IsNullOrWhiteSpace(note) ? "必须由用户交互确认后执行。" : note;
            }

            steps.Add(new SoftwarePlanStep(
                item.Id!,
                item.Name!,
                phase,
                index.GetPhaseName(phase),
                item.Group ?? string.Empty,
                action,
                downloadKind,
                installKind,
                SoftwareCatalogIndex.DescribeSource(item),
                item.IsDeveloperTool == true,
                note));
        }

        if (autoAdded.Count > 0)
        {
            warnings.Add("已自动加入依赖/随带项：" + string.Join("、", autoAdded.Select(id => index.ById[id].Name)));
        }

        var manualCount = steps.Count(step => step.Action == "manual");
        if (manualCount > 0)
        {
            warnings.Add($"其中 {manualCount} 项需从官方入口手动下载（不内置安装包）。");
        }

        foreach (var item in sortedItems)
        {
            var itemPhase = item.Phase ?? 0;
            var laterDependencies = item.DependsOn
                .Select(id => index.ById.TryGetValue(id, out var dependency) ? dependency : null)
                .Where(dependency => dependency is not null && (dependency.Phase ?? 0) > itemPhase)
                .Select(dependency => $"{dependency!.Name}（{index.GetPhaseName(dependency.Phase ?? 0)}）")
                .ToList();
            if (laterDependencies.Count > 0)
            {
                warnings.Add($"依赖延后：{item.Name}（{index.GetPhaseName(itemPhase)}）依赖更晚分类的 {string.Join("、", laterDependencies)}，计划中已自动排到其后安装。");
            }
        }

        var devCount = steps.Count(step => step.IsDeveloperTool);
        if (devCount > 0)
        {
            warnings.Add($"开发工具包含 {devCount} 项，默认不勾选并排在最后（{index.GetPhaseName(SoftwarePhases.Development)}）。");
        }

        var message = steps.Count == 0
            ? "未勾选任何软件。"
            : $"计划共 {steps.Count} 步，按分类阶段排序并保证依赖先行；可先自动下载所选安装包，再由你点击“安装”按钮逐项执行（不会自动重启）。";
        return new SoftwareInstallPlan(true, message, selected.ToArray(), steps, warnings);

        SoftwareInstallPlan Invalid(string message)
            => new(false, message, Array.Empty<string>(), Array.Empty<SoftwarePlanStep>(), warnings);
    }

    /// <summary>依赖先行的稳定 Kahn 拓扑排序：以 OrderedItems 顺序为优先级，被依赖项必然先于依赖者。</summary>
    private static List<SoftwareItemDefinition>? SortByDependencies(
        List<SoftwareItemDefinition> selectedItems,
        SoftwareCatalogIndex index)
    {
        var count = selectedItems.Count;
        var localIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var position = 0; position < count; position++)
        {
            localIndex[selectedItems[position].Id!] = position;
        }

        var dependents = new List<int>[count];
        for (var position = 0; position < count; position++)
        {
            dependents[position] = [];
        }

        var indegree = new int[count];
        for (var position = 0; position < count; position++)
        {
            foreach (var dependency in selectedItems[position].DependsOn)
            {
                if (localIndex.TryGetValue(dependency, out var dependencyPosition))
                {
                    dependents[dependencyPosition].Add(position);
                    indegree[position]++;
                }
            }
        }

        var ready = new PriorityQueue<int, int>();
        for (var position = 0; position < count; position++)
        {
            if (indegree[position] == 0)
            {
                ready.Enqueue(position, position);
            }
        }

        var ordered = new List<SoftwareItemDefinition>(count);
        while (ready.TryDequeue(out var position, out _))
        {
            ordered.Add(selectedItems[position]);
            foreach (var dependent in dependents[position])
            {
                indegree[dependent]--;
                if (indegree[dependent] == 0)
                {
                    ready.Enqueue(dependent, dependent);
                }
            }
        }

        return ordered.Count == count ? ordered : null;
    }

    private static string ResolveAction(string downloadKind, string installKind)
    {
        if (string.Equals(installKind, "manualImport", StringComparison.OrdinalIgnoreCase))
        {
            return "manualImport";
        }

        if (string.Equals(installKind, "manual", StringComparison.OrdinalIgnoreCase)
            || string.Equals(installKind, "interactive", StringComparison.OrdinalIgnoreCase)
            || string.Equals(downloadKind, "manual", StringComparison.OrdinalIgnoreCase))
        {
            return "manual";
        }

        if (string.Equals(installKind, "command", StringComparison.OrdinalIgnoreCase)
            || string.Equals(installKind, "uvTool", StringComparison.OrdinalIgnoreCase)
            || string.Equals(downloadKind, "command", StringComparison.OrdinalIgnoreCase))
        {
            return "command";
        }

        return "install";
    }
}
