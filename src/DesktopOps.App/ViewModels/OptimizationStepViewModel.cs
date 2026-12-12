using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Infrastructure.Immunity;
using DesktopOps.Infrastructure.Manifests.Debloat;
using DesktopOps.Infrastructure.Oem;
using DesktopOps.Infrastructure.Optimization;
using Microsoft.UI.Xaml;

namespace DesktopOps.App.ViewModels;

/// <summary>向导第 8 步：系统优化（三阶段分组多选 + Dism++ 式优化大板块）。</summary>
public sealed partial class OptimizationStepViewModel : ObservableObject
{
    private const string DefenderTamperLabel = "篡改保护写入（TamperProtection）";
    private const string DefenderPoliciesLabel = "策略注册表（DisableAntiSpyware 等）";
    private const string DefenderServicesLabel = "服务禁用（WinDefend 等）";
    private const string Win7BlockedSummary =
        "当前镜像为 Windows 7：系统优化基于 Windows 8.1 及以上系统，Windows 7 无法执行，已从首登命令中删除全部优化设置。";

    private readonly WizardSession _session;
    private readonly bool _isWin7Blocked;
    private DebloatManifestSet? _set;
    private List<OptimizeCatalog> _catalogs = [];
    private OemBrandManifest? _oemManifest;
    private ImmunityCatalog? _immunityCatalog;
    private bool _restoring;
    private bool _catalogRestoring;
    private bool _oemRestoring;

    /// <summary>创建第 8 步显示模型。</summary>
    /// <param name="session">向导共享状态。</param>
    public OptimizationStepViewModel(WizardSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _isWin7Blocked = session.ImageOs?.IsWin7 == true;
        IsReady = false;
        ErrorMessage = string.Empty;
        IsErrorOpen = false;
        AppxEnabled = !_isWin7Blocked;
        OptimizeEnabled = !_isWin7Blocked;
        DefenderEnabled = !_isWin7Blocked;
        SummaryText = _isWin7Blocked ? Win7BlockedSummary : string.Empty;
        CatalogEnabled = false;
        CatalogSearchText = string.Empty;
        CatalogSummaryText = string.Empty;
        CatalogHeaderText = string.Empty;
        IsOemReady = false;
        OemEnabled = false;
        OemSummaryText = string.Empty;
        IsImmunityReady = false;
        ImmunityEnabled = false;
        ImmunitySummaryText = string.Empty;
        Load();
    }

    /// <summary>镜像为 Windows 7：优化不可用，不注入任何首登命令。</summary>
    public bool IsWin7Blocked => _isWin7Blocked;

    /// <summary>优化面板可见性（Windows 7 镜像时整组隐藏）。</summary>
    public Visibility OptimizationPanelVisibility
        => _isWin7Blocked ? Visibility.Collapsed : Visibility.Visible;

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

    /// <summary>Dism++ 优化清单是否加载成功。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CatalogPanelVisibility))]
    public partial bool IsCatalogReady { get; set; }

    /// <summary>Dism++ 优化大板块的总开关；关闭时不注入任何相关首登命令。</summary>
    [ObservableProperty]
    public partial bool CatalogEnabled { get; set; }

    /// <summary>Dism++ 优化条目搜索文本。</summary>
    [ObservableProperty]
    public partial string CatalogSearchText { get; set; }

    /// <summary>Dism++ 优化选择汇总。</summary>
    [ObservableProperty]
    public partial string CatalogSummaryText { get; set; }

    /// <summary>Dism++ 板块标题（分组数与条目数）。</summary>
    [ObservableProperty]
    public partial string CatalogHeaderText { get; set; }

