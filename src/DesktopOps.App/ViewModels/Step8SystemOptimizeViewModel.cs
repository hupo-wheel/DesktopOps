using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Core.Settings;
using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Immunity;
using DesktopOps.Infrastructure.Manifests.Debloat;
using DesktopOps.Infrastructure.Oem;
using DesktopOps.Infrastructure.Optimization;
using Microsoft.UI.Xaml;

namespace DesktopOps.App.ViewModels;

/// <summary>优化项归属的阶段（含未能自动归类的“其他”）。</summary>
public enum OptimizePhase
{
    /// <summary>阶段 1：AppX 应用清理。</summary>
    Appx,

    /// <summary>阶段 2：系统优化（注册表与计划任务）。</summary>
    System,

    /// <summary>阶段 3：安全与服务优化（含 Defender 停用）。</summary>
    Defender,

    /// <summary>阶段 4：原创工具（OEM 品牌注入、流氓软件免疫）。</summary>
    Original,

    /// <summary>未能自动归类的目录条目。</summary>
    Other
}

/// <summary>阶段卡片的风险级别。</summary>
public enum OptimizeGroupSeverity
{
    /// <summary>普通。</summary>
    Normal,

    /// <summary>高风险（左侧示警条 + 展开时警示条）。</summary>
    Warning
}

/// <summary>阶段卡片的分组状态（由子项聚合）。</summary>
public enum OptimizeGroupState
{
    /// <summary>全部未选。</summary>
    Off,

    /// <summary>全部勾选。</summary>
    On,

    /// <summary>部分勾选（半选）。</summary>
    Indeterminate
}

/// <summary>优化项的来源，用于回写向导会话。</summary>
public enum OptimizeItemSource
{
    /// <summary>debloat 清单：AppX 分组。</summary>
    DebloatAppx,

    /// <summary>debloat 清单：注册表与计划任务分组。</summary>
    DebloatOptimize,

    /// <summary>debloat 清单：Defender 子分组。</summary>
    DebloatDefender,

    /// <summary>optimize 目录条目（Dism++ / Windows11轻松设置 / 小鱼儿yr）。</summary>
    Catalog,

    /// <summary>OEM 品牌注入开关。</summary>
    Oem,

    /// <summary>流氓软件免疫开关。</summary>
    Immunity
}

/// <summary>旧版五段式优化配置快照（三阶段 + 优化目录 + 原创工具），仅用于归一化适配。</summary>
/// <param name="Debloat">debloat 清单集合。</param>
/// <param name="Catalogs">optimize 目录清单。</param>
/// <param name="Oem">OEM 品牌清单（缺失时为 null）。</param>
/// <param name="Immunity">流氓软件免疫清单（缺失时为 null）。</param>
/// <param name="ImageOs">待安装镜像的 Windows 版本（用于静态过滤）。</param>
public sealed record LegacyOptimizeConfig(
    DebloatManifestSet Debloat,
    IReadOnlyList<OptimizeCatalog> Catalogs,
    OemBrandManifest? Oem,
    ImmunityCatalog? Immunity,
    ImageOsInfo? ImageOs);

/// <summary>第 8 步显示模型：四个阶段卡片 + 其他分组 + 吸底汇总。</summary>
public sealed partial class Step8SystemOptimizeViewModel : ObservableObject
{
    private const string Win7BlockedSummary =
        "当前镜像为 Windows 7：系统优化基于 Windows 8.1 及以上系统，Windows 7 无法执行，已从首登命令中删除全部优化设置。";
    private const string NoSelectionSummary = "当前选择不会注入任何首登优化命令。";

    private readonly WizardSession _session;
    private readonly string _imageSignature;
    private readonly bool _isWin7Blocked;
    private DebloatManifestSet? _set;
    private readonly List<OptimizeCatalog> _catalogs = [];
    private OemBrandManifest? _oemManifest;
    private ImmunityCatalog? _immunityCatalog;
    private OptimizeGpoMap? _gpoMap;
    private IReadOnlyDictionary<string, OptimizeItemOverrideEntry>? _itemOverrides;
    private bool _suppressSync;

    /// <summary>创建第 8 步显示模型。</summary>
    /// <param name="session">向导共享状态。</param>
    /// <param name="mode">当前向导模式（决定初始信息密度）。</param>
    public Step8SystemOptimizeViewModel(WizardSession session, WizardMode mode)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _imageSignature = BuildImageSignature(session);
        _isWin7Blocked = session.ImageOs?.IsWin7 == true;
        IsReady = false;
        ErrorMessage = string.Empty;
        IsErrorOpen = false;
        SearchText = string.Empty;
        SummaryText = string.Empty;
        CatalogMetaText = string.Empty;
        CatalogSourcesDetail = string.Empty;
        Load();
        IsExpertMode = mode == WizardMode.Expert;
    }

    /// <summary>分组卡片（阶段 1~4，可选“其他”）。</summary>
    public ObservableCollection<OptimizeGroupViewModel> Groups { get; } = [];

    /// <summary>镜像为 Windows 7：优化不可用，不注入任何首登命令。</summary>
    public bool IsWin7Blocked => _isWin7Blocked;

    /// <summary>Windows 7 优化不可用的说明文案。</summary>
#pragma warning disable CA1822 // XAML 绑定要求实例成员
    public string Win7BlockedMessage => Win7BlockedSummary;
