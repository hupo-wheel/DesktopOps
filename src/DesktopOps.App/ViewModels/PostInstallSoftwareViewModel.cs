using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Core.Software;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Software;

namespace DesktopOps.App.ViewModels;

/// <summary>重装后软件步骤中的单个软件条目。</summary>
public sealed partial class PostInstallSoftwareItemViewModel : ObservableObject
{
    private readonly Action<PostInstallSoftwareItemViewModel, bool> _onToggled;
    private bool _suppress;

    /// <summary>创建条目视图模型。</summary>
    /// <param name="model">软件目录条目。</param>
    /// <param name="onToggled">用户切换勾选状态时的回调。</param>
    public PostInstallSoftwareItemViewModel(
        SoftwareCatalogItem model,
        Action<PostInstallSoftwareItemViewModel, bool> onToggled)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(onToggled);
        Model = model;
        _onToggled = onToggled;
        Selectable = PostInstallSoftwareViewModel.IsAutoInstallable(model);
    }

    /// <summary>软件目录原始条目。</summary>
    public SoftwareCatalogItem Model { get; }

    /// <summary>软件标识。</summary>
    public string Id => Model.Id;

    /// <summary>显示名。</summary>
    public string Name => Model.Name;

    /// <summary>阶段显示名。</summary>
    public string PhaseName => string.IsNullOrWhiteSpace(Model.PhaseName)
        ? SoftwarePhases.GetDefaultName(Model.Phase)
        : Model.PhaseName;

    /// <summary>安装方式/来源说明行。</summary>
    public string SourceLine => Model.Source;

    /// <summary>是否可随部署自动执行（否则仅展示、不可勾选）。</summary>
    public bool Selectable { get; }

    /// <summary>非自动条目的提示标签；可自动执行时为空串。</summary>
    public string UnavailableText => Selectable ? string.Empty : PostInstallSoftwareViewModel.NonAutoInstallReason;

    /// <summary>是否已勾选（仅可自动执行条目会为 true）。</summary>
    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    /// <summary>复选框是否可交互：不可自动执行的条目禁用；自动随带的依赖项禁用（需取消触发项）。</summary>
    [ObservableProperty]
    public partial bool CanToggle { get; set; }

    /// <summary>不触发回调地设置勾选状态。</summary>
    /// <param name="value">勾选状态。</param>
    public void SetCheckedSilently(bool value)
    {
        if (IsChecked == value)
        {
            return;
        }

        _suppress = true;
        try
        {
            IsChecked = value;
        }
        finally
        {
            _suppress = false;
        }
    }

    partial void OnIsCheckedChanged(bool value)
    {
        if (!_suppress)
        {
            _onToggled(this, value);
        }
    }
}

/// <summary>重装后软件按安装阶段分组。</summary>
public sealed class PostInstallSoftwareGroupViewModel
{
    /// <summary>创建分组。</summary>
    /// <param name="phase">阶段序号。</param>
    /// <param name="phaseName">阶段显示名。</param>
    public PostInstallSoftwareGroupViewModel(int phase, string phaseName)
    {
        Phase = phase;
        PhaseName = phaseName;
    }

    /// <summary>阶段序号。</summary>
    public int Phase { get; }

    /// <summary>阶段显示名。</summary>
    public string PhaseName { get; }

    /// <summary>分组内条目。</summary>
    public ObservableCollection<PostInstallSoftwareItemViewModel> Items { get; } = [];
}

/// <summary>
/// 专家向导第 5 步「重装后软件」：选择部署完成后在新系统首次登录时自动打开的软件安装清单。
/// 只有可自动下载并静默安装的条目可选；手工下载/导入类条目仅展示并标注原因。
/// </summary>
public sealed partial class PostInstallSoftwareViewModel : ObservableObject
{
    /// <summary>不可自动执行条目的统一提示。</summary>
    public const string NonAutoInstallReason = "需手动安装，不随部署自动执行";

    private static readonly string[] NonAutoDownloadKinds = ["manual", "local"];

