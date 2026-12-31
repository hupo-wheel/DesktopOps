using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Core.Software;
using Microsoft.UI.Xaml;

namespace DesktopOps.App.ViewModels;

/// <summary>软件条目执行状态（先自动下载，再由用户点击安装）。</summary>
public enum SoftwareItemActionState
{
    Idle,
    Downloaded,
    Installed,
    Manual,
    Failed
}

/// <summary>软件条目交互状态。</summary>
public sealed partial class SoftwareItemViewModel : ObservableObject
{
    private readonly Action<SoftwareItemViewModel, bool> _onSelectionChanged;
    private readonly StringResources _strings;
    private bool _suppress;

    public SoftwareItemViewModel(
        SoftwareCatalogItem model,
        StringResources strings,
        Action<SoftwareItemViewModel, bool> onSelectionChanged)
    {
        Model = model;
        _strings = strings;
        _onSelectionChanged = onSelectionChanged;
        IsSelected = model.DefaultSelected;
    }

    public SoftwareCatalogItem Model { get; }

    public string Id => Model.Id;

    public string Name => Model.Name;

    public string Publisher => Model.Publisher;

    public string Version => Model.Version;

    public string Category => Model.Category;

    public string Group => Model.Group;

    public string PhaseName => Model.PhaseName;

    public string Description => Model.Description;

    public string Source => Model.Source;

    public string CategoryTag => _strings.Format("Software.TagCategoryFormat", Category);

    public string GroupTag => _strings.Format("Software.TagGroupFormat", Group);

    public string PhaseTag => _strings.Format("Software.TagPhaseFormat", PhaseName);

    public string SourceLine => _strings.Format("Software.SourceFormat", Source);

    public string PublisherLine => $"{Publisher} · {Version}";

    public bool IsDeveloperTool => Model.IsDeveloperTool;

    public string? SelectionGroup => Model.SelectionGroup;

    public IReadOnlyList<string> DependsOn => Model.DependsOn;

    public IReadOnlyList<string> AutoSelectWith => Model.AutoSelectWith;

    public bool ManualDownload => Model.ManualDownload;

    public bool ManualImport => string.Equals(Model.InstallKind, "manualImport", StringComparison.OrdinalIgnoreCase);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyPropertyChangedFor(nameof(VersionLine))]
    [NotifyPropertyChangedFor(nameof(ActionText))]
    [NotifyPropertyChangedFor(nameof(ActionVisibility))]
    [NotifyPropertyChangedFor(nameof(ActionEnabled))]
    [NotifyPropertyChangedFor(nameof(UninstallVisibility))]
    [NotifyPropertyChangedFor(nameof(UninstallEnabled))]
    [NotifyPropertyChangedFor(nameof(BadgeText))]
    [NotifyPropertyChangedFor(nameof(BadgeVisibility))]
    public partial bool IsInstalled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyPropertyChangedFor(nameof(VersionLine))]
    [NotifyPropertyChangedFor(nameof(ActionText))]
    [NotifyPropertyChangedFor(nameof(ActionEnabled))]
    [NotifyPropertyChangedFor(nameof(BadgeText))]
    [NotifyPropertyChangedFor(nameof(BadgeVisibility))]
    public partial string? InstalledVersion { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyPropertyChangedFor(nameof(VersionLine))]
    [NotifyPropertyChangedFor(nameof(ActionText))]
    [NotifyPropertyChangedFor(nameof(ActionEnabled))]
    [NotifyPropertyChangedFor(nameof(BadgeText))]
    [NotifyPropertyChangedFor(nameof(BadgeVisibility))]
    public partial string? LatestVersion { get; set; }

    public bool HasUpdate => IsInstalled && SoftwareVersionComparer.IsUpgradeAvailable(InstalledVersion, LatestVersion);

    public string VersionLine
    {
        get
        {
            var unknown = _strings.Get("Software.VersionUnknown");
            var latest = string.IsNullOrWhiteSpace(LatestVersion)
                ? _strings.Get("Software.LatestVersionUnknown")
                : LatestVersion!;
            if (IsInstalled)
            {
                var installed = string.IsNullOrWhiteSpace(InstalledVersion) ? unknown : InstalledVersion!;
                return _strings.Format("Software.VersionLineInstalledFormat", latest, installed);
            }

            return _strings.Format("Software.VersionLineFormat", latest);
        }
    }

    public Visibility UninstallVisibility => IsInstalled && Model.SupportsCardUninstall ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>卸载确认正文：包管理器卸载展示具体命令，系统卸载沿用原说明。</summary>
    public string UninstallConfirmText => !string.IsNullOrWhiteSpace(Model.UninstallKind)
        ? _strings.Format("Software.UninstallConfirmPackageBodyFormat", Model.UninstallCommandText)
        : _strings.Get("Software.UninstallConfirmBody");

    public bool UninstallEnabled => !IsItemBusy;

    public bool IsManualEntry => string.Equals(Model.DownloadKind, "manual", StringComparison.OrdinalIgnoreCase);

    public bool CanOpenManual => IsManualEntry && !string.IsNullOrWhiteSpace(Model.ManualUrl);

    public string ManualUrl => Model.ManualUrl;

    public bool NeedsDownload => Model.DownloadKind is not null
        && (string.Equals(Model.DownloadKind, "direct", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Model.DownloadKind, "githubRelease", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Model.DownloadKind, "api", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Model.DownloadKind, "local", StringComparison.OrdinalIgnoreCase));

    public bool RequiresLocalFile => string.Equals(Model.DownloadKind, "local", StringComparison.OrdinalIgnoreCase);

    [ObservableProperty]
    public partial string? LocalFilePath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionText))]
    [NotifyPropertyChangedFor(nameof(ActionVisibility))]
    public partial SoftwareItemActionState ActionState { get; set; } = SoftwareItemActionState.Idle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionText))]
    [NotifyPropertyChangedFor(nameof(ActionVisibility))]
    public partial string? DownloadedPath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionStatusVisibility))]
    public partial string ActionStatus { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionEnabled))]
    [NotifyPropertyChangedFor(nameof(UninstallEnabled))]
    public partial bool IsItemBusy { get; set; }

    /// <summary>卡片操作按钮文案：下载 / 安装 / 打开官方页面。</summary>
    public string ActionText
    {
        get
        {
            if (IsManualEntry)
            {
                return _strings.Get("Software.OpenOfficialPage");
            }

            if (ManualImport && (ActionState == SoftwareItemActionState.Downloaded
                || !string.IsNullOrWhiteSpace(DownloadedPath)
                || !NeedsDownload))
            {
                return _strings.Get("Software.ActionManualImport");
            }

            if (IsInstalled)
            {
                return HasUpdate
                    ? _strings.Get("Software.ActionUpdate")
                    : _strings.Get("Software.ActionInstalled");
            }

            if (ActionState == SoftwareItemActionState.Installed)
            {
                return _strings.Get("Software.AlreadyInstalled");
            }

            if (ActionState == SoftwareItemActionState.Downloaded
                || !string.IsNullOrWhiteSpace(DownloadedPath)
                || !NeedsDownload)
            {
                return _strings.Get("Software.InstallButton");
            }

            return _strings.Get("Software.DownloadButton");
        }
    }

    public Visibility ActionVisibility
    {
        get
        {
            if (IsManualEntry)
            {
                return CanOpenManual ? Visibility.Visible : Visibility.Collapsed;
            }

            if (IsInstalled)
            {
                return Visibility.Visible;
            }

            return ActionState == SoftwareItemActionState.Installed ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public Visibility ActionStatusVisibility
        => string.IsNullOrWhiteSpace(ActionStatus) ? Visibility.Collapsed : Visibility.Visible;

    public bool ActionEnabled => !IsItemBusy && (!IsInstalled || HasUpdate);

    /// <summary>应用检测到的安装状态与版本。</summary>
    public void ApplyStatus(SoftwarePackageStatus status)
    {
        IsInstalled = status.IsInstalled;
        InstalledVersion = status.InstalledVersion;
        LatestVersion = status.LatestVersion;
        if (!IsItemBusy && status.IsInstalled)
        {
            var installed = string.IsNullOrWhiteSpace(status.InstalledVersion)
                ? _strings.Get("Software.VersionUnknown")
                : status.InstalledVersion!;
            ActionStatus = _strings.Format("Software.InstalledStatusFormat", installed);
        }
        else if (!IsItemBusy && !status.IsInstalled && ActionState == SoftwareItemActionState.Installed)
        {
            ActionState = SoftwareItemActionState.Idle;
            ActionStatus = string.Empty;
        }
    }

    /// <summary>清零下载/安装状态（重新加载目录时使用）。</summary>
    public void ResetActionState()
    {
        DownloadedPath = null;
        ActionStatus = string.Empty;
        ActionState = SoftwareItemActionState.Idle;
        IsItemBusy = false;
    }

    public string LocalFileHint => RequiresLocalFile
        ? string.IsNullOrWhiteSpace(LocalFilePath)
            ? _strings.Get("Software.LocalFileMissingHint")
            : _strings.Format("Software.LocalFilePathFormat", LocalFilePath)
        : string.Empty;

    public Visibility LocalFileVisibility => RequiresLocalFile && !string.IsNullOrWhiteSpace(LocalFilePath)
        ? Visibility.Visible
        : Visibility.Collapsed;

    partial void OnLocalFilePathChanged(string? value)
    {
        OnPropertyChanged(nameof(LocalFileHint));
        OnPropertyChanged(nameof(LocalFileVisibility));
    }

    public string BadgeText
    {
        get
        {
            var badges = new List<string>();
            if (IsDeveloperTool)
            {
                badges.Add(_strings.Get("Software.BadgeDev"));
            }

            if (Model.SelectionGroup is not null)
            {
                badges.Add(_strings.Get("Software.BadgeSingleChoice"));
            }

            if (ManualDownload)
            {
                badges.Add(_strings.Get("Software.BadgeManual"));
            }

            if (ManualImport)
            {
                badges.Add(_strings.Get("Software.BadgeManualImport"));
            }

            if (IsInstalled)
            {
                badges.Add(HasUpdate
                    ? _strings.Format("Software.BadgeUpdateAvailable", LatestVersion ?? string.Empty)
                    : _strings.Get("Software.BadgeInstalled"));
            }

            return string.Join(" · ", badges);
        }
    }

    public bool HasBadge => BadgeText.Length > 0;

    public Visibility BadgeVisibility => HasBadge ? Visibility.Visible : Visibility.Collapsed;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value)
    {
        if (!_suppress)
        {
            _onSelectionChanged(this, value);
        }
    }

    public void SetSelectedSilently(bool value)
    {
        _suppress = true;
        IsSelected = value;
        _suppress = false;
    }
}