#pragma warning restore CA1822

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

    /// <summary>搜索文本（实时过滤各阶段条目）。</summary>
    [ObservableProperty]
    public partial string SearchText { get; set; }

    /// <summary>专家模式：显示说明、注册表键名与服务名等技术细节。</summary>
    [ObservableProperty]
    public partial bool IsExpertMode { get; set; }

    /// <summary>吸底汇总文案。</summary>
    [ObservableProperty]
    public partial string SummaryText { get; set; }

    /// <summary>Meta 行：分组数、条目数与数据来源。</summary>
    [ObservableProperty]
    public partial string CatalogMetaText { get; set; }

    /// <summary>来源 Flyout 全文（逐份清单的条目数与署名）。</summary>
    [ObservableProperty]
    public partial string CatalogSourcesDetail { get; set; }

    /// <summary>AppX 移除包数（汇总统计）。</summary>
    [ObservableProperty]
    public partial int AppxCount { get; set; }

    /// <summary>注册表写入数（汇总统计）。</summary>
    [ObservableProperty]
    public partial int RegistryCount { get; set; }

    /// <summary>计划任务停用数（汇总统计）。</summary>
    [ObservableProperty]
    public partial int TaskCount { get; set; }

    /// <summary>策略级操作数（汇总统计）。</summary>
    [ObservableProperty]
    public partial int PolicyCount { get; set; }

    /// <summary>服务启动类型修改数（汇总统计）。</summary>
    [ObservableProperty]
    public partial int ServiceCount { get; set; }

    /// <summary>是否可以进入下一步。</summary>
    public bool CanGoNext => IsReady;

    /// <summary>当前显示模型是否仍对应当前向导镜像（换镜像后需要重建）。</summary>
    /// <param name="session">向导共享状态。</param>
    /// <returns>镜像签名一致时返回 true。</returns>
    public bool MatchesCurrentImage(WizardSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return string.Equals(_imageSignature, BuildImageSignature(session), StringComparison.Ordinal);
    }

    /// <summary>恢复默认：三个 debloat 阶段全选、目录条目不修改、原创工具两项开启。</summary>
    public void ResetToDefaults()
    {
        if (_isWin7Blocked)
        {
            return;
        }

        _suppressSync = true;
        foreach (var group in Groups)
        {
            group.IsExpanded = group.Phase is OptimizePhase.Appx or OptimizePhase.Original;
            foreach (var item in group.Items)
            {
                switch (item.Source)
                {
                    case OptimizeItemSource.Catalog:
                        item.IsChecked = false;
                        if (item.IsCombo && item.Options.Count > 0)
                        {
                            item.SelectedOption = item.Options[0];
                        }

                        break;
                    case OptimizeItemSource.Oem:
                    case OptimizeItemSource.Immunity:
                    case OptimizeItemSource.DebloatAppx:
                    case OptimizeItemSource.DebloatOptimize:
                    case OptimizeItemSource.DebloatDefender:
                        item.IsChecked = true;
                        break;
                }
            }

            group.RefreshState();
        }

        _suppressSync = false;
        SearchText = string.Empty;
        SyncSession();
    }

    partial void OnSearchTextChanged(string value) => ApplySearch(value);

    partial void OnIsExpertModeChanged(bool value)
    {
        foreach (var item in Groups.SelectMany(group => group.Items))
        {
            item.IsExpertMode = value;
        }
    }

    private void Load()
    {
        var debloatDirectory = Path.Combine(AppContext.BaseDirectory, "manifests", "debloat");
        try
        {
            _set = DebloatManifestLoader.Load(debloatDirectory);
        }
        catch (DebloatManifestException exception)
        {
            _set = null;
            IsReady = false;
            ErrorMessage = "系统优化清单无效，已禁止继续：" + exception.Message;
            IsErrorOpen = true;
            SummaryText = NoSelectionSummary;
            return;
        }

        if (_isWin7Blocked)
        {
            IsReady = true;
            SummaryText = Win7BlockedSummary;
            return;
        }

        if (!LoadCatalogs() || !LoadOem() || !LoadImmunity())
        {
            IsReady = false;
            return;
        }

        BuildGroups();
        RestoreFromSession();
        _suppressSync = false;
        IsReady = true;
        foreach (var group in Groups)
        {
            group.RefreshState();
        }

        SyncSession();
    }

    private bool LoadCatalogs()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "manifests", "optimize");
        if (!Directory.Exists(directory)
            || Directory.GetFiles(directory, "*.yaml").Length == 0)
        {
            ErrorMessage =
                "未找到系统优化清单 manifests\\optimize\\*.yaml；请重新部署应用或修复 manifests\\optimize。";
            IsErrorOpen = true;
            SummaryText = NoSelectionSummary;
            return false;
        }

        try
        {
            _catalogs.Clear();
            _catalogs.AddRange(OptimizeCatalogLoader.LoadDirectory(directory));
            _gpoMap = OptimizeGpoMap.LoadDefault(AppContext.BaseDirectory);
            _itemOverrides = LoadItemOverrides();
        }
        catch (OptimizeCatalogException exception)
        {
            _catalogs.Clear();
            _itemOverrides = null;
            ErrorMessage = "系统优化清单、组策略映射或条目显示覆盖无效，已禁止继续：" + exception.Message;
            IsErrorOpen = true;
            SummaryText = NoSelectionSummary;
            return false;
        }

        var groupCount = _catalogs.Sum(catalog => catalog.Groups.Count);
        var itemCount = _catalogs.Sum(catalog => catalog.Groups.Sum(group => group.Items.Count));
        var hidden = _catalogs
            .SelectMany(catalog => catalog.AllItems())
            .Count(item => OptimizeConditionEvaluator.Evaluate(item.Condition, _session.ImageOs)
                == OptimizeApplicability.DoesNotApply);
        var sources = _catalogs
            .Select(catalog => catalog.Metadata?.DisplayName ?? catalog.Metadata?.Id ?? "未命名清单");
        var hiddenText = hidden > 0 ? $"（已按目标镜像隐藏 {hidden} 项）" : string.Empty;
        CatalogMetaText =
            $"{groupCount} 个分组 · {itemCount} 个条目{hiddenText} · 数据来源：{string.Join("、", sources)}";

        var lines = new List<string>(_catalogs.Count * 2);
        foreach (var catalog in _catalogs)
        {
            var name = catalog.Metadata?.DisplayName ?? catalog.Metadata?.Id ?? "未命名清单";
            var items = catalog.Groups.Sum(group => group.Items.Count);
            lines.Add($"{name}：{catalog.Groups.Count} 个分组 / {items} 个条目");
            if (!string.IsNullOrWhiteSpace(catalog.Metadata?.Attribution))
            {
                lines.Add(catalog.Metadata!.Attribution!.Trim());
            }
        }

        CatalogSourcesDetail = string.Join("\n", lines);
        return true;
    }

    private Dictionary<string, OptimizeItemOverrideEntry> LoadItemOverrides()
    {
        var map = OptimizeItemOverrideMap.LoadDefault(AppContext.BaseDirectory);
        var known = _catalogs
            .SelectMany(catalog => catalog.AllItems())
            .Select(item => item.Id!)
            .ToHashSet(StringComparer.Ordinal);
        var result = new Dictionary<string, OptimizeItemOverrideEntry>(StringComparer.Ordinal);
        foreach (var entry in map.Entries)
        {
            if (!known.Contains(entry.Id!))
            {
                throw new OptimizeCatalogException(
                    "item-overrides.yaml",
                    "覆盖条目 id 不在任何清单中：" + entry.Id);
            }

            result.Add(entry.Id!, entry);
        }

        return result;
    }

    private bool LoadOem()
    {
        _oemManifest = null;
        var path = Path.Combine(AppContext.BaseDirectory, "manifests", "oem", "oem-brands.yaml");
        if (!File.Exists(path))
        {
            return true;
        }

        try
        {
            _oemManifest = OemBrandLoader.Load(path);
            return true;
        }
        catch (OemBrandException exception)
        {
            ErrorMessage = "OEM 品牌清单无效，已禁止继续：" + exception.Message;
            IsErrorOpen = true;
            SummaryText = NoSelectionSummary;
            return false;
        }
    }

    private bool LoadImmunity()
    {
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
            return true;
        }
        catch (ImmunityCatalogException exception)
        {
            ErrorMessage = "流氓软件免疫清单无效，已禁止继续：" + exception.Message;
            IsErrorOpen = true;
            SummaryText = NoSelectionSummary;
            return false;
        }
    }

    private void BuildGroups()
    {
        var legacy = new LegacyOptimizeConfig(_set!, _catalogs, _oemManifest, _immunityCatalog, _session.ImageOs);
        foreach (var group in NormalizeToGroups(legacy, _gpoMap, _itemOverrides))
        {
            group.SelectionChanged = OnGroupSelectionChanged;
            Groups.Add(group);
        }
    }

    private void OnGroupSelectionChanged(OptimizeGroupViewModel group)
    {
        if (_suppressSync)
        {
            return;
        }

        SyncSession();
    }

    private void RestoreFromSession()
    {
        _suppressSync = true;
        var selection = _session.Optimization.Selection;
        var catalogSelection = _session.Optimization.CatalogSelection;
        foreach (var group in Groups)
        {
            foreach (var item in group.Items)
            {
                switch (item.Source)
                {
                    case OptimizeItemSource.DebloatAppx:
                        item.IsChecked = selection is null
                            || (selection.AppxEnabled
                                && selection.AppxPackages.Contains(item.GroupKey!, StringComparer.OrdinalIgnoreCase));
                        break;
                    case OptimizeItemSource.DebloatOptimize:
                        item.IsChecked = selection is null
                            || (selection.OptimizeEnabled
                                && selection.OptimizeGroups.Contains(item.GroupKey!, StringComparer.OrdinalIgnoreCase));
                        break;
                    case OptimizeItemSource.DebloatDefender:
                        item.IsChecked = selection is null
                            || (selection.DefenderEnabled
                                && selection.DefenderGroups.Contains(item.GroupKey!, StringComparer.OrdinalIgnoreCase));
                        break;
                    case OptimizeItemSource.Catalog:
                        RestoreCatalogItem(item, catalogSelection);
                        break;
                    case OptimizeItemSource.Oem:
                        item.IsChecked = _session.Optimization.OemEnabled;
                        break;
                    case OptimizeItemSource.Immunity:
                        item.IsChecked = _session.Optimization.ImmunityEnabled;
                        break;
                }
            }
        }

        _suppressSync = false;
    }

    private static void RestoreCatalogItem(OptimizeItemViewModel item, OptimizeCatalogSelection? selection)
    {
        if (selection is null)
        {
            return;
        }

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

    private void SyncSession()
    {
        if (_suppressSync || !IsReady || _set is null || _isWin7Blocked)
        {
            return;
        }

        var appxItems = ItemsOf(OptimizeItemSource.DebloatAppx);
        var optimizeItems = ItemsOf(OptimizeItemSource.DebloatOptimize);
        var defenderItems = ItemsOf(OptimizeItemSource.DebloatDefender);
        var selection = new DebloatSelection(
            appxItems.Any(item => item.IsChecked),
            SelectedGroupKeys(appxItems),
            optimizeItems.Any(item => item.IsChecked),
            SelectedGroupKeys(optimizeItems),
            defenderItems.Any(item => item.IsChecked),
            SelectedGroupKeys(defenderItems));
        _session.Optimization.Selection = selection;

        var catalogSelection = new OptimizeCatalogSelection();
        foreach (var item in ItemsOf(OptimizeItemSource.Catalog))
        {
            if (item.IsCombo)
            {
                if (item.SelectedOption?.OptionId is { } optionId)
                {
                    catalogSelection.ComboOptions[item.Id] = optionId;
                }
            }
            else if (item.IsChecked)
            {
                catalogSelection.EnabledItems.Add(item.Id);
            }
        }

        _session.Optimization.CatalogSelection = catalogSelection.IsEmpty ? null : catalogSelection;
        var oem = ItemsOf(OptimizeItemSource.Oem).FirstOrDefault();
        if (oem is not null)
        {
            _session.Optimization.OemEnabled = oem.IsChecked;
        }

        var immunity = ItemsOf(OptimizeItemSource.Immunity).FirstOrDefault();
        if (immunity is not null)
        {
            _session.Optimization.ImmunityEnabled = immunity.IsChecked;
        }

        UpdateSummary(selection, catalogSelection);
    }

    private List<OptimizeItemViewModel> ItemsOf(OptimizeItemSource source)
        => Groups.SelectMany(group => group.Items)
            .Where(item => item.Source == source)
            .ToList();

    private static string[] SelectedGroupKeys(IEnumerable<OptimizeItemViewModel> items)
        => items.Where(item => item.IsChecked)
            .Select(item => item.GroupKey!)
            .ToArray();

    private void UpdateSummary(DebloatSelection selection, OptimizeCatalogSelection catalogSelection)
    {
        var filtered = DebloatCatalog.Apply(_set!, selection);
        var appx = filtered.AppxSelection.Packages.Count(package => package.Remove == true);
        var registry = filtered.Optimizations.RegistryValues.Count;
        var task = filtered.Optimizations.ScheduledTasks.Count;
        var policy = filtered.Optimizations.DefenderPolicy?.Policies.Count ?? 0;
        var service = filtered.Optimizations.DefenderPolicy?.Services.Count ?? 0;
        if (filtered.Optimizations.DefenderPolicy?.TamperProtection is not null)
        {
            policy++;
        }

        foreach (var item in _catalogs.SelectMany(catalog => catalog.AllItems()))
        {
            IReadOnlyList<OptimizeOperation> operations = [];
            if (string.Equals(item.Kind, "checkbox", StringComparison.Ordinal)
                && catalogSelection.EnabledItems.Contains(item.Id ?? string.Empty, StringComparer.Ordinal))
            {
                operations = item.Operations;
            }
            else if (string.Equals(item.Kind, "combo", StringComparison.Ordinal)
                && item.Id is not null
                && catalogSelection.ComboOptions.TryGetValue(item.Id, out var optionId))
            {
                operations = item.Options.FirstOrDefault(option =>
                    string.Equals(option.Id, optionId, StringComparison.Ordinal))?.Operations ?? [];
            }

            foreach (var operation in operations)
            {
                CountOperation(operation, ref registry, ref task, ref policy, ref service);
            }
        }

        AppxCount = appx;
        RegistryCount = registry;
        TaskCount = task;
        PolicyCount = policy;
        ServiceCount = service;
        var selectedItems = Groups.SelectMany(group => group.Items).Count(item => item.IsSelected);
        SummaryText = selectedItems == 0
            ? NoSelectionSummary
            : $"首登执行：已选 {selectedItems} 项｜AppX 移除 {appx} 项｜注册表 {registry} 项"
                + $"｜计划任务 {task} 个｜策略 {policy} 项｜服务 {service} 个";
    }

    private static void CountOperation(
        OptimizeOperation operation,
        ref int registry,
        ref int task,
        ref int policy,
        ref int service)
    {
        switch (operation.Kind)
        {
            case "regWrite":
            case "regDelete":
            case "regMove":
            case "regBitSet":
                registry++;
                break;
            case "serviceStart":
                service++;
                break;
            case "hibernate":
            case "wfpNetworkEvents":
                policy++;
                break;
            case "command":
                CountCommand(operation.Command, ref registry, ref task, ref policy, ref service);
                break;
        }
    }

    private static void CountCommand(
        string? command,
        ref int registry,
        ref int task,
        ref int policy,
        ref int service)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return;
        }

        var separator = command.IndexOfAny([' ', '\t']);
        var executable = (separator < 0 ? command : command[..separator]).Trim('"');
        switch (executable.ToLowerInvariant())
        {
            case "schtasks":
                task++;
                break;
            case "sc":
                service++;
                break;
            case "reg":
                registry++;
                break;
            default:
                policy++;
                break;
        }
    }

    private void ApplySearch(string query)
    {
        var text = query?.Trim() ?? string.Empty;
        foreach (var group in Groups)
        {
            group.ApplyFilter(text);
        }
    }

    private static string BuildImageSignature(WizardSession session)
        => string.Join(
            "|",
            session.AcquiredImage?.Sha256 ?? string.Empty,
            session.SelectedIndex?.Index.ToString(System.Globalization.CultureInfo.InvariantCulture)
                ?? "-",
            session.ImageOs?.VersionText ?? "-");

    /// <summary>把旧版五段式结构归一化为四个阶段卡片（无法归类的目录组进入“其他”）。</summary>
    /// <param name="legacy">旧版配置快照。</param>
    /// <returns>按阶段顺序排列的分组。</returns>
    /// <summary>把旧版五段配置归一为阶段分组。</summary>
    /// <param name="legacy">旧版配置。</param>
    /// <param name="gpoMap">组策略等价映射（用于专家模式展示实际写入目标）；null 表示按清单原样展示。</param>
    /// <param name="itemOverrides">条目显示覆盖（动作式名称与分节）；null 表示按清单原样展示。</param>
    public static IReadOnlyList<OptimizeGroupViewModel> NormalizeToGroups(
        LegacyOptimizeConfig legacy,
        OptimizeGpoMap? gpoMap = null,
        IReadOnlyDictionary<string, OptimizeItemOverrideEntry>? itemOverrides = null)
    {
        ArgumentNullException.ThrowIfNull(legacy);
        var groups = new List<OptimizeGroupViewModel>(5)
        {
            new(
                OptimizePhase.Appx,
                "阶段 1 · AppX 应用清理",
                "逐应用勾选，取消勾选即保留；框架包、资源包与 protected 名单始终保护，未安装的包自动跳过。",
                OptimizeGroupSeverity.Normal,
                string.Empty,
                isExpanded: true,
                useToggleTemplate: false),
            new(
                OptimizePhase.System,
                "阶段 2 · 系统优化（注册表与计划任务）",
                "按分类分节展示；注册表策略与计划任务逐项读回验证，已符合目标状态的项自动跳过（幂等）。",
                OptimizeGroupSeverity.Normal,
                string.Empty,
                isExpanded: false,
                useToggleTemplate: false,
                groupByCategory: true),
            new(
                OptimizePhase.Defender,
                "阶段 3 · 安全与服务优化（含 Defender 停用，需重启）",
                "按分类分节展示；安全隐私与服务优化项逐项读回验证，受篡改保护影响时脚本如实回报。",
                OptimizeGroupSeverity.Warning,
                "需重启生效；受篡改保护影响的写入可能被拒绝或还原，脚本会如实回报。",
                isExpanded: false,
                useToggleTemplate: false,
                groupByCategory: true)
        };

        AddDebloatAppxItems(groups[0], legacy.Debloat);
        AddDebloatOptimizeItems(groups[1], legacy.Debloat);
        AddDefenderItems(groups[2], legacy.Debloat);

        var original = new OptimizeGroupViewModel(
            OptimizePhase.Original,
            "阶段 4 · 原创工具",
            "不内置或下载任何厂商版权素材，不删除任何现有文件。",
            OptimizeGroupSeverity.Normal,
            string.Empty,
            isExpanded: true,
            useToggleTemplate: true);
        AddOemItem(original, legacy.Oem);
        AddImmunityItem(original, legacy.Immunity);
        if (original.Items.Count > 0)
        {
            groups.Add(original);
        }

        OptimizeGroupViewModel? other = null;
        foreach (var catalog in legacy.Catalogs)
        {
            var catalogName = catalog.Metadata?.DisplayName ?? catalog.Metadata?.Id ?? "未命名清单";
            foreach (var catalogGroup in catalog.Groups)
            {
                var phase = OptimizePhaseClassifier.Classify(catalog, catalogGroup);
                var target = phase switch
                {
                    OptimizePhase.Appx => groups[0],
                    OptimizePhase.System => groups[1],
                    OptimizePhase.Defender => groups[2],
                    OptimizePhase.Original => groups[3],
                    _ => other ??= new OptimizeGroupViewModel(
                        OptimizePhase.Other,
                        "其他（未能自动归类的优化项）",
                        "以下目录分组未能按语义自动归入阶段，默认折叠；请展开核对后再决定是否保留。",
                        OptimizeGroupSeverity.Normal,
                        string.Empty,
                        isExpanded: false,
                        useToggleTemplate: false)
                };
                AddCatalogGroupItems(target, catalog, catalogGroup, catalogName, legacy.ImageOs, gpoMap, itemOverrides);
            }
        }

        if (other is not null)
        {
            groups.Add(other);
        }

        return groups;
    }

    private static void AddDebloatAppxItems(OptimizeGroupViewModel group, DebloatManifestSet set)
    {
        foreach (var groupName in DebloatCatalog.AppxGroups(set))
        {
            foreach (var package in set.AppxSelection.Packages)
            {
                if (package.Remove != true
                    || !string.Equals(package.Group, groupName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var displayName = string.IsNullOrWhiteSpace(package.DisplayName)
                    ? package.Name
                    : package.DisplayName;
                var detail = string.Join(
                    "\n",
                    new[]
                    {
                        "程序包：" + package.Name,
                        "分组：" + groupName,
                        package.Note is null ? null : "备注：" + package.Note.Trim(),
                        "移除方式：卸载当前用户与所有用户的已安装包，并移除系统预配（Remove-AppxPackage -AllUsers / Remove-AppxProvisionedPackage）。",
                        "保护：protected 名单、框架包、资源包与 NonRemovable 包始终不触碰；未安装且无预配时自动跳过。",
                        "还原：AppX 卸载不可撤销，需要时从 Microsoft Store 重新安装。"
                    }.Where(line => !string.IsNullOrEmpty(line)));
                group.AddItem(new OptimizeItemViewModel(
                    "appx:" + package.Name,
                    displayName!,
                    "AppX · " + groupName,
                    "清单 confirmed-remove 的预装应用；取消勾选即保留。",
                    "移除",
                    1,
                    OptimizeItemSource.DebloatAppx,
                    package.Name,
                    isCombo: false,
                    detail,
                    impact: "卸载后该应用不可用，新建账户也不再预装；需要时从 Microsoft Store 重新安装。"));
            }
        }
    }

    private static void AddDebloatOptimizeItems(OptimizeGroupViewModel group, DebloatManifestSet set)
    {
        foreach (var groupName in DebloatCatalog.OptimizeGroups(set))
        {
            var registryItems = set.Optimizations.RegistryValues
                .Where(item => string.Equals(item.Group, groupName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var taskItems = set.Optimizations.ScheduledTasks
                .Where(task => string.Equals(task.Group, groupName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var badge = registryItems.Count > 0 && taskItems.Count > 0
                ? $"注册表 {registryItems.Count} · 任务 {taskItems.Count}"
                : taskItems.Count > 0
                    ? $"任务 {taskItems.Count}"
                    : $"注册表 {registryItems.Count}";
            var detailLines = new List<string>
            {
                $"注册表 {registryItems.Count} 项、计划任务 {taskItems.Count} 个（逐项读回验证）"
            };
            detailLines.AddRange(registryItems
                .Take(6)
                .Select(item => $"reg {item.Hive}\\{item.Key}\\{item.Name} = {item.Value}（{item.Type}）"
                    + (string.IsNullOrWhiteSpace(item.Description) ? string.Empty : "｜" + item.Description)));
            if (registryItems.Count > 6)
            {
                detailLines.Add($"…另 {registryItems.Count - 6} 项注册表");
            }

            detailLines.AddRange(taskItems
                .Take(4)
                .Select(task => $"schtasks /Change /TN \"{task.Path}\" /DISABLE"));
            if (taskItems.Count > 4)
            {
                detailLines.Add($"…另 {taskItems.Count - 4} 个计划任务");
            }

            group.AddItem(new OptimizeItemViewModel(
                "optimize:" + groupName,
                "关闭" + groupName,
                "注册表与计划任务",
                $"注册表 {registryItems.Count} 项、计划任务 {taskItems.Count} 个；逐项读回验证后执行。",
                badge,
                registryItems.Count + taskItems.Count,
                OptimizeItemSource.DebloatOptimize,
                groupName,
                isCombo: false,
                string.Join("\n", detailLines),
                section: "基础优化（注册表与计划任务）",
                impact: DebloatGroupImpact(groupName)));
        }
    }

    private static readonly Dictionary<string, string> DebloatGroupImpacts = new(StringComparer.Ordinal)
    {
        ["搜索与联机内容"] = "关闭搜索面板的网页结果与联网搜索；本地文件搜索不受影响。",
        ["游戏录制"] = "关闭 Game DVR 后台录制；Win+G 游戏栏录制不可用。",
        ["小组件"] = "关闭任务栏小组件资讯流（Win11 生效）；Win10 无感。",
        ["遥测与客户体验改进"] = "停用兼容性评估与体验计划等计划任务；不再上报使用数据，更新兼容性评估可能略延后。"
    };

    private static string DebloatGroupImpact(string groupName)
        => DebloatGroupImpacts.TryGetValue(groupName, out var text)
            ? text
            : "执行后「" + groupName + "」相关的注册表与计划任务将被修改；可随时取消勾选并按专家明细恢复。";

    private static void AddDefenderItems(OptimizeGroupViewModel group, DebloatManifestSet set)
    {
        const string Section = "Defender 停用";
        var defender = set.Optimizations.DefenderPolicy;
        var tamper = defender?.TamperProtection;
        group.AddItem(new OptimizeItemViewModel(
            "defender:" + DebloatCatalog.DefenderTamperGroup,
            "关闭篡改保护",
            "Defender 策略",
            tamper?.Note ?? "尝试写入篡改保护相关注册表；受保护时脚本如实回报退出码。",
            tamper is null ? "未配置" : "策略 1 项",
            tamper is null ? 0 : 1,
            OptimizeItemSource.DebloatDefender,
            DebloatCatalog.DefenderTamperGroup,
            isCombo: false,
            tamper is null ? string.Empty : $"reg {tamper.Hive}\\{tamper.Key}\\{tamper.Name} = {tamper.Value}",
            section: Section,
            impact: "Defender 的自我保护被关闭，后续停用策略更易写入；防护本身尚未改变，需配合其余两项，重启后生效。"));
        group.AddItem(new OptimizeItemViewModel(
            "defender:" + DebloatCatalog.DefenderPoliciesGroup,
            "关闭 Defender 防护策略",
            "Defender 策略",
            "写入禁用 Defender 的策略注册表值；需要重启生效。",
            $"策略 {defender?.Policies.Count ?? 0} 项",
            defender?.Policies.Count ?? 0,
            OptimizeItemSource.DebloatDefender,
            DebloatCatalog.DefenderPoliciesGroup,
            isCombo: false,
            BuildPolicyDetail(
                defender?.Policies ?? [],
                $"策略 {defender?.Policies.Count ?? 0} 项"),
            section: Section,
            impact: "Defender 防病毒与实时保护被策略停用；系统将处于无实时防护状态，改回策略可恢复（需重启）。"));
        group.AddItem(new OptimizeItemViewModel(
            "defender:" + DebloatCatalog.DefenderServicesGroup,
            "禁用 Defender 服务",
            "Defender 服务",
            "将相关服务启动类型改为禁用；需要重启生效。",
            $"服务 {defender?.Services.Count ?? 0} 个",
            defender?.Services.Count ?? 0,
            OptimizeItemSource.DebloatDefender,
            DebloatCatalog.DefenderServicesGroup,
            isCombo: false,
            BuildServiceDetail(defender?.Services ?? []),
            section: Section,
            impact: "Defender 相关后台服务不再自动启动；实时防护随之停止，需重启生效、手动恢复启动类型。"));
    }

    private static void AddOemItem(OptimizeGroupViewModel group, OemBrandManifest? manifest)
    {
        if (manifest is null)
        {
            return;
        }

        group.AddItem(new OptimizeItemViewModel(
            "oem:oeminformation",
            "电脑品牌厂商自动注入（OEMInformation）",
            "原创工具",
            "按本机 SMBIOS 匹配品牌清单写入 OEMInformation；支持自备位图 assets\\oem\\<品牌>\\logo.bmp。",
            $"品牌 {manifest.Brands.Count} 个",
            manifest.Brands.Count,
            OptimizeItemSource.Oem,
            groupKey: null,
            isCombo: false,
            string.Join("\n", manifest.Brands.Take(8).Select(brand => "SMBIOS 匹配 → " + brand.Manufacturer))
                + (manifest.Brands.Count > 8 ? $"\n…另 {manifest.Brands.Count - 8} 个品牌" : string.Empty),
            impact: "仅在“关于”页写入 OEM 品牌与支持信息；不改任何系统文件，取消勾选即不写入。"));
    }

    private static void AddImmunityItem(OptimizeGroupViewModel group, ImmunityCatalog? catalog)
    {
        if (catalog is null)
        {
            return;
        }

        group.AddItem(new OptimizeItemViewModel(
            "immunity:placeholder",
            "流氓软件免疫（占位阻断）",
            "原创工具",
            "在常见安装路径预建只读隐藏占位项阻断推广内容落地；不删除任何现有文件。",
            $"路径 {catalog.PathCount} 个",
            catalog.PathCount,
            OptimizeItemSource.Immunity,
            groupKey: null,
            isCombo: false,
            string.Join("\n", catalog.Entries.Take(8).Select(entry => "占位族：" + entry.Name))
                + (catalog.Entries.Count > 8 ? $"\n…另 {catalog.Entries.Count - 8} 个占位族" : string.Empty),
            impact: "预建只读占位路径干扰捆绑推广落地；不删除现有文件，逐项删除占位即可还原。"));
    }

    private static string BuildPolicyDetail(List<DebloatRegistryItem> policies, string badge)
    {
        var lines = policies
            .Take(6)
            .Select(item => $"reg {item.Hive}\\{item.Key}\\{item.Name} = {item.Value}（{item.Type}）"
                + (string.IsNullOrWhiteSpace(item.Description) ? string.Empty : "｜" + item.Description))
            .ToList();
        if (policies.Count > 6)
        {
            lines.Add($"…另 {policies.Count - 6} 项（{badge}）");
        }

        return string.Join("\n", lines);
    }

    private static string BuildServiceDetail(List<DebloatServiceItem> services)
    {
        var lines = services
            .Take(6)
            .Select(service => $"sc {service.Name} start= {service.Startup}"
                + (string.IsNullOrWhiteSpace(service.Note) ? string.Empty : "｜" + service.Note))
            .ToList();
        if (services.Count > 6)
        {
            lines.Add($"…另 {services.Count - 6} 个服务");
        }

        return string.Join("\n", lines);
    }

    /// <summary>把清单显示名缩短为分类小节用的来源名（去括注、去“系统优化”等修饰）。</summary>
    private static string ShortSourceName(string catalogName)
    {
        var name = catalogName.Trim();
        var paren = name.IndexOfAny(['（', '(']);
        if (paren > 0)
        {
            name = name[..paren].Trim();
        }

        var space = name.IndexOf(' ');
        if (space > 0)
        {
            name = name[..space].Trim();
        }

        return name.EndsWith("系统优化", StringComparison.Ordinal) && name.Length > 4
            ? name[..^4].Trim()
            : name;
    }

    private static void AddCatalogGroupItems(
        OptimizeGroupViewModel target,
        OptimizeCatalog catalog,
        OptimizeGroup catalogGroup,
        string catalogName,
        ImageOsInfo? imageOs,
        OptimizeGpoMap? gpoMap,
        IReadOnlyDictionary<string, OptimizeItemOverrideEntry>? itemOverrides)
    {
        var groupName = catalogGroup.Name ?? catalogGroup.Id ?? "未命名分组";
        var defaultSection = ShortSourceName(catalogName) + " · " + groupName;
        foreach (var item in catalogGroup.Items)
        {
            if (OptimizeConditionEvaluator.Evaluate(item.Condition, imageOs)
                == OptimizeApplicability.DoesNotApply)
            {
                continue;
            }

            var displayName = item.Name ?? item.Id ?? "未命名条目";
            var category = catalogName + " · " + groupName;
            var section = defaultSection;
            var impact = string.Empty;
            if (item.Id is not null
                && itemOverrides is not null
                && itemOverrides.TryGetValue(item.Id, out var itemOverride))
            {
                if (!string.IsNullOrWhiteSpace(itemOverride.DisplayName))
                {
                    displayName = itemOverride.DisplayName;
                }

                if (!string.IsNullOrWhiteSpace(itemOverride.Section))
                {
                    section = ShortSourceName(catalogName) + " · " + itemOverride.Section;
                    category = section;
                }

                impact = itemOverride.Impact ?? string.Empty;
            }

            var isCombo = string.Equals(item.Kind, "combo", StringComparison.Ordinal);
            var description = string.Join(
                "\n",
                new[] { item.Warning is null ? null : "警告：" + item.Warning.Trim(),
                        item.Note is null ? null : "备注：" + item.Note.Trim() }
                    .Where(line => !string.IsNullOrEmpty(line)));
            var mapped = isCombo
                ? gpoMap is not null
                    && item.Options.Any(option => option.Operations.Count > 0
                        && gpoMap.Resolve(option.Operations).AppliedEntries.Count > 0)
                : gpoMap?.Resolve(item.Operations).AppliedEntries.Count > 0;
            var badge = isCombo
                ? mapped ? $"组合 {item.Options.Count} 选项 · 含组策略" : $"组合 {item.Options.Count} 选项"
                : mapped ? $"{item.Operations.Count} 项操作 · 含组策略" : $"{item.Operations.Count} 项操作";
            var vm = new OptimizeItemViewModel(
                item.Id ?? string.Empty,
                displayName,
                category,
                description,
                badge,
                isCombo ? item.Options.Count : item.Operations.Count,
                OptimizeItemSource.Catalog,
                groupKey: null,
                isCombo,
                isCombo
                    ? "组合项：请在下拉框中选择目标状态；默认“不修改”。"
                    : BuildOperationsDetail(item.Operations, gpoMap),
                section: section,
                impact: impact);
            if (isCombo)
            {
                vm.Options.Add(new OptimizeItemOptionViewModel(
                    null,
                    "不修改",
                    "保留系统当前值，不写入任何内容。"));
                foreach (var option in item.Options)
                {
                    vm.Options.Add(new OptimizeItemOptionViewModel(
                        option.Id,
                        option.Name ?? option.Id ?? "未命名选项",
                        BuildOperationsDetail(option.Operations, gpoMap)));
                }

                vm.SelectedOption = vm.Options[0];
            }

            target.AddItem(vm);
        }
    }

    private const int MaxDetailedOperations = 8;

    private static string BuildOperationsDetail(
        List<OptimizeOperation> operations,
        OptimizeGpoMap? gpoMap)
    {
        var resolution = gpoMap?.Resolve(operations);
        var effective = resolution?.EffectiveOperations ?? operations;
        var lines = new List<string>
        {
            resolution is { AppliedEntries.Count: > 0 }
                ? $"实际写入 {effective.Count} 项操作（其中 {resolution.MappedPolicies.Count} 项旧注册表写法已改用组策略）"
                : $"实际写入 {effective.Count} 项操作"
        };
        if (resolution is { AppliedEntries.Count: > 0 })
        {
            lines.Add("组策略实现：" + string.Join(
                "；",
                resolution.AppliedEntries
                    .Select(entry => entry.Description ?? entry.Id)
                    .Distinct(StringComparer.Ordinal)));
            var notes = resolution.AppliedEntries
                .Select(entry => entry.PolicyNote)
                .Where(note => !string.IsNullOrWhiteSpace(note))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (notes.Count > 0)
            {
                lines.Add("范围提示：" + string.Join("；", notes));
            }
        }

        for (var index = 0; index < effective.Count && index < MaxDetailedOperations; index++)
        {
            var operation = effective[index];
            lines.Add($"{index + 1}. {DescribeOperation(operation)}");
            var revert = DescribeRevert(operation, resolution);
            if (revert.Length > 0)
            {
                lines.Add("   ↳ " + revert);
            }
        }

        if (effective.Count > MaxDetailedOperations)
        {
            lines.Add($"…另 {effective.Count - MaxDetailedOperations} 项操作（完整内容见清单条目）");
        }

        return string.Join("\n", lines);
    }

    private static string DescribeOperation(OptimizeOperation operation) => operation.Kind switch
    {
        "regWrite" => $"{RegistryTag(operation)} {FullPath(operation)} = {operation.Data}（{operation.Type}"
            + (operation.Operator is null ? string.Empty : $"，按位 {operation.Operator}")
            + "）" + (operation.X86View ? "（32 位视图）" : string.Empty),
        "regDelete" => $"{RegistryTag(operation)} 删除 {FullPath(operation)}",
        "regMove" => "[注册表] 移动 "
            + $"{operation.Hive}\\{operation.Key}\\{operation.Name} → "
            + $"{operation.NewHive}\\{operation.NewKey}\\{operation.NewName}",
        "regBitSet" => $"[注册表·位] {operation.Hive}\\{operation.Key}\\{operation.Name}"
            + $" 第 {operation.ByteIndex} 字节第 {operation.Bit} 位 = {operation.Enabled}"
            + (operation.X86View ? "（32 位视图）" : string.Empty),
        "serviceStart" => $"[服务] {operation.Service} 启动类型 → "
            + DescribeStartType(operation.StartType)
            + $"（{operation.StartType}）",
        "hibernate" => $"[系统] 休眠 → {(operation.Enabled == true ? "启用" : "禁用")}（powercfg）",
        "wfpNetworkEvents" => $"[系统] WFP 网络事件 → {(operation.Enabled == true ? "启用" : "禁用")}（netsh）",
        "command" => "[命令] " + operation.Command,
        _ => operation.Kind ?? "未知操作"
    };

    private static string DescribeRevert(
        OptimizeOperation operation,
        OptimizeGpoResolution? resolution)
    {
        if (resolution is not null
            && resolution.MappedPolicies.TryGetValue(operation, out var entry))
        {
            return "组策略还原：" + (string.IsNullOrWhiteSpace(entry.Gpedit)
                ? "在 gpedit.msc 中改回“未配置”。"
                : entry.Gpedit!);
        }

        return operation.Kind switch
        {
            "regWrite" when IsPolicyKey(operation) =>
                "位于策略分支：gpedit.msc 中改回“未配置”；模板中找不到时删除该值。",
            "regWrite" => "还原：" + RegDeleteCommand(operation) + "（删除后恢复系统默认）。",
            "regDelete" => "还原：重新创建被删除的值（清单未记录原内容）。",
            "regMove" => $"还原：将值移回 {operation.Hive}\\{operation.Key}。",
            "regBitSet" => $"还原：将第 {operation.ByteIndex} 字节第 {operation.Bit} 位写回 "
                + (operation.Enabled == true ? "0" : "1") + "（原字节未记录）。",
            "serviceStart" => $"还原：services.msc → {operation.Service} → 启动类型改回原值。",
            "hibernate" => $"还原：powercfg -hibernate {(operation.Enabled == true ? "off" : "on")}。",
            "wfpNetworkEvents" =>
                $"还原：netsh wfp set options netevents={(operation.Enabled == true ? "off" : "on")}。",
            "command" => "还原：该命令无自动反向操作，请按语义手动还原。",
            _ => string.Empty
        };
    }

    private static string RegDeleteCommand(OptimizeOperation operation)
    {
        var path = operation.Hive + "\\" + operation.Key;
        return string.IsNullOrEmpty(operation.Name)
            ? $"reg delete \"{path}\" /ve /f"
            : $"reg delete \"{path}\" /v \"{operation.Name}\" /f";
    }

    private static string FullPath(OptimizeOperation operation)
        => operation.Hive + "\\" + operation.Key
            + (string.IsNullOrEmpty(operation.Name) ? "（默认值）" : "\\" + operation.Name);

    private static string RegistryTag(OptimizeOperation operation)
        => IsPolicyKey(operation) ? "[策略]" : "[注册表]";

    private static bool IsPolicyKey(OptimizeOperation operation)
        => operation.Key is not null && IsPolicyKey(operation.Key);

    private static bool IsPolicyKey(string key)
        => key.Contains("\\Policies\\", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("Policies\\", StringComparison.OrdinalIgnoreCase)
            || key.EndsWith("\\Policies", StringComparison.OrdinalIgnoreCase)
            || key.Contains("CurrentVersion\\Policies", StringComparison.OrdinalIgnoreCase);

    private static string DescribeStartType(int? startType) => startType switch
    {
        2 => "自动",
        3 => "手动",
        4 => "禁用",
        _ => startType?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "未知"
    };
}

/// <summary>按清单来源与分组语义把目录条目归入阶段；未知分组按名称归入防御或系统优化。</summary>
internal static class OptimizePhaseClassifier
{
    /// <summary>判定目录分组应归入的阶段。</summary>
    /// <param name="catalog">分组所属清单。</param>
    /// <param name="group">目录分组。</param>
    /// <returns>阶段。</returns>
    public static OptimizePhase Classify(OptimizeCatalog catalog, OptimizeGroup group)
    {
        var catalogId = catalog.Metadata?.Id;
        var groupId = group.Id;
        if (string.Equals(catalogId, "dismpp-system-optimization", StringComparison.Ordinal))
        {
            return groupId switch
            {
                "g03" or "g17" => OptimizePhase.Defender,
                _ => OptimizePhase.System
            };
        }

        if (string.Equals(catalogId, "win11-easy-optimize", StringComparison.Ordinal))
        {
            return groupId is "we-g2" or "we-g7"
                ? OptimizePhase.Defender
                : OptimizePhase.System;
        }

        if (string.Equals(catalogId, "xiaoyuer-optimize", StringComparison.Ordinal))
        {
            return groupId == "xy-g1"
                ? OptimizePhase.Defender
                : OptimizePhase.System;
        }

        var name = group.Name ?? string.Empty;
        if (name.Contains("其他", StringComparison.Ordinal) || name.Contains("杂项", StringComparison.Ordinal))
        {
            return OptimizePhase.Other;
        }

        // 阶段 1 只收纳 debloat 清单的 AppX 包，目录分组一律归入系统优化或“其他”。
        if (name.Contains("Defender", StringComparison.OrdinalIgnoreCase)
            || name.Contains("安全", StringComparison.Ordinal)
            || name.Contains("服务", StringComparison.Ordinal))
        {
            return OptimizePhase.Defender;
        }

        return OptimizePhase.System;
    }
}

/// <summary>阶段卡片显示模型：一个阶段（或其他分组）与其中的可勾选条目。</summary>
public sealed partial class OptimizeGroupViewModel : ObservableObject
{
    private readonly bool _useToggleTemplate;
    private readonly bool _groupByCategory;
    private bool _updatingState;
    private bool _bulkUpdating;

    /// <summary>创建阶段分组。</summary>
    /// <param name="phase">所属阶段。</param>
    /// <param name="header">标题。</param>
    /// <param name="subHeader">说明。</param>
    /// <param name="severity">风险级别。</param>
    /// <param name="warningText">展开时警示条文案（正常级别可为空）。</param>
    /// <param name="isExpanded">初始展开状态。</param>
    /// <param name="useToggleTemplate">子项使用右侧开关模板（原创工具）。</param>
    /// <param name="groupByCategory">子项按来源分类分节展示（阶段 2）。</param>
    public OptimizeGroupViewModel(
        OptimizePhase phase,
        string header,
        string subHeader,
        OptimizeGroupSeverity severity,
        string warningText,
        bool isExpanded,
        bool useToggleTemplate,
        bool groupByCategory = false)
    {
        Phase = phase;
        Header = header;
        SubHeader = subHeader;
        Severity = severity;
        WarningText = warningText;
        IsExpanded = isExpanded;
        _useToggleTemplate = useToggleTemplate;
        _groupByCategory = groupByCategory;
    }

    /// <summary>选择变化时通知宿主重算会话与汇总。</summary>
    internal Action<OptimizeGroupViewModel>? SelectionChanged { get; set; }

    /// <summary>所属阶段。</summary>
    public OptimizePhase Phase { get; }

    /// <summary>标题。</summary>
    public string Header { get; }

    /// <summary>说明。</summary>
    public string SubHeader { get; }

    /// <summary>风险级别。</summary>
    public OptimizeGroupSeverity Severity { get; }

    /// <summary>展开时的警示条文案。</summary>
    public string WarningText { get; }

    /// <summary>子项是否使用右侧开关模板。</summary>
    public bool UseToggleTemplate => _useToggleTemplate;

    /// <summary>分组内全部条目。</summary>
    public ObservableCollection<OptimizeItemViewModel> Items { get; } = [];

    /// <summary>当前搜索条件下可见的条目。</summary>
    public ObservableCollection<OptimizeItemViewModel> VisibleItems { get; } = [];

    /// <summary>按来源分类的条目小节（仅 groupByCategory 的分组使用）。</summary>
    public ObservableCollection<OptimizeCategorySectionViewModel> Sections { get; } = [];

    /// <summary>折叠状态。</summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    /// <summary>分组状态（全部勾选 / 部分勾选 / 全部未选）。</summary>
    [ObservableProperty]
    public partial OptimizeGroupState GroupState { get; set; }

    /// <summary>标题旁的已选计数。</summary>
    [ObservableProperty]
    public partial string SelectionText { get; set; } = "已选 0/0";

    /// <summary>搜索命中文案（无搜索时为空）。</summary>
    [ObservableProperty]
    public partial string MatchText { get; set; } = string.Empty;

    /// <summary>搜索未命中时的卡片透明度（0.4）。</summary>
    [ObservableProperty]
    public partial double SearchOpacity { get; set; } = 1d;

    /// <summary>组总开关是否开启（存在任意勾选的复选项）。</summary>
    public bool IsGroupEnabled
    {
        get => _isGroupEnabled;
        set
        {
            if (!SetProperty(ref _isGroupEnabled, value))
            {
                return;
            }

            if (!_updatingState)
            {
                BulkSet(value);
            }
        }
    }

    private bool _isGroupEnabled;

    /// <summary>追加条目并路由其选择变化。</summary>
    /// <param name="item">优化条目。</param>
    public void AddItem(OptimizeItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.SelectionChanged = OnItemSelectionChanged;
        Items.Add(item);
        VisibleItems.Add(item);
        if (!_groupByCategory)
        {
            return;
        }

        var section = Sections.FirstOrDefault(existing =>
            string.Equals(existing.Header, item.Section, StringComparison.Ordinal));
        if (section is null)
        {
            section = new OptimizeCategorySectionViewModel(item.Section);
            Sections.Add(section);
        }

        section.AddItem(item);
    }

    /// <summary>批量设置复选项（组合项保持不变）。</summary>
    /// <param name="value">是否勾选。</param>
    public void BulkSet(bool value)
    {
        _bulkUpdating = true;
        foreach (var item in Items.Where(item => !item.IsCombo))
        {
            item.IsChecked = value;
        }

        _bulkUpdating = false;
        RefreshState();
        SelectionChanged?.Invoke(this);
    }

    /// <summary>按子项重算分组状态与计数。</summary>
    public void RefreshState()
    {
        var checkable = Items.Where(item => !item.IsCombo).ToList();
        var selected = checkable.Count(item => item.IsChecked);
        var activeCombos = Items.Count(item => item.IsCombo && item.IsSelected);
        var state = checkable.Count == 0
            ? (activeCombos > 0 ? OptimizeGroupState.Indeterminate : OptimizeGroupState.Off)
            : selected == 0
                ? OptimizeGroupState.Off
                : selected == checkable.Count
                    ? OptimizeGroupState.On
                    : OptimizeGroupState.Indeterminate;
        _updatingState = true;
        IsGroupEnabled = selected > 0;
        GroupState = state;
        SelectionText = checkable.Count == 0
            ? $"组合 {activeCombos}"
            : $"已选 {selected}/{checkable.Count}"
                + (activeCombos > 0 ? $" · 组合 {activeCombos}" : string.Empty);
        _updatingState = false;
        foreach (var section in Sections)
        {
            section.RefreshState();
        }
    }

    /// <summary>按搜索词过滤；无命中的分组降低透明度，命中的分组自动展开。</summary>
    /// <param name="query">搜索词（空串显示全部）。</param>
    public void ApplyFilter(string query)
    {
        VisibleItems.Clear();
        foreach (var item in Items)
        {
            if (query.Length == 0 || item.Matches(query))
            {
                VisibleItems.Add(item);
            }
        }

        foreach (var section in Sections)
        {
            section.ApplyFilter(query);
        }

        MatchText = query.Length == 0 ? string.Empty : $"命中 {VisibleItems.Count} 项";
        SearchOpacity = query.Length > 0 && VisibleItems.Count == 0 ? 0.4d : 1d;
        if (query.Length > 0 && VisibleItems.Count > 0 && !IsExpanded)
        {
            IsExpanded = true;
        }
    }

    private void OnItemSelectionChanged(OptimizeItemViewModel item)
    {
        if (_bulkUpdating)
        {
            return;
        }

        RefreshState();
        if (!_updatingState)
        {
            SelectionChanged?.Invoke(this);
        }
    }
}

/// <summary>单个优化条目：复选框（整体开关）或组合框（多选一，含“不修改”）。</summary>
public sealed partial class OptimizeItemViewModel : ObservableObject
{
    private readonly string _staticDetail;

    /// <summary>创建优化条目。</summary>
    /// <param name="id">条目标识（debloat 项带前缀，目录项沿用清单 id）。</param>
    /// <param name="displayName">显示名称。</param>
    /// <param name="category">来源分组（专家模式显示）。</param>
    /// <param name="description">说明或警告（专家模式显示）。</param>
    /// <param name="impactBadge">右侧影响徽标文案。</param>
    /// <param name="impactCount">影响数量。</param>
    /// <param name="source">来源类型。</param>
    /// <param name="groupKey">debloat 清单中的分组名（目录项为 null）。</param>
    /// <param name="isCombo">是否为组合框条目。</param>
    /// <param name="staticDetail">复选项的技术细节（专家模式显示）。</param>
    /// <param name="section">所属分类小节标题（默认与来源分组相同）。</param>
    /// <param name="impact">新手模式一句话解析（做什么、影响什么功能）；为空则不显示。</param>
    public OptimizeItemViewModel(
        string id,
        string displayName,
        string category,
        string description,
        string impactBadge,
        int impactCount,
        OptimizeItemSource source,
        string? groupKey,
        bool isCombo,
        string staticDetail,
        string? section = null,
        string impact = "")
    {
        Id = id;
        DisplayName = displayName;
        Category = category;
        Description = description;
        ImpactBadge = impactBadge;
        ImpactCount = impactCount;
        Source = source;
        GroupKey = groupKey;
        IsCombo = isCombo;
        _staticDetail = staticDetail;
        Section = section ?? category;
        Impact = impact;
    }

    /// <summary>选择变化时通知所在分组。</summary>
    internal Action<OptimizeItemViewModel>? SelectionChanged { get; set; }

    /// <summary>条目标识。</summary>
    public string Id { get; }

    /// <summary>显示名称。</summary>
    public string DisplayName { get; }

    /// <summary>来源分组。</summary>
    public string Category { get; }

    /// <summary>所属分类小节标题（分节展示时作为小节标题）。</summary>
    public string Section { get; }

    /// <summary>说明或警告。</summary>
    public string Description { get; }

    /// <summary>新手模式一句话解析（做什么、影响什么功能）。</summary>
    public string Impact { get; }

    /// <summary>影响徽标文案。</summary>
    public string ImpactBadge { get; }

    /// <summary>影响数量。</summary>
    public int ImpactCount { get; }

    /// <summary>来源类型。</summary>
    public OptimizeItemSource Source { get; }

    /// <summary>debloat 清单分组名（目录项为 null）。</summary>
    public string? GroupKey { get; }

    /// <summary>是否为组合框条目。</summary>
    public bool IsCombo { get; }

    /// <summary>复选框条目是否勾选。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelected))]
    public partial bool IsChecked { get; set; }

    /// <summary>组合框当前选项。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelected))]
    [NotifyPropertyChangedFor(nameof(TechnicalDetail))]
    [NotifyPropertyChangedFor(nameof(DetailVisibility))]
    public partial OptimizeItemOptionViewModel? SelectedOption { get; set; }

    /// <summary>专家模式：显示说明与技术细节。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailVisibility))]
    [NotifyPropertyChangedFor(nameof(CategoryVisibility))]
    [NotifyPropertyChangedFor(nameof(BeginnerImpactVisibility))]
    public partial bool IsExpertMode { get; set; }

    /// <summary>组合框选项（首项为“不修改”）。</summary>
    public ObservableCollection<OptimizeItemOptionViewModel> Options { get; } = [];

    /// <summary>条目是否生效（复选项勾选或组合项选择了目标状态）。</summary>
    public bool IsSelected => IsCombo ? SelectedOption?.OptionId is not null : IsChecked;

    /// <summary>专家模式下的技术细节（注册表键名、服务名等）。</summary>
    public string TechnicalDetail => IsCombo
        ? SelectedOption?.TechnicalDetail ?? string.Empty
        : _staticDetail;

    /// <summary>复选框可见性。</summary>
    public Visibility CheckBoxVisibility
        => IsCombo ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>组合框可见性。</summary>
    public Visibility ComboVisibility
        => IsCombo ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>说明可见性（专家模式）。</summary>
    public Visibility DetailVisibility
        => IsExpertMode
            && (Description.Length > 0 || TechnicalDetail.Length > 0)
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>来源分组可见性（专家模式）。</summary>
    public Visibility CategoryVisibility
        => IsExpertMode && Category.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>新手解析可见性（新手模式且有解析文案）。</summary>
    public Visibility BeginnerImpactVisibility
        => !IsExpertMode && Impact.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>影响徽标可见性。</summary>
    public Visibility ImpactVisibility
        => ImpactCount > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>条目是否命中搜索词（名称 / 来源 / 说明 / 解析 / 技术细节）。</summary>
    /// <param name="query">搜索词。</param>
    /// <returns>命中返回 true。</returns>
    public bool Matches(string query)
        => DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Category.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Description.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Impact.Contains(query, StringComparison.OrdinalIgnoreCase)
            || TechnicalDetail.Contains(query, StringComparison.OrdinalIgnoreCase);

    partial void OnIsCheckedChanged(bool value) => SelectionChanged?.Invoke(this);

    partial void OnSelectedOptionChanged(OptimizeItemOptionViewModel? value)
        => SelectionChanged?.Invoke(this);
}

/// <summary>组合框条目的一个选项；OptionId 为 null 表示“不修改”。</summary>
public sealed class OptimizeItemOptionViewModel
{
    /// <summary>创建选项。</summary>
    /// <param name="optionId">选项标识；null 表示“不修改”。</param>
    /// <param name="name">显示名称。</param>
    /// <param name="technicalDetail">选中后的技术细节。</param>
    public OptimizeItemOptionViewModel(string? optionId, string name, string technicalDetail)
    {
        OptionId = optionId;
        Name = name;
        TechnicalDetail = technicalDetail;
    }

    /// <summary>选项标识；null 表示不修改。</summary>
    public string? OptionId { get; }

    /// <summary>显示名称。</summary>
    public string Name { get; }

    /// <summary>选中后的技术细节。</summary>
    public string TechnicalDetail { get; }
}

/// <summary>阶段卡片内的分类小节：按来源分组把条目分节展示（阶段 2）。</summary>
public sealed partial class OptimizeCategorySectionViewModel : ObservableObject
{
    private bool _hasVisibleItems = true;

    /// <summary>创建分类小节。</summary>
    /// <param name="header">小节标题（来源分类名）。</param>
    public OptimizeCategorySectionViewModel(string header)
    {
        Header = header;
    }

    /// <summary>小节标题。</summary>
    public string Header { get; }

    /// <summary>小节内全部条目。</summary>
    public List<OptimizeItemViewModel> Items { get; } = [];

    /// <summary>当前搜索条件下可见的条目。</summary>
    public ObservableCollection<OptimizeItemViewModel> VisibleItems { get; } = [];

    /// <summary>小节计数文案（已选 x/y）。</summary>
    [ObservableProperty]
    public partial string Summary { get; set; } = "已选 0/0";

    /// <summary>小节可见性（搜索无命中时整节隐藏）。</summary>
    public Visibility SectionVisibility
        => _hasVisibleItems ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>追加条目。</summary>
    /// <param name="item">优化条目。</param>
    internal void AddItem(OptimizeItemViewModel item)
    {
        Items.Add(item);
        VisibleItems.Add(item);
    }

    /// <summary>按子项重算小节计数。</summary>
    public void RefreshState()
    {
        var checkable = Items.Where(item => !item.IsCombo).ToList();
        var selected = checkable.Count(item => item.IsChecked);
        var combos = Items.Count(item => item.IsCombo && item.IsSelected);
        Summary = checkable.Count == 0
            ? $"组合 {combos}"
            : $"已选 {selected}/{checkable.Count}"
                + (combos > 0 ? $" · 组合 {combos}" : string.Empty);
    }

    /// <summary>按搜索词过滤小节内条目；无命中时整节隐藏。</summary>
    /// <param name="query">搜索词（空串显示全部）。</param>
    public void ApplyFilter(string query)
    {
        VisibleItems.Clear();
        foreach (var item in Items)
        {
            if (query.Length == 0 || item.Matches(query))
            {
                VisibleItems.Add(item);
            }
        }

        var hasVisible = query.Length == 0 || VisibleItems.Count > 0;
        if (_hasVisibleItems != hasVisible)
        {
            _hasVisibleItems = hasVisible;
            OnPropertyChanged(nameof(SectionVisibility));
        }
    }
}