    private static readonly string[] NonAutoInstallKinds =
        ["manual", "manualImport", "manualDownload", "interactive", "local"];

    private static readonly Lazy<Task<Dictionary<string, string>>> CatalogNames = new(LoadCatalogNamesAsync);

    private readonly WizardSession _session;
    private readonly DeploymentDraftStore _drafts;
    private readonly ISoftwareCatalogProvider _catalog;
    private readonly HashSet<string> _explicit = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PostInstallSoftwareItemViewModel> _byId = new(StringComparer.Ordinal);
    private readonly List<PostInstallSoftwareItemViewModel> _all = [];
    private bool _loaded;
    private bool _handlingToggle;
    private bool _isCatalogAvailable = true;
    private string _catalogError = string.Empty;

    /// <summary>创建视图模型。</summary>
    /// <param name="session">向导共享状态。</param>
    /// <param name="drafts">部署草稿存储。</param>
    /// <param name="catalog">软件目录提供程序。</param>
    public PostInstallSoftwareViewModel(
        WizardSession session,
        DeploymentDraftStore drafts,
        ISoftwareCatalogProvider catalog)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(catalog);
        _session = session;
        _drafts = drafts;
        _catalog = catalog;
    }

    /// <summary>按阶段分组的软件条目。</summary>
    public ObservableCollection<PostInstallSoftwareGroupViewModel> Groups { get; } = [];

    /// <summary>底部汇总文案。</summary>
    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    /// <summary>目录加载状态文案。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStatusOpen))]
    public partial string StatusText { get; set; } = string.Empty;

    /// <summary>是否正在加载目录。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyPropertyChangedFor(nameof(CanOperate))]
    public partial bool IsBusy { get; set; }

    /// <summary>非忙碌状态（用于禁用“下一步”）。</summary>
    public bool IsNotBusy => !IsBusy;

    /// <summary>软件目录是否可用；不可用时不允许继续或执行软件选择。</summary>
    public bool IsCatalogAvailable
    {
        get => _isCatalogAvailable;
        private set
        {
            if (SetProperty(ref _isCatalogAvailable, value))
            {
                OnPropertyChanged(nameof(CanOperate));
            }
        }
    }

    /// <summary>目录不可用时的错误说明。</summary>
    public string CatalogError
    {
        get => _catalogError;
        private set => SetProperty(ref _catalogError, value);
    }

    /// <summary>是否允许继续向导/保存选择（目录可用且不忙）。</summary>
    public bool CanOperate => !IsBusy && IsCatalogAvailable;

    /// <summary>状态栏是否可见。</summary>
    public bool IsStatusOpen => StatusText.Length > 0;

    /// <summary>判断软件条目是否可随部署自动执行（不依赖手工下载、本地安装包或人工交互）。</summary>
    /// <param name="item">软件目录条目。</param>
    /// <returns>可自动执行时返回 true。</returns>
    public static bool IsAutoInstallable(SoftwareCatalogItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var downloadKind = item.DownloadKind?.Trim() ?? string.Empty;
        if (downloadKind.Length == 0
            || NonAutoDownloadKinds.Any(kind => string.Equals(kind, downloadKind, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var installKind = item.InstallKind?.Trim() ?? string.Empty;
        if (installKind.Length == 0)
        {
            return false;
        }

        return !NonAutoInstallKinds.Any(kind => string.Equals(kind, installKind, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 解析当前生效的软件选择：会话已有显式选择时保留原值（空列表表示明确不选）；
    /// 会话未配置（null）时取目录中可自动执行的默认勾选条目。
    /// </summary>
    /// <param name="session">向导共享状态。</param>
    /// <param name="catalog">软件目录提供程序。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>生效的软件标识列表（按目录顺序或已保存顺序）。</returns>
    public static async Task<IReadOnlyList<string>> ResolveEffectiveSelectionAsync(
        WizardSession session,
        ISoftwareCatalogProvider catalog,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(catalog);
        if (session.SoftwareSelection is { } saved)
        {
            return NormalizeIds(saved);
        }

        SoftwareCatalogResult result;
        try
        {
            result = await catalog.GetCatalogAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return [];
        }

        if (!result.Available)
        {
            return [];
        }

        return result.Items
            .Where(item => item.DefaultSelected && IsAutoInstallable(item))
            .Select(item => item.Id)
            .ToList();
    }

    /// <summary>把软件标识解析为显示名（清单不可用时回退为标识本身）。</summary>
    /// <param name="ids">软件标识列表。</param>
    /// <returns>与输入顺序一致的显示名列表。</returns>
    public static async Task<IReadOnlyList<string>> ResolveDisplayNamesAsync(
        IReadOnlyList<string> ids,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var names = await CatalogNames.Value.ConfigureAwait(false);
        return ids
            .Select(id => names.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name) ? name : id)
            .ToList();
    }

    /// <summary>加载软件目录并恢复勾选状态（首次访问会话为 null 时使用目录默认勾选）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (_loaded)
        {
            return;
        }

        IsBusy = true;
        try
        {
            SoftwareCatalogResult result;
            try
            {
                result = await _catalog.GetCatalogAsync(cancellationToken).ConfigureAwait(true);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                result = new SoftwareCatalogResult(false, "软件目录加载失败：" + exception.Message, []);
            }

            StatusText = result.Message ?? string.Empty;
            IsCatalogAvailable = result.Available;
            CatalogError = result.Available
                ? string.Empty
                : (string.IsNullOrWhiteSpace(result.Message) ? "软件目录不可用。" : result.Message);
            _all.Clear();
            _byId.Clear();
            Groups.Clear();
            _explicit.Clear();
            if (!result.Available)
            {
                SummaryText = string.Empty;
                StatusText = CatalogError;
                return;
            }

            foreach (var model in result.Items)
            {
                var item = new PostInstallSoftwareItemViewModel(model, OnItemToggled);
                _all.Add(item);
                _byId[item.Id] = item;
            }

            SeedExplicitSelection();
            foreach (var phaseGroup in _all.GroupBy(item => item.Model.Phase).OrderBy(group => group.Key))
            {
                var group = new PostInstallSoftwareGroupViewModel(phaseGroup.Key, phaseGroup.First().PhaseName);
                foreach (var item in phaseGroup)
                {
                    group.Items.Add(item);
                }

                Groups.Add(group);
            }

            _loaded = true;
            ApplySelection();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 保存当前生效选择到向导会话与部署草稿，并返回选中的软件标识（仅可自动执行条目，按目录顺序）。
    /// 目录尚未加载完成时不做任何改动，返回会话中的现有值。
    /// </summary>
    /// <returns>选中的软件标识。</returns>
    public IReadOnlyList<string> SaveSelection()
    {
        if (!_loaded)
        {
            return _session.SoftwareSelection ?? [];
        }

        var effective = ApplySelection();
        _session.SoftwareSelection = effective;
        PersistDraft();
        return effective;
    }

    private static List<string> NormalizeIds(IEnumerable<string> ids)
        => ids
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private void SeedExplicitSelection()
    {
        var saved = _session.SoftwareSelection;
        if (saved is null)
        {
            foreach (var item in _all.Where(item => item.Selectable && item.Model.DefaultSelected))
            {
                _explicit.Add(item.Id);
            }

            return;
        }

        var savedSet = NormalizeIds(saved).ToHashSet(StringComparer.Ordinal);
        foreach (var item in _all.Where(item => item.Selectable && savedSet.Contains(item.Id)))
        {
            // 互斥组只保留目录顺序中的第一项，保证历史脏数据也能得到确定结果。
            var group = item.Model.SelectionGroup;
            if (!string.IsNullOrWhiteSpace(group) && HasExplicitInGroup(group, item))
            {
                continue;
            }

            _explicit.Add(item.Id);
        }
    }

    private bool HasExplicitInGroup(string group, PostInstallSoftwareItemViewModel except)
        => _explicit.Any(id => id != except.Id
            && _byId.TryGetValue(id, out var other)
            && string.Equals(other.Model.SelectionGroup, group, StringComparison.Ordinal));

    private void OnItemToggled(PostInstallSoftwareItemViewModel item, bool selected)
    {
        if (_handlingToggle)
        {
            return;
        }

        _handlingToggle = true;
        try
        {
            if (!item.Selectable)
            {
                ApplySelection();
                return;
            }

            if (selected)
            {
                _explicit.Add(item.Id);
                var group = item.Model.SelectionGroup;
                if (!string.IsNullOrWhiteSpace(group))
                {
                    foreach (var other in _all.Where(other => other.Id != item.Id
                        && string.Equals(other.Model.SelectionGroup, group, StringComparison.Ordinal)))
                    {
                        _explicit.Remove(other.Id);
                    }
                }
            }
            else
            {
                _explicit.Remove(item.Id);
            }

            var effective = ApplySelection();
            _session.SoftwareSelection = effective;
            PersistDraft();
        }
        finally
        {
            _handlingToggle = false;
        }
    }

    /// <summary>按显式选择计算闭包（依赖 + AutoSelectWith）并刷新全部条目的勾选/可交互状态。</summary>
    private List<string> ApplySelection()
    {
        var effective = ComputeEffectiveIds();
        var effectiveSet = effective.ToHashSet(StringComparer.Ordinal);
        foreach (var item in _all)
        {
            var isChecked = item.Selectable && effectiveSet.Contains(item.Id);
            item.SetCheckedSilently(isChecked);

            // 未勾选的可自动执行条目可勾选；已勾选的条目只有用户显式选择过才可取消，
            // 自动随带的依赖项保持禁用（取消触发项后会自动取消）。
            item.CanToggle = item.Selectable && (isChecked ? _explicit.Contains(item.Id) : true);
        }

        RefreshSummary(effective.Count);
        return effective;
    }

    private List<string> ComputeEffectiveIds()
    {
        var effective = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in _explicit)
        {
            if (_byId.TryGetValue(id, out var item) && item.Selectable)
            {
                effective.Add(id);
            }
        }

        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var item in _all)
            {
                if (!item.Selectable || effective.Contains(item.Id))
                {
                    continue;
                }

                var triggered = item.Model.AutoSelectWith.Any(trigger => effective.Contains(trigger));
                var required = _all.Any(selected => selected.Selectable
                    && effective.Contains(selected.Id)
                    && selected.Model.DependsOn.Contains(item.Id, StringComparer.Ordinal));
                if (triggered || required)
                {
                    effective.Add(item.Id);
                    changed = true;
                }
            }
        }

        // 按目录顺序输出，保证快照与持久化结果确定。
        return _all.Where(item => item.Selectable && effective.Contains(item.Id)).Select(item => item.Id).ToList();
    }

    private void RefreshSummary(int selectedCount)
    {
        var total = _all.Count;
        var manual = _all.Count(item => !item.Selectable);
        SummaryText = $"已选择 {selectedCount} 项，共 {total} 项；其中 {manual} 项需手动安装不会自动执行";
    }

    private void PersistDraft()
    {
        try
        {
            var baseline = _drafts.TryLoad(DeploymentDraft.DefaultJobId, out _)
                ?? DeploymentDraft.CreateDefault();
            var draft = WizardDraftBinder.Capture(_session, baseline);
            _drafts.Save(draft);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 草稿写入失败不阻断向导操作（会话内选择仍然有效）。
        }
    }

    private static async Task<Dictionary<string, string>> LoadCatalogNamesAsync()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "manifests", "software", "catalog.yaml");
            if (!File.Exists(path))
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }

            var result = await new ManifestSoftwareCatalogProvider(path).GetCatalogAsync().ConfigureAwait(false);
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in result.Items)
            {
                if (!string.IsNullOrWhiteSpace(item.Id))
                {
                    names[item.Id] = item.Name;
                }
            }

            return names;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }
}
