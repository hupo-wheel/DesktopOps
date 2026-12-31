using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Core.Images;
using DesktopOps.Core.Settings;
using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Imaging;
using DesktopOps.Infrastructure.Immunity;
using DesktopOps.Infrastructure.Manifests.Debloat;
using DesktopOps.Infrastructure.Oem;
using DesktopOps.Infrastructure.Optimization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.ViewModels;

/// <summary>优化项归属的阶段（含未能自动归类的“其他”）。</summary>
public enum OptimizePhase
{
    /// <summary>阶段 1：预装应用清理（探测镜像后的 AppX 主应用）。</summary>
    Appx,

    /// <summary>阶段 2：界面与体验。</summary>
    Ui,

    /// <summary>阶段 3：系统、网络与性能。</summary>
    System,

    /// <summary>阶段 4：安全（含 Defender 停用与流氓软件静默安装免疫）。</summary>
    Security,

    /// <summary>阶段 5：品牌信息注入。</summary>
    Brand,

    /// <summary>未能自动归类的条目。</summary>
    Other
}

/// <summary>预装 AppX 探测状态。</summary>
public enum AppxProbeState
{
    /// <summary>尚未开始。</summary>
    NotStarted,

    /// <summary>探测中（只读挂载与读取）。</summary>
    Probing,

    /// <summary>探测完成。</summary>
    Completed,

    /// <summary>探测失败。</summary>
    Failed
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

    /// <summary>optimize 目录条目（Dism++ / 系统体验优化 / 系统设置优化）。</summary>
    Catalog,

    /// <summary>OEM 品牌注入开关。</summary>
    Oem,

    /// <summary>流氓软件静默安装免疫开关。</summary>
    Immunity
}

/// <summary>第 8 步显示模型：五个阶段卡片 + 可选“其他”分组 + 吸底汇总。</summary>
public sealed partial class Step8SystemOptimizeViewModel : ObservableObject
{
    private const int MaxAppxDisplayNameLength = 48;
    private const string Win7BlockedSummary =
        "当前镜像为 Windows 7：系统优化仅支持 Windows 8.1 及以上，已跳过全部优化设置。";
    private const string NoSelectionSummary = "当前未选择任何优化项，首次登录时不会执行优化。";
    private const string AppxPhaseId = "appx";

    private readonly WizardSession _session;
    private readonly IAppxImageProbe _appxProbe;
    private readonly string _imageSignature;
    private readonly bool _isWin7Blocked;
    private DebloatManifestSet? _set;
    private readonly List<OptimizeCatalog> _catalogs = [];
    private OemBrandManifest? _oemManifest;
    private ImmunityCatalog? _immunityCatalog;
    private OptimizeGpoMap? _gpoMap;
    private IReadOnlyDictionary<string, OptimizeItemOverrideEntry>? _itemOverrides;
    private OptimizeTaxonomyMap? _taxonomy;
    private OptimizeMergeMap? _mergeMap;
    private OptimizeDefaultsMap? _defaults;
    private OptimizeApplicabilityMap? _applicability;
    private OptimizeConflictMap? _conflicts;
    private readonly Dictionary<OptimizePhase, OptimizeTaxonomyPhase> _phaseDefs = [];
    private OptimizeGroupViewModel? _appxGroup;
    private AppxProbeState _probeState = AppxProbeState.NotStarted;
    private CancellationTokenSource? _probeCts;
    private bool _suppressSync;