/// <summary>按安装阶段分组的软件列表。</summary>
public sealed partial class SoftwarePhaseGroupViewModel : ObservableObject
{
    private readonly Func<int, int, string> _formatSelected;

    public SoftwarePhaseGroupViewModel(
        int phase,
        string phaseName,
        string hint,
        Func<int, int, string> formatSelected)
    {
        Phase = phase;
        PhaseName = phaseName;
        Hint = hint;
        _formatSelected = formatSelected;
    }

    public int Phase { get; }

    public string PhaseName { get; }

    public string Hint { get; }

    public ObservableCollection<SoftwareItemViewModel> Items { get; } = [];

    [ObservableProperty]
    public partial string SelectedSummary { get; set; } = string.Empty;

    /// <summary>阶段卡片展开状态（与系统优化阶段卡片一致的折叠交互）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChevronGlyph))]
    [NotifyPropertyChangedFor(nameof(ExpandedVisibility))]
    public partial bool IsExpanded { get; set; }

    /// <summary>折叠/展开箭头。</summary>
    public string ChevronGlyph => IsExpanded ? "\uE70D" : "\uE76C";

    /// <summary>条目列表可见性。</summary>
    public Visibility ExpandedVisibility => IsExpanded ? Visibility.Visible : Visibility.Collapsed;

    public void RefreshSummary()
    {
        var selected = Items.Count(item => item.IsSelected);
        SelectedSummary = _formatSelected(selected, Items.Count);
    }
}

/// <summary>部署后批量安装的执行摘要。</summary>
/// <param name="Installed">成功安装/更新的数量。</param>
/// <param name="Skipped">已安装且为最新版本而跳过的数量。</param>
/// <param name="Failed">失败的数量。</param>
/// <param name="Manual">需手动处理或无法自动执行的数量。</param>
/// <param name="RebootRequired">是否有安装器返回需要重启（不会自动重启）。</param>
/// <param name="Message">面向用户的摘要文案。</param>
public sealed record PostDeployInstallSummary(int Installed, int Skipped, int Failed, int Manual, bool RebootRequired, string Message)
{
    public IReadOnlyList<string> Failures { get; init; } = Array.Empty<string>();

    public bool ShouldKeepMarker => Failed > 0;
}

/// <summary>软件安装页状态模型。</summary>
public sealed partial class SoftwareInstallViewModel : ObservableObject
{
    private readonly ISoftwareCatalogProvider _catalog;
    private readonly ISoftwarePlanner _planner;
    private readonly ISoftwareInstallService _install;
    private readonly ISoftwareStatusService _status;
    private readonly StringResources _strings;
    private readonly HashSet<string> _autoSelected = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _localFiles = new(StringComparer.Ordinal);
    private bool _handlingSelection;
    private bool _statusRefreshing;
    private bool _statusRefreshStarted;
    private bool _isCatalogAvailable = true;
    private string _catalogError = string.Empty;
    private Task _statusRefreshTask = Task.CompletedTask;

    public SoftwareInstallViewModel(
        ISoftwareCatalogProvider catalog,
        ISoftwarePlanner planner,
        ISoftwareInstallService install,
        ISoftwareStatusService status,
        StringResources strings)
    {
        _catalog = catalog;
        _planner = planner;
        _install = install;
        _status = status;
        _strings = strings;
        StatusText = strings.Get("Software.StatusInitial");
        ProgressText = strings.Get("Software.ProgressInitial");
    }

    /// <summary>勾选了需要用户提供本地安装包的软件时触发（如 eNSP）。</summary>
    public event Action<SoftwareItemViewModel>? LocalFileRequested;