    /// <summary>Dism++ 板块可见性（清单不可用时整卡隐藏）。</summary>
    public Visibility CatalogPanelVisibility
        => IsCatalogReady ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>OEM 品牌清单是否加载成功。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OemPanelVisibility))]
    public partial bool IsOemReady { get; set; }

    /// <summary>OEM 品牌注入总开关；关闭时不注入任何首登命令。</summary>
    [ObservableProperty]
    public partial bool OemEnabled { get; set; }

    /// <summary>OEM 注入选择汇总。</summary>
    [ObservableProperty]
    public partial string OemSummaryText { get; set; }

    /// <summary>OEM 板块可见性（清单缺失或不可用时整卡隐藏）。</summary>
    public Visibility OemPanelVisibility
        => IsOemReady ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>流氓软件免疫清单是否加载成功。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImmunityPanelVisibility))]
    public partial bool IsImmunityReady { get; set; }

    /// <summary>流氓软件免疫总开关；关闭时不注入任何首登命令。</summary>
    [ObservableProperty]
    public partial bool ImmunityEnabled { get; set; }

    /// <summary>免疫选择汇总。</summary>
    [ObservableProperty]
    public partial string ImmunitySummaryText { get; set; }

    /// <summary>免疫板块可见性（清单缺失或不可用时整卡隐藏）。</summary>
    public Visibility ImmunityPanelVisibility
        => IsImmunityReady ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>AppX 分组。</summary>
    public ObservableCollection<OptimizationGroupItem> AppxGroupItems { get; } = [];

    /// <summary>系统优化分组。</summary>
    public ObservableCollection<OptimizationGroupItem> OptimizeGroupItems { get; } = [];

    /// <summary>Defender 子分组。</summary>
    public ObservableCollection<OptimizationGroupItem> DefenderGroupItems { get; } = [];

    /// <summary>Dism++ 式优化分组。</summary>
    public ObservableCollection<DismppGroupViewModel> CatalogGroups { get; } = [];

    /// <summary>是否可以进入下一步。</summary>
    public bool CanGoNext => IsReady;

    partial void OnAppxEnabledChanged(bool value) => SyncSelection();

    partial void OnOptimizeEnabledChanged(bool value) => SyncSelection();

    partial void OnDefenderEnabledChanged(bool value) => SyncSelection();

    partial void OnCatalogEnabledChanged(bool value) => SyncCatalogSelection();

    partial void OnCatalogSearchTextChanged(string value) => ApplyCatalogFilter();

    partial void OnOemEnabledChanged(bool value) => SyncOemState();

    partial void OnImmunityEnabledChanged(bool value) => SyncImmunityState();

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
        if (!LoadCatalog() && !_isWin7Blocked)
        {
            IsReady = false;
            return;
        }

        if (!_isWin7Blocked)
        {
            if (!LoadOem() || !LoadImmunity())
            {
                IsReady = false;
                return;
            }

            RestoreFromSession();
            RestoreCatalogFromSession();
        }

        _restoring = false;
        _catalogRestoring = false;
        _oemRestoring = false;
        IsReady = true;
        SyncSelection();
        SyncCatalogSelection();
    }

    private bool LoadCatalog()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "manifests", "optimize");
        if (!Directory.Exists(directory)
            || Directory.GetFiles(directory, "*.yaml").Length == 0)
        {
            IsCatalogReady = false;
            ErrorMessage =
                "未找到系统优化清单 manifests\\optimize\\*.yaml；请重新部署应用或修复 manifests\\optimize。";
            IsErrorOpen = true;
            CatalogSummaryText = "清单缺失时不生成任何首登命令。";
            return false;
        }

        try
        {
            _catalogs = OptimizeCatalogLoader.LoadDirectory(directory).ToList();
        }
        catch (OptimizeCatalogException exception)
        {
            _catalogs = [];
            IsCatalogReady = false;
            IsReady = false;
            ErrorMessage = "系统优化清单无效，已禁止继续：" + exception.Message;
            IsErrorOpen = true;
            CatalogSummaryText = "清单无效时不生成任何首登命令；请修复 manifests\\optimize 后重启应用。";
            return false;
        }

        BuildCatalogGroups();
        IsCatalogReady = true;
        return true;
    }

    private bool LoadOem()
    {
        IsOemReady = false;
        _oemManifest = null;
        var path = Path.Combine(AppContext.BaseDirectory, "manifests", "oem", "oem-brands.yaml");
        if (!File.Exists(path))
        {
            return true;
        }

        try
        {
            _oemManifest = OemBrandLoader.Load(path);
        }
        catch (OemBrandException exception)
        {
            ErrorMessage = "OEM 品牌清单无效，已禁止继续：" + exception.Message;
            IsErrorOpen = true;
            OemSummaryText = "清单无效时不生成任何首登命令；请修复 manifests\\oem\\oem-brands.yaml 后重启应用。";
            return false;
        }

        IsOemReady = true;
        _oemRestoring = true;
        OemEnabled = _session.Optimization.OemEnabled;
        _oemRestoring = false;
        UpdateOemSummary();
        return true;
    }

    private bool LoadImmunity()
    {
        IsImmunityReady = false;
        _immunityCatalog = null;
        var path = Path.Combine(
            AppContext.BaseDirectory,
            "manifests",
            "immunity",
            "xiaoyuer-immunity.yaml");
        if (!File.Exists(path))
        {
            return true;
        }

        try
        {
            _immunityCatalog = ImmunityCatalogLoader.Load(path);
        }
        catch (ImmunityCatalogException exception)
        {
            ErrorMessage = "流氓软件免疫清单无效，已禁止继续：" + exception.Message;
            IsErrorOpen = true;
            ImmunitySummaryText = "清单无效时不生成任何首登命令；请修复 manifests\\immunity 后重启应用。";
            return false;
        }

        IsImmunityReady = true;
        _oemRestoring = true;
        ImmunityEnabled = _session.Optimization.ImmunityEnabled;
        _oemRestoring = false;
        UpdateImmunitySummary();
        return true;
    }

    private void SyncOemState()
    {
        if (_oemRestoring || !IsOemReady)
        {
            return;
        }

        _session.Optimization.OemEnabled = OemEnabled;
        UpdateOemSummary();
    }

    private void SyncImmunityState()
    {
        if (_oemRestoring || !IsImmunityReady)
        {
            return;
        }

        _session.Optimization.ImmunityEnabled = ImmunityEnabled;
        UpdateImmunitySummary();
    }

    private void UpdateOemSummary()
    {
        if (_oemManifest is null)
        {
            OemSummaryText = string.Empty;
            return;
        }

        var count = _oemManifest.Brands.Count;
        OemSummaryText = OemEnabled
            ? $"已启用：首登时按本机整机/主板厂商信息匹配内置 {count} 个品牌并写入 OEMInformation；支持用户自备位图 assets\\oem\\<品牌>\\logo.bmp（不下载任何厂商素材）。"
            : "未启用：不写入任何 OEMInformation。";
    }

    private void UpdateImmunitySummary()
    {
        if (_immunityCatalog is null)
        {
            ImmunitySummaryText = string.Empty;
            return;
        }

        ImmunitySummaryText = ImmunityEnabled
            ? $"已启用：首登时对 {_immunityCatalog.Entries.Count} 个软件路径族、共 {_immunityCatalog.PathCount} 个占位路径创建隐藏+系统占位项，不删除任何现有文件。"
            : "未启用：不创建任何占位项。";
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

    private void BuildCatalogGroups()
    {
        _catalogRestoring = true;
        var hidden = 0;
        var sources = new List<string>(_catalogs.Count);
        foreach (var catalog in _catalogs)
        {
            sources.Add(catalog.Metadata?.DisplayName ?? catalog.Metadata?.Id ?? "未命名清单");
            foreach (var group in catalog.Groups)
            {
                var vm = new DismppGroupViewModel(
                    group.Id ?? string.Empty,
                    group.Name ?? group.Id ?? "未命名分组");
                foreach (var item in group.Items)
                {
                    // 按待安装镜像的系统版本静态过滤：同名但 OS 变体互斥的条目只保留适用的一条。
                    if (OptimizeConditionEvaluator.Evaluate(item.Condition, _session.ImageOs)
                        == OptimizeApplicability.DoesNotApply)
                    {
                        vm.HiddenCount++;
                        hidden++;
                        continue;
                    }

                    vm.AllItems.Add(CreateCatalogItem(item));
                }

                vm.ApplyFilter(string.Empty);
                CatalogGroups.Add(vm);
            }
        }

        _catalogRestoring = false;

        var visible = CatalogGroups.Sum(group => group.AllItems.Count);
        var imageText = _session.ImageOs is { } imageOs
            ? $"目标镜像 {imageOs.FriendlyName} {imageOs.VersionText}"
            : "未识别目标镜像系统版本";
        var hiddenText = hidden > 0
            ? $"已按{imageText}隐藏 {hidden} 项不适用的优化项"
            : $"{imageText}；全部条目均可能适用";
        CatalogHeaderText = $"{CatalogGroups.Count} 个分组 · {visible} 个条目 · {hiddenText} · 数据来源：{string.Join("、", sources)}";
    }

    private DismppItemViewModel CreateCatalogItem(OptimizeItem item)
    {
        var details = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(item.Warning))
        {
            details.Add("警告：" + item.Warning.Trim());
        }

        if (!string.IsNullOrWhiteSpace(item.Note))
        {
            details.Add("备注：" + item.Note.Trim());
        }

        var vm = new DismppItemViewModel(
            item.Id ?? string.Empty,
            item.Name ?? item.Id ?? "未命名条目",
            string.Equals(item.Kind, "combo", StringComparison.Ordinal),
            details.Count == 0 ? null : string.Join("\n", details),
            OnCatalogItemChanged);
        if (vm.IsCombo)
        {
            foreach (var option in item.Options)
            {
                vm.Options.Add(new DismppOptionViewModel(
                    option.Id ?? string.Empty,
                    option.Name ?? option.Id ?? "未命名选项"));
            }
        }

        vm.ResetSelection();
        return vm;
    }

    private void OnCatalogItemChanged()
    {
        if (!IsCatalogReady || _catalogRestoring || _isWin7Blocked)
        {
            return;
        }

        if (!CatalogEnabled)
        {
            // 勾选或选择任意条目即视为启用 Dism++ 优化。
            CatalogEnabled = true;
            return;
        }

        SyncCatalogSelection();
    }

    private void RestoreCatalogFromSession()
    {
        var selection = _session.Optimization.CatalogSelection;
        if (selection is null)
        {
            return;
        }

        _catalogRestoring = true;
        CatalogEnabled = true;
        foreach (var group in CatalogGroups)
        {
            foreach (var item in group.AllItems)
            {
                if (item.IsCombo)
                {
                    if (selection.ComboOptions.TryGetValue(item.Id, out var optionId)
                        && item.Options.FirstOrDefault(option =>
                            string.Equals(option.OptionId, optionId, StringComparison.Ordinal)) is { } match)
                    {
                        item.SelectedOption = match;
                    }
                }
                else if (selection.EnabledItems.Contains(item.Id, StringComparer.Ordinal))
                {
                    item.IsChecked = true;
                }
            }
        }

        _catalogRestoring = false;
    }

    private void SyncCatalogSelection()
    {
        if (!IsCatalogReady || _catalogRestoring || _isWin7Blocked)
        {
            return;
        }

        if (!CatalogEnabled)
        {
            _session.Optimization.CatalogSelection = null;
            CatalogSummaryText = "Dism++ 优化未启用：不注入任何相关首登命令。";
            return;
        }

        var selection = new OptimizeCatalogSelection();
        foreach (var group in CatalogGroups)
        {
            foreach (var item in group.AllItems)
            {
                if (item.IsCombo)
                {
                    if (item.SelectedOption?.OptionId is { } optionId)
                    {
                        selection.ComboOptions[item.Id] = optionId;
                    }
                }
                else if (item.IsChecked)
                {
                    selection.EnabledItems.Add(item.Id);
                }
            }
        }

        _session.Optimization.CatalogSelection = selection;
        CatalogSummaryText = selection.IsEmpty
            ? "已启用但尚未勾选任何优化项：不会注入相关首登命令。"
            : $"已选：复选项 {selection.EnabledItems.Count} 个、组合项 {selection.ComboOptions.Count} 个，"
                + $"共 {CountCatalogOperations(selection)} 条首登操作。";
    }

    private int CountCatalogOperations(OptimizeCatalogSelection selection)
    {
        if (_catalogs.Count == 0)
        {
            return 0;
        }

        var count = 0;
        foreach (var item in _catalogs.SelectMany(catalog => catalog.AllItems()))
        {
            var id = item.Id ?? string.Empty;
            if (string.Equals(item.Kind, "checkbox", StringComparison.Ordinal)
                && selection.EnabledItems.Contains(id, StringComparer.Ordinal))
            {
                count += item.Operations.Count;
            }
            else if (string.Equals(item.Kind, "combo", StringComparison.Ordinal)
                && selection.ComboOptions.TryGetValue(id, out var optionId))
            {
                count += item.Options.FirstOrDefault(option =>
                    string.Equals(option.Id, optionId, StringComparison.Ordinal))?.Operations.Count ?? 0;
            }
        }

        return count;
    }

    private void ApplyCatalogFilter()
    {
        if (!IsCatalogReady)
        {
            return;
        }

        var query = CatalogSearchText.Trim();
        foreach (var group in CatalogGroups)
        {
            group.ApplyFilter(query);
        }
    }

    /// <summary>全选所有复选项（组合项保持“不修改”）。</summary>
    public void SelectAllCatalogItems()
    {
        if (!IsCatalogReady || _isWin7Blocked)
        {
            return;
        }

        _catalogRestoring = true;
        foreach (var item in CatalogGroups.SelectMany(group => group.AllItems).Where(item => !item.IsCombo))
        {
            item.IsChecked = true;
        }

        _catalogRestoring = false;
        if (!CatalogEnabled)
        {
            CatalogEnabled = true;
        }
        else
        {
            SyncCatalogSelection();
        }
    }

    /// <summary>清空所有 Dism++ 选择（复选项取消、组合项恢复“不修改”）。</summary>
    public void ClearCatalogSelection()
    {
        if (!IsCatalogReady || _isWin7Blocked)
        {
            return;
        }

        _catalogRestoring = true;
        foreach (var item in CatalogGroups.SelectMany(group => group.AllItems))
        {
            if (item.IsCombo)
            {
                item.SelectedOption = item.Options[0];
            }
            else
            {
                item.IsChecked = false;
            }
        }

        _catalogRestoring = false;
        SyncCatalogSelection();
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
        if (!IsReady || _set is null || _isWin7Blocked)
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

/// <summary>Dism++ 式优化分组（可折叠、可检索过滤）。</summary>
public sealed partial class DismppGroupViewModel : ObservableObject
{
    /// <summary>组合项“不修改”占位选项文案。</summary>
    public const string NoChangeLabel = "不修改";

    /// <summary>创建分组。</summary>
    /// <param name="id">分组标识（如 g01）。</param>
    /// <param name="name">分组名称。</param>
    public DismppGroupViewModel(string id, string name)
    {
        Id = id;
        Name = name;
    }

    /// <summary>分组标识。</summary>
    public string Id { get; }

    /// <summary>分组名称。</summary>
    public string Name { get; }

    /// <summary>分组内全部条目。</summary>
    public ObservableCollection<DismppItemViewModel> AllItems { get; } = [];

    /// <summary>当前过滤条件下可见的条目。</summary>
    public ObservableCollection<DismppItemViewModel> VisibleItems { get; } = [];

    /// <summary>折叠标题文本（含条目数与隐藏数）。</summary>
    public string HeaderText => HiddenCount > 0
        ? $"{Name}（{AllItems.Count} 项，已隐藏 {HiddenCount} 项不适用）"
        : $"{Name}（{AllItems.Count} 项）";

    /// <summary>按目标镜像静态判定为不适用、被隐藏的条目数。</summary>
    public int HiddenCount { get; set; }

    /// <summary>折叠控件的展开状态。</summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    /// <summary>分组可见性（过滤后无条目时隐藏）。</summary>
    public Visibility PanelVisibility
        => VisibleItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>应用搜索过滤；无过滤时显示全部条目。</summary>
    /// <param name="query">搜索文本（空串显示全部）。</param>
    public void ApplyFilter(string query)
    {
        VisibleItems.Clear();
        foreach (var item in AllItems)
        {
            if (query.Length == 0
                || item.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                VisibleItems.Add(item);
            }
        }

        OnPropertyChanged(nameof(PanelVisibility));
        if (query.Length > 0 && VisibleItems.Count > 0)
        {
            IsExpanded = true;
        }
    }
}

/// <summary>Dism++ 式优化条目：复选框（整体开关）或组合框（多选一，含“不修改”）。</summary>
public sealed partial class DismppItemViewModel : ObservableObject
{
    private readonly Action _onChanged;

    /// <summary>创建条目。</summary>
    /// <param name="id">条目标识（如 g01-i02）。</param>
    /// <param name="name">条目名称。</param>
    /// <param name="isCombo">是否为组合框条目。</param>
    /// <param name="detailText">警告/备注文案（无可为 null）。</param>
    /// <param name="onChanged">选择变化回调。</param>
    public DismppItemViewModel(string id, string name, bool isCombo, string? detailText, Action onChanged)
    {
        Id = id;
        Name = name;
        IsCombo = isCombo;
        DetailText = detailText;
        _onChanged = onChanged;
        if (isCombo)
        {
            Options.Add(new DismppOptionViewModel(null, DismppGroupViewModel.NoChangeLabel));
        }
    }

    /// <summary>条目标识。</summary>
    public string Id { get; }

    /// <summary>条目名称。</summary>
    public string Name { get; }

    /// <summary>是否组合框条目。</summary>
    public bool IsCombo { get; }

    /// <summary>警告/备注文案。</summary>
    public string? DetailText { get; }

    /// <summary>详情可见性。</summary>
    public Visibility DetailVisibility
        => DetailText is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>复选框可见性。</summary>
    public Visibility CheckBoxVisibility
        => IsCombo ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>组合框可见性。</summary>
    public Visibility ComboVisibility
        => IsCombo ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>组合框选项（首项为“不修改”）。</summary>
    public ObservableCollection<DismppOptionViewModel> Options { get; } = [];

    /// <summary>复选框是否勾选。</summary>
    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    /// <summary>组合框当前选项。</summary>
    [ObservableProperty]
    public partial DismppOptionViewModel? SelectedOption { get; set; }

    /// <summary>恢复初始状态（复选框未勾选、组合框“不修改”）。</summary>
    public void ResetSelection()
    {
        if (IsCombo)
        {
            SelectedOption = Options[0];
        }
        else
        {
            IsChecked = false;
        }
    }

    partial void OnIsCheckedChanged(bool value) => _onChanged();

    partial void OnSelectedOptionChanged(DismppOptionViewModel? value) => _onChanged();
}

/// <summary>组合框条目的一个选项；OptionId 为 null 表示“不修改”。</summary>
public sealed class DismppOptionViewModel
{
    /// <summary>创建选项。</summary>
    /// <param name="optionId">选项标识；null 表示“不修改”。</param>
    /// <param name="name">显示名称。</param>
    public DismppOptionViewModel(string? optionId, string name)
    {
        OptionId = optionId;
        Name = name;
    }

    /// <summary>选项标识；null 表示不修改。</summary>
    public string? OptionId { get; }

    /// <summary>显示名称。</summary>
    public string Name { get; }
}