    /// <summary>创建第 8 步显示模型。</summary>
    /// <param name="session">向导共享状态。</param>
    /// <param name="appxProbe">镜像预装 AppX 探测器。</param>
    public Step8SystemOptimizeViewModel(WizardSession session, IAppxImageProbe appxProbe)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(appxProbe);
        _session = session;
        _appxProbe = appxProbe;
        _imageSignature = BuildImageSignature(session);
        _isWin7Blocked = session.ImageOs?.IsWin7 == true;
        IsReady = false;
        ErrorMessage = string.Empty;
        IsErrorOpen = false;
        SearchText = string.Empty;
        SummaryText = string.Empty;
        CatalogMetaText = string.Empty;
        CatalogSourcesDetail = string.Empty;
        AppxProbeMessage = string.Empty;
        Load();
    }

    /// <summary>分组卡片（五个阶段按顺序，可选“其他”）。</summary>
    public ObservableCollection<OptimizeGroupViewModel> Groups { get; } = [];

    /// <summary>是否正在探测镜像预装应用（探测期间阶段 1 不列出条目）。</summary>
    [ObservableProperty]
    public partial bool IsAppxProbing { get; set; }

    /// <summary>预装应用探测状态提示。</summary>
    [ObservableProperty]
    public partial string AppxProbeMessage { get; set; }

    /// <summary>探测提示条是否显示（探测中、失败或无可移除项时显示）。</summary>
    [ObservableProperty]
    public partial bool IsAppxProbeOpen { get; set; }

    /// <summary>探测提示条级别。</summary>
    [ObservableProperty]
    public partial InfoBarSeverity AppxProbeSeverity { get; set; } = InfoBarSeverity.Informational;

    /// <summary>“重新探测”按钮可见性（探测失败时显示）。</summary>
    [ObservableProperty]
    public partial Visibility AppxRetryVisibility { get; set; } = Visibility.Collapsed;

    /// <summary>当前探测状态（供页面与测试查询）。</summary>
    public AppxProbeState ProbeState => _probeState;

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

    /// <summary>恢复默认：预装应用与基础优化项全选、目录条目不修改、品牌信息注入与流氓软件静默安装免疫重新开启。</summary>
    public void ResetToDefaults()
    {
        if (_isWin7Blocked)
        {
            return;
        }

        _suppressSync = true;
        foreach (var group in Groups)
        {
            group.IsExpanded = group.Phase is OptimizePhase.Appx or OptimizePhase.Brand;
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

                        ApplyDefaultCatalogItem(item, group.Phase == OptimizePhase.Security);
                        break;
                    case OptimizeItemSource.DebloatOptimize:
                        item.IsChecked = IsDefaultDebloatEnabled(item.GroupKey);
                        break;
                    case OptimizeItemSource.Oem:
                    case OptimizeItemSource.Immunity:
                    case OptimizeItemSource.DebloatAppx:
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
        ApplyPreScannedAppx();
        RestoreFromSession();
        _suppressSync = false;
        IsReady = true;
        foreach (var group in Groups)
        {
            group.RefreshState();
        }

        SyncSession();
    }

    private void ApplyPreScannedAppx()
    {
        if (LtscImageDetector.IsLtscIndex(_session.SelectedIndex))
        {
            return;
        }

        var image = _session.AcquiredImage;
        var index = _session.SelectedIndex?.Index ?? 0;
        var snapshot = _session.LastAppxProbe;
        if (image is null || index <= 0 || snapshot is null || !snapshot.Matches(image, index))
        {
            return;
        }

        if (snapshot.Result.Succeeded)
        {
            _probeState = AppxProbeState.Completed;
            ApplyAppxProbeItems(snapshot.Result);
            AppxRetryVisibility = Visibility.Collapsed;
            ApplyCompletedProbeBanner();
        }
        else
        {
            _probeState = AppxProbeState.Failed;
            ApplyFailedProbeBanner(snapshot.Result.ErrorMessage);
        }
    }

    private void ApplyCompletedProbeBanner()
    {
        var removableCount = _appxGroup?.Items.Count ?? 0;
        if (removableCount == 0)
        {
            AppxProbeSeverity = InfoBarSeverity.Warning;
            IsAppxProbeOpen = true;
            AppxProbeMessage = "探测完成：当前镜像中未发现可移除的预装应用（仅含受保护包或框架/资源包）。";
        }
        else
        {
            IsAppxProbeOpen = false;
            AppxProbeMessage = string.Empty;
        }
    }

    private void ApplyFailedProbeBanner(string? errorMessage)
    {
        IsAppxProbing = false;
        AppxProbeSeverity = InfoBarSeverity.Error;
        IsAppxProbeOpen = true;
        AppxRetryVisibility = Visibility.Visible;
        var reason = string.IsNullOrWhiteSpace(errorMessage) ? "未知原因" : errorMessage!.Trim();
        AppxProbeMessage = "预装应用探测失败：" + reason + "。未探测成功前不列出预装应用清理条目；请检查镜像后重试。";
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
            _taxonomy = OptimizeTaxonomyMap.LoadDefault(AppContext.BaseDirectory);
            _mergeMap = OptimizeMergeMap.LoadDefault(AppContext.BaseDirectory);
            _defaults = OptimizeDefaultsMap.LoadDefault(AppContext.BaseDirectory);
            _applicability = OptimizeApplicabilityMap.LoadDefault(AppContext.BaseDirectory);
            _conflicts = OptimizeConflictMap.LoadDefault(AppContext.BaseDirectory);
            _taxonomy.ValidateAgainst(_catalogs);
            _mergeMap.ValidateAgainst(_catalogs);
            _defaults.ValidateAgainst(_catalogs);
            _applicability.ValidateAgainst(_catalogs);
            _conflicts.ValidateAgainst(_catalogs);
        }
        catch (OptimizeCatalogException exception)
        {
            _catalogs.Clear();
            _itemOverrides = null;
            _taxonomy = null;
            _mergeMap = null;
            _defaults = null;
            _applicability = null;
            _conflicts = null;
            ErrorMessage = "系统优化清单、分类映射、雷同合并表、适用性覆盖、冲突登记或组策略映射无效，已禁止继续：" + exception.Message;
            IsErrorOpen = true;
            SummaryText = NoSelectionSummary;
            return false;
        }

        var groupCount = _catalogs.Sum(catalog => catalog.Groups.Count);
        var mergedCount = _mergeMap?.MergedToKeep.Count ?? 0;
        var itemCount = _catalogs.Sum(catalog => catalog.Groups.Sum(group =>
            group.Items.Count(item => _mergeMap is null || !_mergeMap.IsMerged(item.Id))));
        var hidden = _catalogs.Sum(catalog =>
            catalog.AllItems().Count(item => (_mergeMap is null || !_mergeMap.IsMerged(item.Id))
                && !IsItemVisible(catalog.Metadata?.Id, item)));
        var sources = _catalogs
            .Select(catalog => catalog.Metadata?.DisplayName ?? catalog.Metadata?.Id ?? "未命名清单");
        var versionNote = _session.ImageOs is null
            ? " · 目标镜像版本未识别：仅显示通用项，系统专属项已隐藏"
            : string.Empty;
        var hiddenText = hidden > 0 ? $"（已按目标镜像隐藏 {hidden} 项）" : string.Empty;
        var mergedText = mergedCount > 0 ? $" · 已合并雷同项 {mergedCount} 项" : string.Empty;
        CatalogMetaText =
            $"{groupCount} 个分组 · {itemCount} 个条目{mergedText}{hiddenText}{versionNote} · 数据来源：{string.Join("、", sources)}";

        var lines = new List<string>(_catalogs.Count * 3 + 4)
        {
            "预装应用清理：镜像复制到本地并解析索引时自动只读挂载扫描预配 AppX 与清单依赖并缓存（按镜像 SHA256 + 镜像索引）；进入本步骤直接显示结果，无需再次等待挂载。不内置静态应用列表，扫描成功后才会列出条目。"
        };
        foreach (var catalog in _catalogs)
        {
            var name = catalog.Metadata?.DisplayName ?? catalog.Metadata?.Id ?? "未命名清单";
            var items = catalog.Groups.Sum(group => group.Items.Count);
            lines.Add($"{name}：{catalog.Groups.Count} 个分组 / {items} 个条目");
            if (!string.IsNullOrWhiteSpace(catalog.Metadata?.Description))
            {
                lines.Add("  说明：" + catalog.Metadata!.Description!.Trim());
            }

            if (!string.IsNullOrWhiteSpace(catalog.Metadata?.Attribution))
            {
                lines.Add("  署名：" + catalog.Metadata!.Attribution!.Trim());
            }
        }

        lines.Add("基础优化（搜索与联机内容、游戏录制、小组件、遥测与客户体验改进）与 Defender 停用：来自本地 manifests\\debloat\\optimizations.yaml，逐项读回验证。");
        lines.Add("品牌信息注入：manifests\\oem\\oem-brands.yaml，按主板厂商在“关于”页写入 OEM 信息，不含厂商版权素材。");
        lines.Add("流氓软件静默安装免疫：manifests\\immunity\\rogue-immunity.yaml，预建只读隐藏占位项。");
        lines.Add("雷同合并：执行效果相同（或保留项完整覆盖被合并项）的条目只保留一项，优先保留组策略/更完整的实现；被合并项不显示、不执行。");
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
            "rogue-immunity.yaml");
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
            ErrorMessage = "流氓软件静默安装免疫清单无效，已禁止继续：" + exception.Message;
            IsErrorOpen = true;
            SummaryText = NoSelectionSummary;
            return false;
        }
    }

    /// <summary>开始镜像预装 AppX 探测（幂等：同一显示模型只自动探测一次；失败后可调用 RetryAppxProbeAsync 重试）。</summary>
    /// <returns>探测完成的任务。</returns>
    public async Task EnsureAppxProbedAsync()
    {
        if (_isWin7Blocked || !IsReady || _probeState != AppxProbeState.NotStarted)
        {
            return;
        }

        await RunAppxProbeAsync().ConfigureAwait(true);
    }

    /// <summary>重新探测镜像预装 AppX（失败或需要刷新时使用）。</summary>
    /// <returns>探测完成的任务。</returns>
    public Task RetryAppxProbeAsync() => RunAppxProbeAsync();

    private void ApplyLtscAppxSkip()
    {
        _probeCts?.Cancel();
        _probeCts?.Dispose();
        _probeCts = null;
        _probeState = AppxProbeState.Completed;
        IsAppxProbing = false;
        AppxRetryVisibility = Visibility.Collapsed;
        _suppressSync = true;
        _appxGroup?.ClearItems();
        _suppressSync = false;
        AppxProbeSeverity = InfoBarSeverity.Informational;
        IsAppxProbeOpen = true;
        AppxProbeMessage = "当前选择的是 LTSC / LTSB 长期服务版，系统不包含预装 AppX（商店）应用，已跳过预装应用扫描。";
        SyncSession();
        RefreshGroupStates();
    }

    private async Task RunAppxProbeAsync()
    {
        if (_isWin7Blocked || !IsReady)
        {
            return;
        }

        if (LtscImageDetector.IsLtscIndex(_session.SelectedIndex))
        {
            ApplyLtscAppxSkip();
            return;
        }

        _probeCts?.Cancel();
        _probeCts?.Dispose();
        var cts = new CancellationTokenSource();
        _probeCts = cts;
        _probeState = AppxProbeState.Probing;
        IsAppxProbing = true;
        IsAppxProbeOpen = true;
        AppxProbeSeverity = InfoBarSeverity.Informational;
        AppxRetryVisibility = Visibility.Collapsed;
        AppxProbeMessage = "正在读取预装应用扫描结果（直接读取镜像清单，通常数秒）；完成后立即列出条目…";
        _suppressSync = true;
        _appxGroup?.ClearItems();
        _suppressSync = false;
        RefreshGroupStates();

        AppxProbeResult result;
        var image = _session.AcquiredImage;
        var index = _session.SelectedIndex?.Index ?? 0;
        try
        {
            result = image is null || index <= 0
                ? AppxProbeResult.Failed("尚未获取系统镜像或未选择镜像索引，无法探测预装应用")
                : await _appxProbe.ProbeAsync(image.FilePath, index, image.Sha256, cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            result = AppxProbeResult.Failed(exception.Message);
        }

        if (!ReferenceEquals(_probeCts, cts))
        {
            return;
        }

        if (image is not null
            && index > 0
            && _session.AcquiredImage is { } currentImage
            && string.Equals(currentImage.Sha256, image.Sha256, StringComparison.OrdinalIgnoreCase)
            && _session.SelectedIndex?.Index == index)
        {
            _session.LastAppxProbe = new AppxProbeSnapshot(image.Sha256, index, result);
        }

        IsAppxProbing = false;
        if (!result.Succeeded)
        {
            _probeState = AppxProbeState.Failed;
            ApplyFailedProbeBanner(result.ErrorMessage);
            SyncSession();
            RefreshGroupStates();
            return;
        }

        _probeState = AppxProbeState.Completed;
        _suppressSync = true;
        ApplyAppxProbeItems(result);
        RestoreAppxSelection();
        _suppressSync = false;
        AppxRetryVisibility = Visibility.Collapsed;
        ApplyCompletedProbeBanner();

        if (!string.IsNullOrEmpty(SearchText))
        {
            ApplySearch(SearchText);
        }

        SyncSession();
        RefreshGroupStates();
    }

    private void RefreshGroupStates()
    {
        foreach (var group in Groups)
        {
            group.RefreshState();
        }
    }

    private void ApplyAppxProbeItems(AppxProbeResult result)
    {
        if (_appxGroup is null || _set is null)
        {
            return;
        }

        _appxGroup.ClearItems();
        List<string> order = _phaseDefs.TryGetValue(OptimizePhase.Appx, out var phaseDef)
            ? phaseDef.Categories
            : [];
        var known = new Dictionary<string, AppxPackageSelection>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in _set.AppxSelection.Packages)
        {
            if (package.Remove == true && package.Name is not null)
            {
                known[package.Name] = package;
            }
        }

        foreach (var group in result.Packages
            .Where(package => !package.IsDependency && !package.IsFramework && !package.IsResourcePackage)
            .Where(package => !IsAppxProtected(package.Name))
            .GroupBy(package => MapAppxCategory(known, package.Name, order), StringComparer.Ordinal)
            .OrderBy(group => CategoryOrder(order, group.Key)))
        {
            foreach (var package in group)
            {
                var displayName = ResolveAppxDisplayName(package, known);
                var detail = string.Join(
                    "\n",
                    new[]
                    {
                        "程序包：" + package.Name,
                        package.Version is null ? null : "版本：" + package.Version,
                        "依赖：" + (package.Dependencies.Count == 0
                            ? "无"
                            : string.Join("、", package.Dependencies)),
                        "移除方式：卸载当前用户与所有用户的已安装包并移除系统预配；执行时自动带上“目标应用依赖闭包减去保留软件依赖闭包”的差值，保留软件仍需要的依赖不删除。",
                        "保护：protected 名单、框架包、资源包与 NonRemovable 包始终不触碰；未安装且无预配时自动跳过。",
                        "还原：AppX 卸载不可撤销，需要时从 Microsoft Store 重新安装。"
                    }.Where(line => !string.IsNullOrEmpty(line)));
                _appxGroup.AddItem(new OptimizeItemViewModel(
                    "appx:" + package.Name,
                    displayName,
                    group.Key,
                    "来自当前镜像探测的预装主应用；取消勾选即保留。",
                    "移除",
                    1,
                    OptimizeItemSource.DebloatAppx,
                    package.Name,
                    isCombo: false,
                    detail,
                    section: group.Key,
                    impact: "卸载后该应用不可用，新建账户也不再预装；需要时从 Microsoft Store 重新安装。"));
            }
        }
    }

    private static string MapAppxCategory(
        Dictionary<string, AppxPackageSelection> known,
        string packageName,
        List<string> order)
    {
        var raw = known.TryGetValue(packageName, out var manifest) && !string.IsNullOrWhiteSpace(manifest.Group)
            ? manifest.Group!
            : "其他应用";
        var mapped = raw switch
        {
            "Xbox 与游戏" => "娱乐与游戏",
            "系统与工具" => "系统工具",
            _ => raw
        };
        if (order.Contains(mapped, StringComparer.Ordinal))
        {
            return mapped;
        }

        return order.Contains("其他应用", StringComparer.Ordinal)
            ? "其他应用"
            : order.Count > 0 ? order[^1] : "其他应用";
    }

    private static string ResolveAppxDisplayName(
        AppxProbePackage package,
        Dictionary<string, AppxPackageSelection> known)
    {
        if (known.TryGetValue(package.Name, out var manifest) && !string.IsNullOrWhiteSpace(manifest.DisplayName))
        {
            return manifest.DisplayName!.Trim();
        }

        if (!string.IsNullOrWhiteSpace(package.DisplayName)
            && !package.DisplayName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
        {
            var name = package.DisplayName.Trim();
            return name.Length > MaxAppxDisplayNameLength ? name[..MaxAppxDisplayNameLength] : name;
        }

        return package.Name;
    }

    private bool IsAppxProtected(string packageName)
        => _set is not null
            && _set.AppxSelection.Protected.Contains(packageName, StringComparer.OrdinalIgnoreCase);

    private void RestoreAppxSelection()
    {
        if (_appxGroup is null)
        {
            return;
        }

        var selection = _session.Optimization.Selection;
        var resetForCurrentPolicy = selection is null
            || !string.Equals(
                _session.Optimization.AppxPolicyVersion,
                OptimizationState.CurrentAppxPolicyVersion,
                StringComparison.Ordinal);
        foreach (var item in _appxGroup.Items)
        {
            item.IsChecked = resetForCurrentPolicy
                || (selection!.AppxEnabled
                    && selection.AppxPackages.Contains(item.GroupKey!, StringComparer.OrdinalIgnoreCase));
        }
    }

    private void BuildGroups()
    {
        var orderedPhases = new List<OptimizePhase>();
        var phaseOrder = 0;
        foreach (var phase in _taxonomy!.Phases)
        {
            var mapped = MapPhase(phase.Id);
            if (mapped == OptimizePhase.Other)
            {
                continue;
            }

            _phaseDefs[mapped] = phase;
            var isAppx = mapped == OptimizePhase.Appx;
            var isBrand = mapped == OptimizePhase.Brand;
            var isSecurity = mapped == OptimizePhase.Security;
            var group = new OptimizeGroupViewModel(
                mapped,
                $"阶段 {phaseOrder + 1} · {phase.Name}",
                phase.Description ?? string.Empty,
                isSecurity ? OptimizeGroupSeverity.Warning : OptimizeGroupSeverity.Normal,
                isSecurity ? "需重启生效；受篡改保护影响的写入可能被拒绝或还原，脚本会如实回报。" : string.Empty,
                isExpanded: isAppx || isBrand,
                useToggleTemplate: isBrand,
                groupByCategory: !isBrand);
            group.SelectionChanged = OnGroupSelectionChanged;
            Groups.Add(group);
            orderedPhases.Add(mapped);
            phaseOrder++;
            if (isAppx)
            {
                _appxGroup = group;
            }
        }

        var groupForPhase = Groups.ToDictionary(group => group.Phase);
        var otherGroup = new OptimizeGroupViewModel(
            OptimizePhase.Other,
            "其他（未能自动归类的优化项）",
            "以下条目未能按分类映射归入阶段，默认折叠；请展开核对后再决定是否保留。",
            OptimizeGroupSeverity.Normal,
            string.Empty,
            isExpanded: false,
            useToggleTemplate: false);
        otherGroup.SelectionChanged = OnGroupSelectionChanged;

        OptimizeGroupViewModel ResolveTarget(string? phaseId)
        {
            var mapped = MapPhase(phaseId);
            return mapped != OptimizePhase.Other && groupForPhase.TryGetValue(mapped, out var target)
                ? target
                : otherGroup;
        }

        var pending = new List<(OptimizeGroupViewModel Group, string Category, int Sequence, OptimizeItemViewModel Vm)>();
        var sequence = 0;

        foreach (var groupName in DebloatCatalog.OptimizeGroups(_set!))
        {
            var rule = _taxonomy.ResolveBuiltin("debloat-optimize:" + groupName);
            var category = rule?.Category ?? "其他系统设置";
            var target = ResolveTarget(rule?.Phase);
            pending.Add((target, category, sequence++, BuildDebloatOptimizeItem(_set!, groupName, category)));
        }

        foreach (var groupKey in DebloatCatalog.DefenderGroups)
        {
            var rule = _taxonomy.ResolveBuiltin("defender:" + groupKey);
            var category = rule?.Category ?? "Defender 与病毒防护";
            var target = ResolveTarget(rule?.Phase);
            pending.Add((target, category, sequence++, BuildDefenderItem(_set!, groupKey, category)));
        }

        if (_oemManifest is not null)
        {
            var rule = _taxonomy.ResolveBuiltin("oem");
            var category = rule?.Category ?? "OEM 品牌信息";
            var target = ResolveTarget(rule?.Phase ?? "brand");
            pending.Add((target, category, sequence++, BuildOemItem(_oemManifest, category)));
        }

        if (_immunityCatalog is not null)
        {
            var rule = _taxonomy.ResolveBuiltin("immunity");
            var category = rule?.Category ?? "流氓软件免疫";
            var target = ResolveTarget(rule?.Phase);
            pending.Add((target, category, sequence++, BuildImmunityItem(_immunityCatalog, category)));
        }

        foreach (var catalog in _catalogs)
        {
            var catalogId = catalog.Metadata?.Id;
            foreach (var catalogGroup in catalog.Groups)
            {
                foreach (var item in catalogGroup.Items)
                {
                    if (item.Id is not null && _mergeMap?.IsMerged(item.Id) == true)
                    {
                        continue;
                    }

                    if (!IsItemVisible(catalogId, item))
                    {
                        continue;
                    }

                    var itemRule = _taxonomy.ResolveItem(item.Id);
                    var groupRule = _taxonomy.ResolveGroup(catalogId, catalogGroup.Id);
                    var category = itemRule?.Category ?? groupRule?.Category ?? "其他系统设置";
                    var target = ResolveTarget(itemRule?.Phase ?? groupRule?.Phase);
                    pending.Add((
                        target,
                        category,
                        sequence++,
                        BuildCatalogItem(item, category, _gpoMap, _itemOverrides)));
                }
            }
        }

        foreach (var phase in orderedPhases)
        {
            var group = groupForPhase[phase];
            List<string> categoryOrder = _phaseDefs.TryGetValue(phase, out var def) ? def.Categories : [];
            foreach (var entry in pending
                .Where(entry => ReferenceEquals(entry.Group, group))
                .OrderBy(entry => CategoryOrder(categoryOrder, entry.Category))
                .ThenBy(entry => entry.Sequence))
            {
                group.AddItem(entry.Vm);
            }
        }

        var otherItems = pending.Where(entry => ReferenceEquals(entry.Group, otherGroup)).ToList();
        if (otherItems.Count > 0)
        {
            foreach (var entry in otherItems)
            {
                otherGroup.AddItem(entry.Vm);
            }

            Groups.Add(otherGroup);
        }
    }

    private bool IsItemVisible(string? catalogId, OptimizeItem item)
    {
        var condition = _applicability?.EffectiveCondition(catalogId, item) ?? item.Condition;
        return OptimizeConditionEvaluator.IsVisible(condition, _session.ImageOs);
    }

    private static OptimizePhase MapPhase(string? phaseId) => phaseId switch
    {
        "appx" => OptimizePhase.Appx,
        "ui" => OptimizePhase.Ui,
        "system" => OptimizePhase.System,
        "security" => OptimizePhase.Security,
        "brand" => OptimizePhase.Brand,
        _ => OptimizePhase.Other
    };

    private static int CategoryOrder(List<string> order, string category)
    {
        for (var index = 0; index < order.Count; index++)
        {
            if (string.Equals(order[index], category, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return int.MaxValue;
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
        if (selection is null && _session.Optimization.DebloatConfigured)
        {
            selection = OptimizationDefaultSelectionResolver.EmptyDebloatSelection;
        }

        var catalogSelection = _session.Optimization.CatalogSelection;
        if (catalogSelection is null && _session.Optimization.CatalogConfigured)
        {
            catalogSelection = new OptimizeCatalogSelection();
        }

        if (catalogSelection is not null && _mergeMap is not null)
        {
            catalogSelection = _mergeMap.Normalize(catalogSelection);
            _session.Optimization.CatalogSelection = catalogSelection;
        }

        var resetAppxForPolicy = selection is not null
            && !string.Equals(
                _session.Optimization.AppxPolicyVersion,
                OptimizationState.CurrentAppxPolicyVersion,
                StringComparison.Ordinal);

        foreach (var group in Groups)
        {
            foreach (var item in group.Items)
            {
                switch (item.Source)
                {
                    case OptimizeItemSource.DebloatAppx:
                        item.IsChecked = selection is null
                            || resetAppxForPolicy
                            || (selection.AppxEnabled
                                && selection.AppxPackages.Contains(item.GroupKey!, StringComparer.OrdinalIgnoreCase));
                        break;
                    case OptimizeItemSource.DebloatOptimize:
                        item.IsChecked = selection is null
                            ? IsDefaultDebloatEnabled(item.GroupKey)
                            : selection.OptimizeEnabled
                                && selection.OptimizeGroups.Contains(item.GroupKey!, StringComparer.OrdinalIgnoreCase);
                        break;
                    case OptimizeItemSource.DebloatDefender:
                        item.IsChecked = selection is null
                            || (selection.DefenderEnabled
                                && selection.DefenderGroups.Contains(item.GroupKey!, StringComparer.OrdinalIgnoreCase));
                        break;
                    case OptimizeItemSource.Catalog:
                        if (catalogSelection is null)
                        {
                            ApplyDefaultCatalogItem(item, group.Phase == OptimizePhase.Security);
                        }
                        else
                        {
                            RestoreCatalogItem(item, catalogSelection);
                        }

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

    private bool IsDefaultDebloatEnabled(string? groupKey)
        => OptimizationDefaultSelectionResolver.IsDefaultDebloatGroupEnabled(_defaults, groupKey);

    private void ApplyDefaultCatalogItem(OptimizeItemViewModel item, bool securityPhase)
    {
        if (item.IsCombo)
        {
            var optionId = OptimizationDefaultSelectionResolver.ResolveDefaultComboOptionId(
                _defaults,
                item.Id,
                securityPhase,
                item.Options.Select(option => option.OptionId).ToList());
            if (optionId is not null
                && item.Options.FirstOrDefault(option =>
                    string.Equals(option.OptionId, optionId, StringComparison.Ordinal)) is { } match)
            {
                item.SelectedOption = match;
            }

            return;
        }

        item.IsChecked = OptimizationDefaultSelectionResolver.IsDefaultCatalogCheckboxEnabled(
            _defaults,
            item.Id,
            securityPhase);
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
        var previous = _session.Optimization.Selection;
        DebloatSelection? selection;
        if (_probeState == AppxProbeState.Completed)
        {
            selection = new DebloatSelection(
                appxItems.Any(item => item.IsChecked),
                SelectedGroupKeys(appxItems),
                optimizeItems.Any(item => item.IsChecked),
                SelectedGroupKeys(optimizeItems),
                defenderItems.Any(item => item.IsChecked),
                SelectedGroupKeys(defenderItems));
        }
        else if (_probeState == AppxProbeState.Failed)
        {
            selection = new DebloatSelection(
                false,
                [],
                optimizeItems.Any(item => item.IsChecked),
                SelectedGroupKeys(optimizeItems),
                defenderItems.Any(item => item.IsChecked),
                SelectedGroupKeys(defenderItems));
        }
        else
        {
            selection = previous is null
                ? null
                : new DebloatSelection(
                    previous.AppxEnabled,
                    previous.AppxPackages,
                    optimizeItems.Any(item => item.IsChecked),
                    SelectedGroupKeys(optimizeItems),
                    defenderItems.Any(item => item.IsChecked),
                    SelectedGroupKeys(defenderItems));
        }

        if (selection is not null)
        {
            _session.Optimization.Selection = selection;
            _session.Optimization.DebloatConfigured = true;
            if (_probeState == AppxProbeState.Completed)
            {
                _session.Optimization.AppxPolicyVersion = OptimizationState.CurrentAppxPolicyVersion;
            }
        }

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

        // 保留空选择（不以 null 表示“全不选”），避免与“尚未配置、应取默认值”混淆。
        _session.Optimization.CatalogSelection = catalogSelection;
        _session.Optimization.CatalogConfigured = true;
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

        // 探测完成前（探测中/失败）AppX 条目尚未列出或不可用，汇总不统计任何 AppX 移除数。
        var summarySelection = selection is not null && _probeState == AppxProbeState.Completed
            ? selection
            : new DebloatSelection(
                false,
                [],
                optimizeItems.Any(item => item.IsChecked),
                SelectedGroupKeys(optimizeItems),
                defenderItems.Any(item => item.IsChecked),
                SelectedGroupKeys(defenderItems));
        UpdateSummary(summarySelection, catalogSelection);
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
            : $"首次登录时执行：已选 {selectedItems} 项｜AppX 移除 {appx} 项｜注册表 {registry} 项"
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

    private static OptimizeItemViewModel BuildDebloatOptimizeItem(
        DebloatManifestSet set,
        string groupName,
        string category)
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

        return new OptimizeItemViewModel(
            "optimize:" + groupName,
            "关闭" + groupName,
            category,
            $"注册表 {registryItems.Count} 项、计划任务 {taskItems.Count} 个；逐项读回验证后执行。",
            badge,
            registryItems.Count + taskItems.Count,
            OptimizeItemSource.DebloatOptimize,
            groupName,
            isCombo: false,
            string.Join("\n", detailLines),
            section: category,
            impact: DebloatGroupImpact(groupName));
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

    private static OptimizeItemViewModel BuildDefenderItem(
        DebloatManifestSet set,
        string groupKey,
        string category)
    {
        var defender = set.Optimizations.DefenderPolicy;
        if (string.Equals(groupKey, DebloatCatalog.DefenderPoliciesGroup, StringComparison.Ordinal))
        {
            return new OptimizeItemViewModel(
                "defender:" + DebloatCatalog.DefenderPoliciesGroup,
                "关闭 Defender 防护策略",
                category,
                "写入禁用 Defender 的策略注册表值；需要重启生效。",
                $"策略 {defender?.Policies.Count ?? 0} 项",
                defender?.Policies.Count ?? 0,
                OptimizeItemSource.DebloatDefender,
                DebloatCatalog.DefenderPoliciesGroup,
                isCombo: false,
                BuildPolicyDetail(
                    defender?.Policies ?? [],
                    $"策略 {defender?.Policies.Count ?? 0} 项"),
                section: category,
                impact: "Defender 防病毒与实时保护被策略停用；系统将处于无实时防护状态，改回策略可恢复（需重启）。");
        }

        if (string.Equals(groupKey, DebloatCatalog.DefenderServicesGroup, StringComparison.Ordinal))
        {
            return new OptimizeItemViewModel(
                "defender:" + DebloatCatalog.DefenderServicesGroup,
                "禁用 Defender 服务",
                category,
                "将相关服务启动类型改为禁用；需要重启生效。",
                $"服务 {defender?.Services.Count ?? 0} 个",
                defender?.Services.Count ?? 0,
                OptimizeItemSource.DebloatDefender,
                DebloatCatalog.DefenderServicesGroup,
                isCombo: false,
                BuildServiceDetail(defender?.Services ?? []),
                section: category,
                impact: "Defender 相关后台服务不再自动启动；实时防护随之停止，需重启生效、手动恢复启动类型。");
        }

        var tamper = defender?.TamperProtection;
        return new OptimizeItemViewModel(
            "defender:" + DebloatCatalog.DefenderTamperGroup,
            "关闭篡改保护",
            category,
            tamper?.Note ?? "尝试写入篡改保护相关注册表；受保护时脚本如实回报退出码。",
            tamper is null ? "未配置" : "策略 1 项",
            tamper is null ? 0 : 1,
            OptimizeItemSource.DebloatDefender,
            DebloatCatalog.DefenderTamperGroup,
            isCombo: false,
            tamper is null ? string.Empty : $"reg {tamper.Hive}\\{tamper.Key}\\{tamper.Name} = {tamper.Value}",
            section: category,
            impact: "Defender 的自我保护被关闭，后续停用策略更易写入；防护本身尚未改变，需配合其余两项，重启后生效。");
    }

    private static OptimizeItemViewModel BuildOemItem(OemBrandManifest manifest, string category)
        => new(
            "oem:oeminformation",
            "电脑品牌厂商自动注入（OEMInformation）",
            category,
            "首次登录时识别主板厂商，自动写入品牌信息（OEMInformation）；可放入自备品牌位图 assets\\oem\\<品牌>\\logo.bmp。",
            $"品牌 {manifest.Brands.Count} 个",
            manifest.Brands.Count,
            OptimizeItemSource.Oem,
            groupKey: null,
            isCombo: false,
            "匹配厂商：" + string.Join(" · ", manifest.Brands.Take(24).Select(brand => brand.Manufacturer))
                + (manifest.Brands.Count > 24 ? $" · …另 {manifest.Brands.Count - 24} 个品牌" : string.Empty),
            section: category,
            impact: "仅在“关于”页写入 OEM 品牌与支持信息；不改任何系统文件，取消勾选即不写入。");

    private static OptimizeItemViewModel BuildImmunityItem(ImmunityCatalog catalog, string category)
        => new(
            "immunity:placeholder",
            "流氓软件静默安装免疫（占位阻断）",
            category,
            "在常见捆绑推广/静默安装软件的默认目录预建只读隐藏占位项阻断落地；不删除任何现有文件。",
            $"路径 {catalog.PathCount} 个",
            catalog.PathCount,
            OptimizeItemSource.Immunity,
            groupKey: null,
            isCombo: false,
            string.Join("\n", catalog.Entries.Take(8).Select(entry => "占位族：" + entry.Name))
                + (catalog.Entries.Count > 8 ? $"\n…另 {catalog.Entries.Count - 8} 个占位族" : string.Empty),
            section: category,
            impact: "预建只读占位路径干扰捆绑推广落地；不删除现有文件，逐项删除占位即可还原。");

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

    private static OptimizeItemViewModel BuildCatalogItem(
        OptimizeItem item,
        string category,
        OptimizeGpoMap? gpoMap,
        IReadOnlyDictionary<string, OptimizeItemOverrideEntry>? itemOverrides)
    {
        var displayName = CleanDisplayName(item.Name ?? item.Id ?? "未命名条目");
        var impact = string.Empty;
        if (item.Id is not null
            && itemOverrides is not null
            && itemOverrides.TryGetValue(item.Id, out var itemOverride))
        {
            if (!string.IsNullOrWhiteSpace(itemOverride.DisplayName))
            {
                displayName = CleanDisplayName(itemOverride.DisplayName!);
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
            section: category,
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
                    CleanDisplayName(option.Name ?? option.Id ?? "未命名选项"),
                    BuildOperationsDetail(option.Operations, gpoMap)));
            }

            vm.SelectedOption = vm.Options[0];
        }

        return vm;
    }

    /// <summary>去掉条目名称末尾的作者署名（“（by xxx）”），只保留动作式名称。</summary>
    /// <param name="value">原始名称。</param>
    /// <returns>清理后的名称。</returns>
    public static string CleanDisplayName(string value)
    {
        var original = value.Trim();
        var result = original;
        while (true)
        {
            var match = ByAuthorSuffixRegex().Match(result);
            if (!match.Success)
            {
                break;
            }

            result = result[..match.Index].TrimEnd();
        }

        return result.Length == 0 ? original : result;
    }

    [GeneratedRegex(@"\s*[（(]\s*by\s+[^）)]*[）)]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ByAuthorSuffixRegex();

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
        "assetWrite" => $"[资产] 写入 {operation.Path}（{operation.Asset}）",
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
            "regWrite" when operation.Name == "EnableLUA" && operation.Data == "0" =>
                "还原：reg add \"HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Policies\\System\" /v EnableLUA /t REG_DWORD /d 1 /f（需重启恢复 UAC 开启）。",
            "regDelete" when operation.Name == "IsShortcut" =>
                "还原：reg add \"HKLM\\SOFTWARE\\Classes\\lnkfile\" /v IsShortcut /t REG_SZ /d \"\" /f（重启或刷新图标缓存后恢复默认小箭头）。",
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
            "assetWrite" => $"还原：删除 {operation.Path}（若没有其他优化项引用）。",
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

    /// <summary>清空分组内的全部条目与分类小节（重新探测或重建条目时使用）。</summary>
    public void ClearItems()
    {
        foreach (var item in Items)
        {
            item.SelectionChanged = null;
        }

        _bulkUpdating = true;
        Items.Clear();
        VisibleItems.Clear();
        Sections.Clear();
        _bulkUpdating = false;
        RefreshState();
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

#pragma warning disable CA1822 // XAML 绑定要求实例成员
    /// <summary>说明可见性（统一简化显示：不展开技术细节）。</summary>
    public Visibility DetailVisibility => Visibility.Collapsed;

    /// <summary>来源分组可见性（统一简化显示：不显示）。</summary>
    public Visibility CategoryVisibility => Visibility.Collapsed;
#pragma warning restore CA1822

    /// <summary>简化解析可见性。</summary>
    public Visibility BeginnerImpactVisibility
        => Impact.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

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