    public ObservableCollection<SoftwareItemViewModel> Items { get; } = [];

    /// <summary>按 P0-P6 阶段分组的软件清单（界面按组展示分类）。</summary>
    public ObservableCollection<SoftwarePhaseGroupViewModel> Groups { get; } = [];

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PlanText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ProgressText { get; set; }

    [ObservableProperty]
    public partial double ProgressPercent { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool IsNotBusy { get; set; } = true;

    /// <summary>软件目录是否成功加载；不可用时禁止安装/计划/下载/更新等操作。</summary>
    public bool IsCatalogAvailable
    {
        get => _isCatalogAvailable;
        private set
        {
            if (SetProperty(ref _isCatalogAvailable, value))
            {
                OnPropertyChanged(nameof(CanOperate));
                OnPropertyChanged(nameof(UpdateAllEnabled));
            }
        }
    }

    /// <summary>目录不可用时的错误说明。</summary>
    public string CatalogError
    {
        get => _catalogError;
        private set => SetProperty(ref _catalogError, value);
    }

    /// <summary>是否允许执行软件操作（目录可用且当前不忙）。</summary>
    public bool CanOperate => IsCatalogAvailable && !IsBusy;

    [ObservableProperty]
    public partial bool HasPlan { get; set; }

    public Visibility PlanVisibility => string.IsNullOrWhiteSpace(PlanText) ? Visibility.Collapsed : Visibility.Visible;

    public bool UpdateAllEnabled => !IsBusy && IsCatalogAvailable && Items.Any(item => item.HasUpdate && !item.IsItemBusy);

    partial void OnIsBusyChanged(bool value)
    {
        IsNotBusy = !value;
        OnPropertyChanged(nameof(UpdateAllEnabled));
        OnPropertyChanged(nameof(CanOperate));
    }

    partial void OnPlanTextChanged(string value) => OnPropertyChanged(nameof(PlanVisibility));

    /// <summary>判断目录条目是否可在部署后自动下载并安装（排除手动/本地/交互式条目）。</summary>
    public static bool IsAutoInstallable(SoftwareCatalogItem model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (string.Equals(model.DownloadKind, "manual", StringComparison.OrdinalIgnoreCase)
            || string.Equals(model.DownloadKind, "local", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(model.InstallKind, "manual", StringComparison.OrdinalIgnoreCase)
            || string.Equals(model.InstallKind, "manualImport", StringComparison.OrdinalIgnoreCase)
            || string.Equals(model.InstallKind, "manualDownload", StringComparison.OrdinalIgnoreCase)
            || string.Equals(model.InstallKind, "interactive", StringComparison.OrdinalIgnoreCase)
            || string.Equals(model.InstallKind, "local", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    /// <summary>加载软件目录并设置默认勾选（仅 P0 与瓦特工具箱）；指定 <paramref name="selectedIdsOverride"/> 时按快照勾选可自动安装条目。</summary>
    public async Task LoadAsync(IReadOnlyList<string>? selectedIdsOverride = null, CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try
        {
            SoftwareCatalogResult result;
            try
            {
                result = await _catalog.GetCatalogAsync(cancellationToken);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                result = new SoftwareCatalogResult(false, "软件目录加载失败：" + exception.Message, []);
            }

            IsCatalogAvailable = result.Available;
            CatalogError = result.Available ? string.Empty : (string.IsNullOrWhiteSpace(result.Message) ? "软件目录不可用。" : result.Message);
            Items.Clear();
            Groups.Clear();
            _autoSelected.Clear();
            _localFiles.Clear();
            if (!result.Available)
            {
                _statusRefreshStarted = false;
                _statusRefreshTask = Task.CompletedTask;
                PlanText = string.Empty;
                HasPlan = false;
                ProgressText = _strings.Get("Software.ProgressInitial");
                ProgressPercent = 0;
                StatusText = CatalogError;
                RefreshSelectionSummary();
                return;
            }

            foreach (var item in result.Items)
            {
                var vm = new SoftwareItemViewModel(item, _strings, OnItemSelectionChanged);
                Items.Add(vm);
            }

            if (selectedIdsOverride is not null)
            {
                var requested = selectedIdsOverride
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(id => id.Trim())
                    .ToHashSet(StringComparer.Ordinal);
                foreach (var item in Items)
                {
                    item.SetSelectedSilently(requested.Contains(item.Id) && IsAutoInstallable(item.Model));
                }
            }
            else
            {
                var defaults = Items.Where(item => item.Model.DefaultSelected).Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var item in Items)
                {
                    item.SetSelectedSilently(defaults.Contains(item.Id));
                }
            }

            BuildGroups();
            StatusText = _strings.Format("Software.StatusLoadedFormat", result.Message);
            PlanText = string.Empty;
            HasPlan = false;
            ProgressText = _strings.Get("Software.ProgressInitial");
            ProgressPercent = 0;
            RefreshSelectionSummary();
            _statusRefreshTask = RefreshStatusesAsync(cancellationToken);
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(UpdateAllEnabled));
        }
    }

    /// <summary>等待已启动的软件状态检测完成（尚未启动过检测时启动一次）；不抛出检测异常。</summary>
    public async Task EnsureStatusesRefreshedAsync(CancellationToken cancellationToken = default)
    {
        if (!IsCatalogAvailable)
        {
            return;
        }

        if (!_statusRefreshStarted)
        {
            _ = RefreshStatusesAsync(cancellationToken);
        }

        try
        {
            await _statusRefreshTask.ConfigureAwait(true);
        }
        catch (Exception)
        {
            // RefreshStatusesAsync 内部已吞掉常规异常，这里兜底防止中断部署后流程。
        }
    }

    /// <summary>重新检测本机已安装版本与最新版本。</summary>
    public Task RefreshStatusesAsync(CancellationToken cancellationToken = default)
    {
        if (!IsCatalogAvailable)
        {
            return Task.CompletedTask;
        }

        if (_statusRefreshing || Items.Count == 0)
        {
            return _statusRefreshTask;
        }

        var task = RefreshStatusesCoreAsync(cancellationToken);
        _statusRefreshStarted = true;
        _statusRefreshTask = task;
        return task;
    }

    private bool BlockWhenCatalogUnavailable()
    {
        if (IsCatalogAvailable)
        {
            return false;
        }

        StatusText = string.IsNullOrWhiteSpace(CatalogError) ? "软件目录不可用。" : CatalogError;
        return true;
    }

    private async Task RefreshStatusesCoreAsync(CancellationToken cancellationToken)
    {
        _statusRefreshing = true;
        var previousStatus = StatusText;
        try
        {
            StatusText = _strings.Get("Software.StatusProbing");
            var result = await _status.InspectAsync(cancellationToken);
            foreach (var status in result.Packages)
            {
                var item = Items.FirstOrDefault(candidate => string.Equals(candidate.Id, status.PackageId, StringComparison.Ordinal));
                item?.ApplyStatus(status);
            }

            StatusText = result.Succeeded
                ? _strings.Format("Software.StatusInspectedFormat", result.Message)
                : result.Message;
            if (!IsBusy)
            {
                ProgressText = StatusText;
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = previousStatus;
        }
        catch (Exception exception)
        {
            StatusText = _strings.Format("Software.StatusInspectFailedFormat", exception.Message);
        }
        finally
        {
            _statusRefreshing = false;
            OnPropertyChanged(nameof(UpdateAllEnabled));
        }
    }

    /// <summary>返回当前检测到有新版本的软件列表。</summary>
    public IReadOnlyList<SoftwareItemViewModel> GetUpdateTargets()
        => Items.Where(item => item.HasUpdate && !item.IsItemBusy).ToList();

    /// <summary>供一键更新确认对话框使用的摘要。</summary>
    public string BuildUpdateConfirmationSummary()
    {
        var targets = GetUpdateTargets();
        var builder = new StringBuilder();
        builder.AppendLine(_strings.Format("Software.UpdateAllConfirmListHeader", targets.Count));
        builder.AppendLine(string.Join(_strings.Get("Software.ListSeparator"), targets.Select(item => item.Name)));
        builder.AppendLine();
        builder.Append(_strings.Get("Software.UpdateAllConfirmBody"));
        return builder.ToString();
    }

    /// <summary>逐个下载并更新所有检测到有新版本的软件。</summary>
    public async Task UpdateAllAsync()
    {
        if (IsBusy || BlockWhenCatalogUnavailable())
        {
            return;
        }

        var targets = GetUpdateTargets();
        if (targets.Count == 0)
        {
            StatusText = _strings.Get("Software.NoUpdatesAvailable");
            return;
        }

        HasPlan = false;
        ProgressPercent = 0;
        StatusText = _strings.Format("Software.UpdateAllStartedFormat", targets.Count);
        ProgressText = StatusText;
        var succeeded = 0;
        var failed = 0;
        var log = new StringBuilder();
        try
        {
            foreach (var item in targets)
            {
                if (item.NeedsDownload && string.IsNullOrWhiteSpace(item.DownloadedPath))
                {
                    await DownloadItemAsync(item);
                }

                if (item.IsManualEntry
                    || item.ActionState is SoftwareItemActionState.Failed or SoftwareItemActionState.Manual)
                {
                    failed++;
                    log.Append("✗ ").Append(item.Name).Append('：').AppendLine(item.ActionStatus);
                    continue;
                }

                var result = await InstallItemAsync(item);
                if (result is { Succeeded: true, Skipped: false })
                {
                    succeeded++;
                    log.Append("✓ ").Append(item.Name).Append('：').AppendLine(result.Message);
                }
                else
                {
                    failed++;
                    var reason = result?.Message ?? item.ActionStatus;
                    log.Append("✗ ").Append(item.Name).Append('：').AppendLine(reason);
                }
            }

            StatusText = _strings.Format("Software.UpdateAllFinishedFormat", succeeded, failed);
            ProgressText = StatusText;
            ProgressPercent = failed == 0 ? 100 : ProgressPercent;
            PlanText = log.ToString().TrimEnd();
            HasPlan = PlanText.Length > 0;
        }
        catch (OperationCanceledException)
        {
            StatusText = _strings.Get("Software.InstallCancelled");
            ProgressText = _strings.Get("Software.InstallCancelledNoRollback");
        }
        finally
        {
            OnPropertyChanged(nameof(UpdateAllEnabled));
        }
    }

    /// <summary>卸载指定软件（清单声明的包管理器通道，或 Windows 程序和功能/Appx 通道）。</summary>
    public async Task UninstallItemAsync(SoftwareItemViewModel item)
    {
        if (IsBusy || item.IsItemBusy || BlockWhenCatalogUnavailable())
        {
            return;
        }

        IsBusy = true;
        item.IsItemBusy = true;
        item.ActionStatus = _strings.Get("Software.UninstallRunning");
        StatusText = _strings.Format("Software.UninstallStartedFormat", item.Name);
        try
        {
            var result = await _status.UninstallAsync(item.Id);
            item.ActionStatus = result.Message;
            StatusText = result.Message;
            if (result.Uninstalled)
            {
                item.IsInstalled = false;
                item.InstalledVersion = null;
                item.ActionState = SoftwareItemActionState.Idle;
            }
            else if (result.Succeeded)
            {
                await RefreshStatusesInternalAsync(CancellationToken.None);
                // 刷新状态后保留包管理器给出的复核说明（例如文件仍在、需改用 WinGet 卸载），不被“已安装”状态文案覆盖。
                item.ActionStatus = result.Message;
            }
        }
        catch (Exception exception)
        {
            item.ActionStatus = _strings.Format("Software.UninstallFailedFormat", exception.Message);
            StatusText = item.ActionStatus;
        }
        finally
        {
            item.IsItemBusy = false;
            IsBusy = false;
        }
    }

    private async Task RefreshStatusesInternalAsync(CancellationToken cancellationToken)
    {
        var result = await _status.InspectAsync(cancellationToken);
        foreach (var status in result.Packages)
        {
            var target = Items.FirstOrDefault(candidate => string.Equals(candidate.Id, status.PackageId, StringComparison.Ordinal));
            if (target is not null && !target.IsItemBusy)
            {
                target.ApplyStatus(status);
            }
        }
    }

    /// <summary>生成 dry-run 计划。</summary>
    public async Task PlanAsync()
    {
        if (IsBusy || BlockWhenCatalogUnavailable())
        {
            return;
        }

        var missing = Items.FirstOrDefault(item => item.IsSelected && item.RequiresLocalFile && string.IsNullOrWhiteSpace(item.LocalFilePath));
        if (missing is not null)
        {
            var message = _strings.Format("Software.MissingLocalFileFormat", missing.Name);
            PlanText = message;
            StatusText = message;
            HasPlan = false;
            return;
        }

        IsBusy = true;
        try
        {
            var plan = await _planner.PlanAsync(BuildRequest(dryRun: true));
            PlanText = FormatPlan(plan);
            HasPlan = plan.Valid && plan.Steps.Count > 0;
            StatusText = plan.Valid
                ? _strings.Get("Software.PlanReady")
                : _strings.Format("Software.PlanInvalidFormat", plan.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>自动下载所有已勾选软件（不安装）；下载完成后由用户点击各卡片的“安装”按钮。</summary>
    public async Task DownloadSelectedAsync()
    {
        if (IsBusy || BlockWhenCatalogUnavailable())
        {
            return;
        }

        var selected = Items.Where(item => item.IsSelected).ToList();
        if (selected.Count == 0)
        {
            StatusText = _strings.Get("Software.NoSelectionMessage");
            return;
        }

        IsBusy = true;
        HasPlan = false;
        ProgressPercent = 0;
        StatusText = _strings.Format("Software.DownloadStartedFormat", selected.Count);
        ProgressText = StatusText;
        var succeeded = 0;
        var failed = 0;
        var log = new StringBuilder();
        try
        {
            for (var index = 0; index < selected.Count; index++)
            {
                var item = selected[index];
                var slot = index;
                if (item.IsManualEntry)
                {
                    item.ActionState = SoftwareItemActionState.Manual;
                    item.ActionStatus = item.CanOpenManual
                        ? _strings.Format("Software.ManualRequiredWithUrlFormat", item.ManualUrl)
                        : _strings.Get("Software.ManualRequired");
                    log.Append(item.Name).Append('：').AppendLine(item.ActionStatus);
                    continue;
                }

                item.IsItemBusy = true;
                item.ActionStatus = _strings.Get("Software.Downloading");
                ProgressText = _strings.Format("Software.ProgressFormat", item.Name, _strings.Get("Software.Downloading"), item.ActionStatus);
                var progress = new Progress<SoftwareInstallProgress>(value =>
                {
                    if (!string.Equals(value.PackageId, item.Id, StringComparison.Ordinal))
                    {
                        return;
                    }

                    item.ActionStatus = value.Message;
                    var percent = value.Percent is { } p ? Math.Clamp(p, 0, 100) : 0;
                    ProgressPercent = (slot + percent / 100d) * 100d / selected.Count;
                    ProgressText = _strings.Format("Software.ProgressFormat", value.PackageName, value.Stage, value.Message);
                });

                SoftwareDownloadResult result;
                try
                {
                    result = await _install.DownloadPackageAsync(item.Id, item.LocalFilePath, progress);
                }
                catch (OperationCanceledException)
                {
                    item.ActionState = SoftwareItemActionState.Failed;
                    item.ActionStatus = _strings.Get("Software.InstallCancelled");
                    throw;
                }
                catch (Exception exception) when (
                    exception is FormatException
                        or JsonException
                        or IOException
                        or InvalidOperationException
                        or UnauthorizedAccessException)
                {
                    item.ActionState = SoftwareItemActionState.Failed;
                    item.ActionStatus = exception.Message;
                    failed++;
                    log.Append(item.Name).Append('：').AppendLine(item.ActionStatus);
                    item.IsItemBusy = false;
                    ProgressPercent = (slot + 1) * 100d / selected.Count;
                    continue;
                }
                finally
                {
                    item.IsItemBusy = false;
                }

                if (!result.Succeeded)
                {
                    item.ActionState = SoftwareItemActionState.Failed;
                    item.ActionStatus = result.Message;
                    failed++;
                }
                else if (result.Manual)
                {
                    item.ActionState = SoftwareItemActionState.Manual;
                    item.ActionStatus = result.Message;
                }
                else if (!string.IsNullOrWhiteSpace(result.FilePath))
                {
                    item.DownloadedPath = result.FilePath;
                    item.ActionState = SoftwareItemActionState.Downloaded;
                    item.ActionStatus = _strings.Get(item.ManualImport ? "Software.ManualImportReady" : "Software.DownloadReady");
                    succeeded++;
                }
                else
                {
                    item.ActionState = SoftwareItemActionState.Downloaded;
                    item.ActionStatus = _strings.Get("Software.InstallReadyNoDownload");
                    succeeded++;
                }

                log.Append(item.Name).Append('：').AppendLine(item.ActionStatus);
                ProgressPercent = (slot + 1) * 100d / selected.Count;
            }

            StatusText = _strings.Format("Software.DownloadCompletedFormat", succeeded, failed);
            ProgressText = StatusText;
            PlanText = log.ToString().TrimEnd();
            HasPlan = PlanText.Length > 0;
        }
        catch (OperationCanceledException)
        {
            StatusText = _strings.Get("Software.InstallCancelled");
            ProgressText = _strings.Get("Software.InstallCancelledNoRollback");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>自动下载单个软件（不安装）；下载完成后卡片按钮变为“安装”。</summary>
    public async Task DownloadItemAsync(SoftwareItemViewModel item)
    {
        if (IsBusy || item.IsItemBusy || item.IsManualEntry || BlockWhenCatalogUnavailable())
        {
            return;
        }

        IsBusy = true;
        item.IsItemBusy = true;
        HasPlan = false;
        ProgressPercent = 0;
        item.ActionState = SoftwareItemActionState.Idle;
        item.ActionStatus = _strings.Get("Software.Downloading");
        StatusText = _strings.Format("Software.DownloadSingleStartedFormat", item.Name);
        ProgressText = StatusText;
        try
        {
            var progress = new Progress<SoftwareInstallProgress>(value =>
            {
                if (!string.Equals(value.PackageId, item.Id, StringComparison.Ordinal))
                {
                    return;
                }

                item.ActionStatus = value.Message;
                if (value.Percent is { } percent)
                {
                    ProgressPercent = Math.Clamp(percent, 0, 100);
                }

                ProgressText = _strings.Format("Software.ProgressFormat", value.PackageName, value.Stage, value.Message);
            });
            var result = await _install.DownloadPackageAsync(item.Id, item.LocalFilePath, progress);
            if (!result.Succeeded)
            {
                item.ActionState = SoftwareItemActionState.Failed;
                item.ActionStatus = result.Message;
                StatusText = _strings.Format("Software.DownloadItemFailedFormat", item.Name);
            }
            else if (result.Manual)
            {
                item.ActionState = SoftwareItemActionState.Manual;
                item.ActionStatus = result.Message;
                StatusText = result.Message;
            }
            else if (!string.IsNullOrWhiteSpace(result.FilePath))
            {
                item.DownloadedPath = result.FilePath;
                item.ActionState = SoftwareItemActionState.Downloaded;
                item.ActionStatus = _strings.Get(item.ManualImport ? "Software.ManualImportReady" : "Software.DownloadReady");
                StatusText = _strings.Format("Software.DownloadItemDoneFormat", item.Name);
                ProgressPercent = 100;
            }
            else
            {
                item.ActionState = SoftwareItemActionState.Downloaded;
                item.ActionStatus = _strings.Get("Software.InstallReadyNoDownload");
                StatusText = _strings.Format("Software.DownloadItemDoneFormat", item.Name);
                ProgressPercent = 100;
            }

            ProgressText = item.ActionStatus;
            PlanText = $"{item.Name}：{item.ActionStatus}";
            HasPlan = true;
        }
        catch (OperationCanceledException)
        {
            StatusText = _strings.Get("Software.InstallCancelled");
            ProgressText = _strings.Get("Software.InstallCancelledNoRollback");
        }
        finally
        {
            item.IsItemBusy = false;
            IsBusy = false;
        }
    }

    /// <summary>安装单个软件（由用户点击卡片上的“安装”按钮触发；调用前应已确认）。</summary>
    public async Task<SoftwareStepResult?> InstallItemAsync(SoftwareItemViewModel item)
    {
        if (IsBusy || item.IsItemBusy || BlockWhenCatalogUnavailable())
        {
            return null;
        }

        IsBusy = true;
        item.IsItemBusy = true;
        item.ActionStatus = _strings.Get("Software.Installing");
        StatusText = _strings.Format("Software.InstallStartedFormat", item.Name);
        ProgressPercent = 0;
        ProgressText = StatusText;
        try
        {
            var progress = new Progress<SoftwareInstallProgress>(value =>
            {
                if (!string.Equals(value.PackageId, item.Id, StringComparison.Ordinal))
                {
                    return;
                }

                item.ActionStatus = value.Message;
                if (value.Percent is { } percent)
                {
                    ProgressPercent = Math.Clamp(percent, 0, 100);
                }

                ProgressText = _strings.Format("Software.ProgressFormat", value.PackageName, value.Stage, value.Message);
            });
            var result = await _install.InstallPackageAsync(item.Id, item.DownloadedPath, progress);
            if (!result.Succeeded)
            {
                item.ActionState = SoftwareItemActionState.Failed;
                item.ActionStatus = result.Message;
                StatusText = _strings.Format("Software.InstallItemFailedFormat", item.Name);
            }
            else if (result.Skipped)
            {
                item.ActionState = SoftwareItemActionState.Manual;
                item.ActionStatus = result.Message;
                StatusText = _strings.Format("Software.InstallSkippedFormat", item.Name, result.Message);
            }
            else
            {
                item.ActionState = SoftwareItemActionState.Installed;
                item.IsInstalled = true;
                item.InstalledVersion = item.LatestVersion;
                item.ActionStatus = result.Message;
                StatusText = _strings.Format("Software.InstallItemDoneFormat", item.Name);
                ProgressPercent = 100;
            }

            ProgressText = item.ActionStatus;
            PlanText = $"{item.Name}：{result.Message}";
            HasPlan = true;
            return result;
        }
        catch (OperationCanceledException)
        {
            StatusText = _strings.Get("Software.InstallCancelled");
            ProgressText = _strings.Get("Software.InstallCancelledNoRollback");
            return null;
        }
        finally
        {
            item.IsItemBusy = false;
            IsBusy = false;
        }
    }

    /// <summary>执行安装（调用前应已展示确认对话框）。</summary>
    public async Task InstallAsync()
    {
        if (IsBusy || BlockWhenCatalogUnavailable())
        {
            return;
        }

        IsBusy = true;
        HasPlan = false;
        ProgressPercent = 0;
        ProgressText = _strings.Get("Software.PreparingInstall");
        try
        {
            var progress = new Progress<SoftwareInstallProgress>(value =>
            {
                if (value.Percent is { } percent)
                {
                    ProgressPercent = Math.Clamp(percent, 0, 100);
                }

                ProgressText = _strings.Format("Software.ProgressFormat", value.PackageName, value.Stage, value.Message);
            });
            var result = await _install.InstallSelectionAsync(BuildRequest(dryRun: false), progress);
            PlanText = FormatResult(result);
            StatusText = result.Succeeded
                ? _strings.Get("Software.InstallFinished")
                : _strings.Get("Software.InstallPartial");
            ProgressText = result.Message;
            if (result.Succeeded)
            {
                ProgressPercent = 100;
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = _strings.Get("Software.InstallCancelled");
            ProgressText = _strings.Get("Software.InstallCancelledNoRollback");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>供确认对话框使用的计划摘要。</summary>
    public string BuildConfirmationSummary()
    {
        var selected = Items.Where(item => item.IsSelected).Select(item => item.Name).ToList();
        var builder = new StringBuilder();
        builder.AppendLine(_strings.Format("Software.ConfirmListHeader", selected.Count));
        builder.AppendLine(string.Join(_strings.Get("Software.ListSeparator"), selected));
        builder.AppendLine();
        builder.AppendLine(_strings.Get("Software.ConfirmBody"));
        if (PlanText.Length > 0)
        {
            builder.AppendLine();
            builder.Append(PlanText);
        }

        foreach (var (id, path) in _localFiles)
        {
            var item = Items.FirstOrDefault(candidate => candidate.Id == id && candidate.IsSelected);
            if (item is not null)
            {
                builder.AppendLine();
                builder.AppendLine(_strings.Format("Software.ConfirmLocalFileFormat", item.Name, path));
            }
        }

        var postInstallItems = Items
            .Where(item => item.IsSelected && !string.IsNullOrWhiteSpace(item.Model.PostInstallSummary))
            .ToList();
        if (postInstallItems.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("装后处理（安装成功后执行）：");
            foreach (var item in postInstallItems)
            {
                builder.AppendLine("- " + item.Name + "：" + item.Model.PostInstallSummary);
            }

            builder.AppendLine("回滚提示：scoop config SCOOP_REPO / scoop bucket 恢复官方源；pip 可用 python -m pip config unset global.index-url 解除；Profile.ps1 备份位于同目录 .desktopops.bak。");
        }

        return builder.ToString();
    }

    /// <summary>记录用户为本地来源软件选择的安装包路径。</summary>
    public void SetUserProvidedFile(string id, string path)
    {
        _localFiles[id] = path;
        var item = Items.FirstOrDefault(candidate => candidate.Id == id);
        if (item is not null)
        {
            item.LocalFilePath = path;
        }

        HasPlan = false;
        PlanText = _strings.Get("Software.PlanStaleLocal");
    }

    /// <summary>取消勾选某个软件（例如用户取消选择本地安装包）。</summary>
    public void UnselectItem(SoftwareItemViewModel item)
    {
        if (!item.IsSelected)
        {
            return;
        }

        _handlingSelection = true;
        item.SetSelectedSilently(false);
        _autoSelected.Remove(item.Id);
        _handlingSelection = false;
        OnItemSelectionChanged(item, false);
    }

    /// <summary>按目录顺序取指定 ID 对应的条目（去重、忽略目录中不存在的 ID）。</summary>
    public IReadOnlyList<SoftwareItemViewModel> GetItemsByIds(IReadOnlyList<string> ids)
    {
        if (ids is null || ids.Count == 0)
        {
            return [];
        }

        var wanted = new HashSet<string>(
            ids.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()),
            StringComparer.Ordinal);
        return Items.Where(item => wanted.Contains(item.Id)).ToList();
    }

    /// <summary>构建部署后软件安装确认对话框摘要。</summary>
    public string BuildPostDeployConfirmationSummary(IReadOnlyList<string> selectedIds)
    {
        var selected = GetItemsByIds(selectedIds);
        var builder = new StringBuilder();
        if (selected.Count == 0)
        {
            builder.AppendLine("未选择任何软件。");
        }
        else
        {
            builder.Append("将处理 ").Append(selected.Count).AppendLine(" 项部署前勾选的软件：");
            foreach (var item in selected)
            {
                var status = IsManualOrLocal(item)
                    ? "需手动处理，将跳过"
                    : item.IsInstalled && !item.HasUpdate
                        ? "已安装，将跳过"
                        : item.IsInstalled
                            ? "将更新"
                            : "将安装";
                builder.Append("- [").Append(status).Append("] ").Append(item.Name)
                    .Append('（').Append(item.Version).AppendLine("）");
            }
        }

        builder.AppendLine();
        builder.Append("确认后将按依赖顺序下载并安装；已安装且为最新版本的软件会跳过；需手动安装或需要本地安装包的条目不会自动执行；安装失败会继续后续项，不会自动重启。");
        return builder.ToString();
    }

    private static bool IsManualOrLocal(SoftwareItemViewModel item)
        => item.IsManualEntry
            || item.ManualImport
            || item.ManualDownload
            || item.RequiresLocalFile
            || !IsAutoInstallable(item.Model);

    /// <summary>
    /// 在用户确认后批量下载并安装部署前勾选的软件：已安装且最新版本跳过、需手动/本地条目跳过、单项失败继续后续项、不自动重启。
    /// </summary>
    /// <param name="selectedIds">部署前快照中的软件 ID；为 null 时使用当前勾选项。</param>
    public async Task<PostDeployInstallSummary> InstallPostDeploySelectionAsync(IReadOnlyList<string>? selectedIds = null)
    {
        if (BlockWhenCatalogUnavailable())
        {
            return new PostDeployInstallSummary(0, 0, 0, 0, false, StatusText);
        }

        if (IsBusy)
        {
            return new PostDeployInstallSummary(0, 0, 0, 0, false, "当前正在执行其他软件任务，无法开始部署后安装。");
        }

        var requestedItems = selectedIds is not null
            ? GetItemsByIds(selectedIds)
            : Items.Where(item => item.IsSelected).ToList();
        var autoItems = requestedItems.Where(item => IsAutoInstallable(item.Model)).ToList();

        await EnsureStatusesRefreshedAsync();

        var autoIds = autoItems.Select(item => item.Id).ToList();
        var excluded = Items
            .Where(item => !autoIds.Contains(item.Id, StringComparer.Ordinal) && item.AutoSelectWith.Count > 0)
            .Select(item => item.Id)
            .ToList();
        var plan = await _planner.PlanAsync(new SoftwareSelectionRequest(autoIds, excluded, DryRun: true)
        {
            UserProvidedFiles = new Dictionary<string, string>(_localFiles, StringComparer.Ordinal)
        });

        if (!plan.Valid)
        {
            var error = $"无法生成安装计划：{plan.Message}";
            StatusText = error;
            ProgressText = error;
            PlanText = error;
            HasPlan = true;
            return new PostDeployInstallSummary(0, 0, 0, 0, false, error);
        }

        if (plan.Steps.Count == 0)
        {
            var empty = autoItems.Count == 0 ? "未选择任何软件。" : "没有需要安装的软件。";
            StatusText = empty;
            ProgressText = empty;
            PlanText = empty;
            HasPlan = true;
            return new PostDeployInstallSummary(0, 0, 0, 0, false, empty);
        }

        var installed = 0;
        var skipped = 0;
        var failed = 0;
        var manual = 0;
        var rebootRequired = false;
        var failures = new List<string>();
        var log = new StringBuilder();
        var total = plan.Steps.Count;
        var completed = 0;

        IsBusy = true;
        HasPlan = false;
        ProgressPercent = 0;
        StatusText = $"部署后软件安装开始：共 {total} 项。";
        ProgressText = StatusText;
        try
        {
            for (var index = 0; index < plan.Steps.Count; index++)
            {
                var step = plan.Steps[index];
                var item = Items.FirstOrDefault(candidate => string.Equals(candidate.Id, step.PackageId, StringComparison.Ordinal));
                if (item is null)
                {
                    completed++;
                    ProgressPercent = Math.Clamp(completed * 100d / total, 0, 100);
                    continue;
                }

                if (IsManualOrLocal(item))
                {
                    manual++;
                    item.ActionState = SoftwareItemActionState.Manual;
                    item.ActionStatus = "需手动处理，已跳过。";
                    log.Append("- ").Append(item.Name).AppendLine("：需手动处理，跳过。");
                    completed++;
                    ProgressPercent = Math.Clamp(completed * 100d / total, 0, 100);
                    continue;
                }

                if (item.IsInstalled && !item.HasUpdate)
                {
                    skipped++;
                    log.Append("- ").Append(item.Name).AppendLine("：已安装且为最新版本，跳过。");
                    completed++;
                    ProgressPercent = Math.Clamp(completed * 100d / total, 0, 100);
                    continue;
                }

                item.IsItemBusy = true;
                try
                {
                    var stageOffset = 0d;
                    var stageScale = 0.3d;
                    var slot = index;
                    var progress = new Progress<SoftwareInstallProgress>(value =>
                    {
                        if (!string.Equals(value.PackageId, item.Id, StringComparison.Ordinal))
                        {
                            return;
                        }

                        item.ActionStatus = value.Message;
                        var fraction = value.Percent is { } percent ? Math.Clamp(percent, 0, 100) / 100d : 0d;
                        ProgressPercent = Math.Clamp((slot + stageOffset + fraction * stageScale) * 100d / total, 0, 100);
                        ProgressText = $"{value.PackageName}：{value.Stage} — {value.Message}";
                    });

                    if (item.NeedsDownload && string.IsNullOrWhiteSpace(item.DownloadedPath))
                    {
                        item.ActionState = SoftwareItemActionState.Idle;
                        item.ActionStatus = _strings.Get("Software.Downloading");
                        StatusText = $"正在下载 {item.Name}…";
                        var download = await _install.DownloadPackageAsync(item.Id, item.LocalFilePath, progress);
                        if (!download.Succeeded)
                        {
                            failed++;
                            failures.Add($"{item.Name}：{download.Message}");
                            item.ActionState = SoftwareItemActionState.Failed;
                            item.ActionStatus = download.Message;
                            log.Append("✗ ").Append(item.Name).Append('：').AppendLine(download.Message);
                            continue;
                        }

                        if (download.Manual)
                        {
                            manual++;
                            item.ActionState = SoftwareItemActionState.Manual;
                            item.ActionStatus = download.Message;
                            log.Append("- ").Append(item.Name).Append('：').AppendLine(download.Message);
                            continue;
                        }

                        if (!string.IsNullOrWhiteSpace(download.FilePath))
                        {
                            item.DownloadedPath = download.FilePath;
                            item.ActionState = SoftwareItemActionState.Downloaded;
                            item.ActionStatus = _strings.Get(item.ManualImport ? "Software.ManualImportReady" : "Software.DownloadReady");
                        }
                        else
                        {
                            item.ActionState = SoftwareItemActionState.Downloaded;
                            item.ActionStatus = _strings.Get("Software.InstallReadyNoDownload");
                        }

                        stageOffset = 0.3;
                        stageScale = 0.7;
                    }

                    item.ActionStatus = _strings.Get("Software.Installing");
                    StatusText = $"正在安装 {item.Name}…";
                    var result = await _install.InstallPackageAsync(item.Id, item.DownloadedPath, progress);
                    if (!result.Succeeded)
                    {
                        failed++;
                        failures.Add($"{item.Name}：{result.Message}");
                        item.ActionState = SoftwareItemActionState.Failed;
                        item.ActionStatus = result.Message;
                        log.Append("✗ ").Append(item.Name).Append('：').AppendLine(result.Message);
                    }
                    else if (result.Skipped)
                    {
                        manual++;
                        item.ActionState = SoftwareItemActionState.Manual;
                        item.ActionStatus = result.Message;
                        log.Append("- ").Append(item.Name).Append('：').AppendLine(result.Message);
                    }
                    else
                    {
                        installed++;
                        if (result.RebootRequired)
                        {
                            rebootRequired = true;
                        }

                        item.ActionState = SoftwareItemActionState.Installed;
                        item.IsInstalled = true;
                        item.InstalledVersion = item.LatestVersion;
                        item.ActionStatus = result.Message;
                        log.Append("✓ ").Append(item.Name).Append('：').AppendLine(result.Message);
                    }
                }
                catch (OperationCanceledException)
                {
                    item.ActionState = SoftwareItemActionState.Failed;
                    item.ActionStatus = _strings.Get("Software.InstallCancelled");
                    throw;
                }
                catch (Exception exception)
                {
                    failed++;
                    failures.Add($"{item.Name}：{exception.Message}");
                    item.ActionState = SoftwareItemActionState.Failed;
                    item.ActionStatus = exception.Message;
                    log.Append("✗ ").Append(item.Name).Append('：').AppendLine(exception.Message);
                }
                finally
                {
                    item.IsItemBusy = false;
                    completed++;
                    ProgressPercent = Math.Clamp(completed * 100d / total, 0, 100);
                }
            }

            var message = $"部署后软件安装完成：成功 {installed}、跳过 {skipped}、失败 {failed}、需手动 {manual}。";
            if (rebootRequired)
            {
                message += "部分安装器返回 3010，建议重启后生效（不会自动重启）。";
            }

            if (failed > 0 && failures.Count > 0)
            {
                var brief = string.Join("；", failures.Take(2).Select(f => f.Length > 120 ? f[..120] + "…" : f));
                message += $" 前两项失败：{brief}（完整原因见下方结果；可用 --route software --post-deploy 重试）";
            }

            StatusText = message;
            ProgressText = message;
            ProgressPercent = 100;
            PlanText = log.ToString().TrimEnd();
            HasPlan = PlanText.Length > 0;
            return new PostDeployInstallSummary(installed, skipped, failed, manual, rebootRequired, message) { Failures = failures };
        }
        catch (OperationCanceledException)
        {
            StatusText = _strings.Get("Software.InstallCancelled");
            ProgressText = _strings.Get("Software.InstallCancelledNoRollback");
            PlanText = log.ToString().TrimEnd();
            HasPlan = PlanText.Length > 0;
            return new PostDeployInstallSummary(installed, skipped, failed, manual, rebootRequired, "部署后软件安装已取消：" + StatusText) { Failures = failures };
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(UpdateAllEnabled));
        }
    }

    private SoftwareSelectionRequest BuildRequest(bool dryRun)
    {
        var selected = Items.Where(item => item.IsSelected).Select(item => item.Id).ToList();
        var excluded = Items
            .Where(item => !item.IsSelected && item.AutoSelectWith.Count > 0)
            .Select(item => item.Id)
            .ToList();
        return new SoftwareSelectionRequest(selected, excluded, dryRun)
        {
            UserProvidedFiles = new Dictionary<string, string>(_localFiles, StringComparer.Ordinal)
        };
    }

    private void OnItemSelectionChanged(SoftwareItemViewModel item, bool selected)
    {
        if (_handlingSelection)
        {
            return;
        }

        _handlingSelection = true;
        try
        {
            if (selected)
            {
                _autoSelected.Remove(item.Id);
                if (!string.IsNullOrWhiteSpace(item.SelectionGroup))
                {
                    foreach (var other in Items.Where(other => other != item
                        && string.Equals(other.SelectionGroup, item.SelectionGroup, StringComparison.Ordinal)
                        && other.IsSelected))
                    {
                        other.SetSelectedSilently(false);
                        _autoSelected.Remove(other.Id);
                    }
                }

                AutoSelectDependents(item.Id);
            }
            else
            {
                CleanupAutoSelected();
            }
        }
        finally
        {
            _handlingSelection = false;
        }

        HasPlan = false;
        PlanText = _strings.Get("Software.PlanStaleSelection");
        RefreshSelectionSummary();
        if (selected && item.RequiresLocalFile && !_localFiles.ContainsKey(item.Id))
        {
            LocalFileRequested?.Invoke(item);
        }
    }

    private void BuildGroups()
    {
        Groups.Clear();
        foreach (var phaseGroup in Items.GroupBy(item => item.Model.Phase).OrderBy(group => group.Key))
        {
            var first = phaseGroup.First();
            var group = new SoftwarePhaseGroupViewModel(
                phaseGroup.Key,
                first.PhaseName,
                _strings.Get($"Software.PhaseHint.{phaseGroup.Key}"),
                (selected, total) => _strings.Format("Software.SelectedCountFormat", new object?[] { selected, total }))
            {
                IsExpanded = Groups.Count == 0
            };
            foreach (var item in phaseGroup)
            {
                group.Items.Add(item);
            }

            group.RefreshSummary();
            Groups.Add(group);
        }
    }

    private void RefreshSelectionSummary()
    {
        foreach (var group in Groups)
        {
            group.RefreshSummary();
        }

        SummaryText = _strings.Format(
            "Software.OverallSummaryFormat",
            new object?[] { Items.Count(item => item.IsSelected), Items.Count });
    }

    private void AutoSelectDependents(string triggerId)
    {
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var item in Items)
            {
                if (item.IsSelected)
                {
                    continue;
                }

                if (item.AutoSelectWith.Contains(triggerId, StringComparer.Ordinal)
                    || Items.Any(selected => selected.IsSelected && selected.DependsOn.Contains(item.Id, StringComparer.Ordinal)))
                {
                    item.SetSelectedSilently(true);
                    _autoSelected.Add(item.Id);
                    changed = true;
                }
            }
        }
    }

    private void CleanupAutoSelected()
    {
        var needed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in Items.Where(item => item.IsSelected && !_autoSelected.Contains(item.Id)))
        {
            needed.Add(item.Id);
        }

        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var item in Items)
            {
                if (needed.Contains(item.Id))
                {
                    continue;
                }

                var triggered = item.AutoSelectWith.Any(trigger => Items.Any(source => source.Id == trigger && source.IsSelected));
                var required = Items.Any(selected => selected.IsSelected && selected.DependsOn.Contains(item.Id, StringComparer.Ordinal));
                if ((triggered || required) && item.IsSelected)
                {
                    needed.Add(item.Id);
                    changed = true;
                }
            }
        }

        foreach (var id in _autoSelected.Where(id => !needed.Contains(id)).ToList())
        {
            var item = Items.FirstOrDefault(candidate => candidate.Id == id);
            item?.SetSelectedSilently(false);
            _autoSelected.Remove(id);
        }
    }

    private string FormatPlan(SoftwareInstallPlan plan)
    {
        var builder = new StringBuilder();
        builder.AppendLine(plan.Message);
        foreach (var warning in plan.Warnings)
        {
            builder.AppendLine(_strings.Format("Software.WarningPrefix", warning));
        }

        foreach (var step in plan.Steps)
        {
            builder.Append('[')
                .Append(step.PhaseName)
                .Append("] ")
                .Append(step.Name)
                .Append(" — ")
                .Append(step.Action switch
                {
                    "manual" => _strings.Get("Software.ActionManual"),
                    "manualImport" => _strings.Get("Software.ActionManualImport"),
                    "command" => _strings.Get("Software.ActionCommand"),
                    _ => _strings.Get("Software.ActionDownload")
                })
                .Append(" | ")
                .Append(step.SourceSummary);
            if (!string.IsNullOrWhiteSpace(step.Note))
            {
                builder.Append(" | ").Append(step.Note);
            }

            builder.AppendLine();
        }

        return builder.ToString().TrimEnd();
    }

    private static string FormatResult(SoftwareInstallResult result)
    {
        var builder = new StringBuilder();
        builder.AppendLine(result.Message);
        foreach (var step in result.Steps)
        {
            builder.Append(step.Succeeded ? "✓ " : "✗ ")
                .Append(step.Name)
                .Append('：')
                .AppendLine(step.Message);
        }

        return builder.ToString().TrimEnd();
    }}
