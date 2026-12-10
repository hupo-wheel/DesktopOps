using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Infrastructure.Manifests.Debloat;

namespace DesktopOps.App.ViewModels;

/// <summary>向导第 8 步：系统优化（三阶段分组多选；选择结果注入首登命令）。</summary>
public sealed partial class OptimizationStepViewModel : ObservableObject
{
    private const string DefenderTamperLabel = "篡改保护写入（TamperProtection）";
    private const string DefenderPoliciesLabel = "策略注册表（DisableAntiSpyware 等）";
    private const string DefenderServicesLabel = "服务禁用（WinDefend 等）";

    private readonly WizardSession _session;
    private DebloatManifestSet? _set;
    private bool _restoring;

    /// <summary>创建第 8 步显示模型。</summary>
    /// <param name="session">向导共享状态。</param>
    public OptimizationStepViewModel(WizardSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        IsReady = false;
        ErrorMessage = string.Empty;
        IsErrorOpen = false;
        AppxEnabled = true;
        OptimizeEnabled = true;
        DefenderEnabled = true;
        SummaryText = string.Empty;
        Load();
    }

    /// <summary>清单是否加载成功（失败时禁止继续）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    public partial bool IsReady { get; set; }

    /// <summary>清单加载错误。</summary>
    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    /// <summary>错误条是否打开。</summary>
    [ObservableProperty]
    public partial bool IsErrorOpen { get; set; }

    /// <summary>阶段 1：AppX 应用清理。</summary>
    [ObservableProperty]
    public partial bool AppxEnabled { get; set; }

    /// <summary>阶段 2：注册表与计划任务优化。</summary>
    [ObservableProperty]
    public partial bool OptimizeEnabled { get; set; }

    /// <summary>阶段 3：Defender 停用。</summary>
    [ObservableProperty]
    public partial bool DefenderEnabled { get; set; }

    /// <summary>所选内容的汇总说明。</summary>
    [ObservableProperty]
    public partial string SummaryText { get; set; }

    /// <summary>AppX 分组。</summary>
    public ObservableCollection<OptimizationGroupItem> AppxGroupItems { get; } = [];

    /// <summary>系统优化分组。</summary>
    public ObservableCollection<OptimizationGroupItem> OptimizeGroupItems { get; } = [];

    /// <summary>Defender 子分组。</summary>
    public ObservableCollection<OptimizationGroupItem> DefenderGroupItems { get; } = [];

    /// <summary>是否可以进入下一步。</summary>
    public bool CanGoNext => IsReady;

    partial void OnAppxEnabledChanged(bool value) => SyncSelection();

    partial void OnOptimizeEnabledChanged(bool value) => SyncSelection();

    partial void OnDefenderEnabledChanged(bool value) => SyncSelection();

    private void Load()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "manifests", "debloat");
        try
        {
            _set = DebloatManifestLoader.Load(directory);
        }
        catch (DebloatManifestException exception)
        {
            _set = null;
            IsReady = false;
            ErrorMessage = "系统优化清单无效，已禁止继续：" + exception.Message;
            IsErrorOpen = true;
            SummaryText = "清单无效时不生成任何首登命令；请修复 manifests\\debloat 后重启应用。";
            return;
        }

        BuildGroupItems();
        RestoreFromSession();
        _restoring = false;
        IsReady = true;
        SyncSelection();
    }

    private void BuildGroupItems()
    {
        var set = _set!;
        foreach (var group in DebloatCatalog.AppxGroups(set))
        {
            var count = set.AppxSelection.Packages.Count(package =>
                package.Remove == true
                && string.Equals(package.Group, group, StringComparison.OrdinalIgnoreCase));
            AppxGroupItems.Add(CreateItem(group, $"{group}（移除 {count} 项）", count));
        }

        foreach (var group in DebloatCatalog.OptimizeGroups(set))
        {
            var registryCount = set.Optimizations.RegistryValues.Count(item =>
                string.Equals(item.Group, group, StringComparison.OrdinalIgnoreCase));
            var taskCount = set.Optimizations.ScheduledTasks.Count(task =>
                string.Equals(task.Group, group, StringComparison.OrdinalIgnoreCase));
            var detail = registryCount > 0 && taskCount > 0
                ? $"注册表 {registryCount} 项 + 计划任务 {taskCount} 个"
                : taskCount > 0
                    ? $"计划任务 {taskCount} 个"
                    : $"注册表 {registryCount} 项";
            OptimizeGroupItems.Add(CreateItem(group, $"{group}（{detail}）", registryCount + taskCount));
        }

        var defender = set.Optimizations.DefenderPolicy;
        DefenderGroupItems.Add(CreateItem(
            DebloatCatalog.DefenderTamperGroup,
            DefenderTamperLabel,
            defender?.TamperProtection is null ? 0 : 1));
        DefenderGroupItems.Add(CreateItem(
            DebloatCatalog.DefenderPoliciesGroup,
            DefenderPoliciesLabel,
            defender?.Policies.Count ?? 0));
        DefenderGroupItems.Add(CreateItem(
            DebloatCatalog.DefenderServicesGroup,
            DefenderServicesLabel,
            defender?.Services.Count ?? 0));
    }

    private OptimizationGroupItem CreateItem(string group, string display, int count)
    {
        var item = new OptimizationGroupItem
        {
            Group = group,
            Display = display,
            Count = count,
            IsSelected = true
        };
        item.PropertyChanged += OnGroupItemChanged;
        return item;
    }

    private void OnGroupItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!_restoring && e.PropertyName == nameof(OptimizationGroupItem.IsSelected))
        {
            SyncSelection();
        }
    }

    private void RestoreFromSession()
    {
        if (_session.Optimization.Selection is not { } selection)
        {
            return;
        }

        _restoring = true;
        AppxEnabled = selection.AppxEnabled;
        OptimizeEnabled = selection.OptimizeEnabled;
        DefenderEnabled = selection.DefenderEnabled;
        ApplyGroupSelection(AppxGroupItems, selection.AppxGroups);
        ApplyGroupSelection(OptimizeGroupItems, selection.OptimizeGroups);
        ApplyGroupSelection(DefenderGroupItems, selection.DefenderGroups);
    }

    private static void ApplyGroupSelection(
        IEnumerable<OptimizationGroupItem> items,
        IReadOnlyList<string> selectedGroups)
    {
        foreach (var item in items)
        {
            item.IsSelected = selectedGroups.Contains(item.Group, StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SyncSelection()
    {
        if (!IsReady || _set is null)
        {
            return;
        }

        var selection = new DebloatSelection(
            AppxEnabled,
            SelectedGroups(AppxGroupItems),
            OptimizeEnabled,
            SelectedGroups(OptimizeGroupItems),
            DefenderEnabled,
            SelectedGroups(DefenderGroupItems));
        _session.Optimization.Selection = selection;
        UpdateSummary(selection);
    }

    private static string[] SelectedGroups(IEnumerable<OptimizationGroupItem> items)
        => items.Where(item => item.IsSelected).Select(item => item.Group).ToArray();

    private void UpdateSummary(DebloatSelection selection)
    {
        var filtered = DebloatCatalog.Apply(_set!, selection);
        var removeCount = filtered.AppxSelection.Packages.Count(package => package.Remove == true);
        var registryCount = filtered.Optimizations.RegistryValues.Count;
        var taskCount = filtered.Optimizations.ScheduledTasks.Count;
        var defenderState = filtered.Optimizations.DefenderPolicy is null
            ? "关闭"
            : $"开启（策略 {filtered.Optimizations.DefenderPolicy.Policies.Count} 项、服务 {filtered.Optimizations.DefenderPolicy.Services.Count} 个）";
        SummaryText = removeCount == 0 && registryCount == 0 && taskCount == 0
            && filtered.Optimizations.DefenderPolicy is null
            ? "当前选择不会注入任何首登优化命令。"
            : $"首登执行：AppX 移除 {removeCount} 项｜注册表 {registryCount} 项｜计划任务 {taskCount} 个｜Defender {defenderState}";
    }
}

/// <summary>可勾选的优化分组项。</summary>
public sealed partial class OptimizationGroupItem : ObservableObject
{
    /// <summary>清单中的分组名（Defender 为固定子分组标识）。</summary>
    public required string Group { get; init; }

    /// <summary>界面显示文本。</summary>
    public required string Display { get; init; }

    /// <summary>分组内条目数量。</summary>
    public required int Count { get; init; }

    /// <summary>是否选中。</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}
