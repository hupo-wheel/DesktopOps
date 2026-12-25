using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Core.Cleanup;
using Microsoft.UI.Xaml;

namespace DesktopOps.App.ViewModels;

/// <summary>单个清理项的显示模型。</summary>
public sealed partial class CleanupItemViewModel : ObservableObject
{
    private readonly Action _onSelectionChanged;
    private readonly StringResources _strings;
    private bool _suppress;

    public CleanupItemViewModel(CleanupCategoryItem model, StringResources strings, Action onSelectionChanged)
    {
        Model = model;
        _strings = strings;
        _onSelectionChanged = onSelectionChanged;
        _suppress = true;
        IsSelected = model.DefaultSelected;
        _suppress = false;
        EstimatedText = DisplayFormat.Bytes(model.EstimatedBytes);
        ResultText = string.Empty;
    }

    public CleanupCategoryItem Model { get; }

    public string Id => Model.Id;

    public string Name => Model.Name;

    public string Description => Model.Description;

    public string RiskText => Model.RiskLevel switch
    {
        CleanupRiskLevel.Low => _strings.Get("Cleanup.RiskLow"),
        CleanupRiskLevel.Medium => _strings.Get("Cleanup.RiskMedium"),
        _ => _strings.Get("Cleanup.RiskHigh")
    };

    public Visibility ConfirmTagVisibility => Model.RequiresConfirmation ? Visibility.Visible : Visibility.Collapsed;

    public string RecoveryText => string.IsNullOrWhiteSpace(Model.RecoveryNote)
        ? string.Empty
        : _strings.Format("Cleanup.RecoveryFormat", Model.RecoveryNote);

    public Visibility RecoveryVisibility
        => string.IsNullOrWhiteSpace(RecoveryText) ? Visibility.Collapsed : Visibility.Visible;

    [ObservableProperty]
    public partial string EstimatedText { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultVisibility))]
    public partial string ResultText { get; set; }

    public Visibility ResultVisibility
        => string.IsNullOrWhiteSpace(ResultText) ? Visibility.Collapsed : Visibility.Visible;

    partial void OnIsSelectedChanged(bool value)
    {
        if (!_suppress)
        {
            _onSelectionChanged();
        }
    }
}

/// <summary>按来源分组的清理项列表。</summary>
public sealed partial class CleanupGroupViewModel : ObservableObject
{
    public CleanupGroupViewModel(string id, string name)
    {
        Id = id;
        Name = name;
        IsExpanded = true;
    }

    public string Id { get; }

    public string Name { get; }

    public ObservableCollection<CleanupItemViewModel> Items { get; } = [];

    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChevronGlyph))]
    [NotifyPropertyChangedFor(nameof(ExpandedVisibility))]
    public partial bool IsExpanded { get; set; }

    /// <summary>折叠/展开箭头。</summary>
    public string ChevronGlyph => IsExpanded ? "\uE70D" : "\uE76C";

    /// <summary>条目列表可见性。</summary>
    public Visibility ExpandedVisibility => IsExpanded ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>系统清理页状态模型：只读扫描 → 勾选 → 确认后执行（默认 dry-run 由服务层约束）。</summary>
public sealed partial class SystemCleanupViewModel : ObservableObject, IDisposable
{
    private readonly ISystemCleanupService _cleanup;
    private readonly StringResources _strings;
    private CancellationTokenSource? _cts;

    public SystemCleanupViewModel(ISystemCleanupService cleanup, StringResources strings)
    {
        _cleanup = cleanup;
        _strings = strings;
        StatusText = strings.Get("Cleanup.StatusInitial");
        SummaryText = string.Empty;
        ProgressText = strings.Get("Cleanup.ProgressInitial");
    }

    public ObservableCollection<CleanupGroupViewModel> Groups { get; } = [];

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    public partial string SummaryText { get; set; }

    [ObservableProperty]
    public partial double ProgressPercent { get; set; }

    [ObservableProperty]
    public partial string ProgressText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyPropertyChangedFor(nameof(CancelVisibility))]
    public partial bool IsBusy { get; set; }

    public bool IsNotBusy => !IsBusy;

    public Visibility CancelVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>当前勾选的清理项。</summary>
    public IReadOnlyList<CleanupItemViewModel> SelectedItems
        => Groups.SelectMany(group => group.Items).Where(item => item.IsSelected).ToList();

    /// <summary>只读扫描（首次进入页面时调用）。</summary>
    public Task LoadAsync(CancellationToken cancellationToken = default) => ScanAsync(cancellationToken);

    /// <summary>只读扫描可清理项并刷新分组列表。</summary>
    public async Task ScanAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _cleanup.ScanAsync(cancellationToken);
            Groups.Clear();
            foreach (var group in result.Items.GroupBy(item => (item.GroupId, item.GroupName)))
            {
                var groupName = string.IsNullOrWhiteSpace(group.Key.GroupName)
                    ? _strings.Get("Cleanup.DefaultGroupName")
                    : group.Key.GroupName;
                var viewModel = new CleanupGroupViewModel(group.Key.GroupId, groupName);
                foreach (var item in group)
                {
                    viewModel.Items.Add(new CleanupItemViewModel(item, _strings, RefreshSummaries));
                }

                Groups.Add(viewModel);
            }

            StatusText = result.Message;
            ProgressPercent = 0;
            ProgressText = _strings.Get("Cleanup.ProgressInitial");
            RefreshSummaries();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            StatusText = _strings.Format("Cleanup.ScanFailedFormat", exception.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>生成清理前的确认文案（勾选清单、预计释放量与不可恢复提醒）。</summary>
    public string BuildConfirmationText()
    {
        var selected = SelectedItems;
        var builder = new StringBuilder();
        builder.AppendLine(_strings.Format(
            "Cleanup.ConfirmBodyFormat",
            selected.Count,
            DisplayFormat.Bytes(selected.Sum(item => item.Model.EstimatedBytes))));
        foreach (var item in selected)
        {
            var suffix = item.Model.RequiresConfirmation
                ? "（" + _strings.Get("Cleanup.RequiresConfirmationTag") + "）"
                : string.Empty;
            builder.AppendLine("- " + item.Name + suffix);
        }

        builder.AppendLine();
        builder.Append(_strings.Get("Cleanup.ConfirmWarning"));
        return builder.ToString();
    }

    /// <summary>执行已勾选清理项；需二次确认项仅在本次确认后随请求显式传入。</summary>
    public async Task ExecuteSelectedAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var selected = SelectedItems;
        if (selected.Count == 0)
        {
            return;
        }

        IsBusy = true;
        _cts = new CancellationTokenSource();
        foreach (var item in Groups.SelectMany(group => group.Items))
        {
            item.ResultText = string.Empty;
        }

        ProgressPercent = 0;
        ProgressText = _strings.Get("Cleanup.ProgressRunning");
        try
        {
            var request = new CleanupRequest(
                selected.Select(item => item.Id).ToList(),
                DryRun: false,
                ConfirmedCategoryIds: selected
                    .Where(item => item.Model.RequiresConfirmation)
                    .Select(item => item.Id)
                    .ToList());
            var progress = new Progress<double>(value =>
            {
                ProgressPercent = Math.Clamp(value * 100d, 0, 100);
                ProgressText = _strings.Format("Cleanup.ProgressPercentFormat", (int)ProgressPercent);
            });
            var result = await _cleanup.ExecuteAsync(request, progress, _cts.Token);
            StatusText = result.Message;
            var byId = selected.ToDictionary(item => item.Id, StringComparer.Ordinal);
            foreach (var itemResult in result.Items)
            {
                if (!byId.TryGetValue(itemResult.CategoryId, out var item))
                {
                    continue;
                }

                var prefix = itemResult.Succeeded
                    ? _strings.Get("Cleanup.ResultSuccessPrefix")
                    : _strings.Get("Cleanup.ResultFailurePrefix");
                item.ResultText = prefix + itemResult.Message;
            }

            ProgressPercent = 100;
            ProgressText = _strings.Get("Cleanup.ProgressDone");
        }
        catch (OperationCanceledException)
        {
            StatusText = _strings.Get("Cleanup.CancelledMessage");
            ProgressText = _strings.Get("Cleanup.ProgressDone");
        }
        catch (Exception exception)
        {
            StatusText = _strings.Format("Cleanup.ExecuteFailedFormat", exception.Message);
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            IsBusy = false;
        }
    }

    /// <summary>请求取消正在执行的清理。</summary>
    public void Cancel() => _cts?.Cancel();

    /// <summary>释放取消源（页面卸载时调用）。</summary>
    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    private void RefreshSummaries()
    {
        var all = Groups.SelectMany(group => group.Items).ToList();
        foreach (var group in Groups)
        {
            group.SummaryText = _strings.Format(
                "Cleanup.GroupSummaryFormat",
                group.Items.Count(item => item.IsSelected),
                group.Items.Count);
        }

        var selected = all.Where(item => item.IsSelected).ToList();
        SummaryText = selected.Count == 0
            ? _strings.Get("Cleanup.NoSelectionSummary")
            : _strings.Format(
                "Cleanup.SelectionSummaryFormat",
                selected.Count,
                all.Count,
                DisplayFormat.Bytes(selected.Sum(item => item.Model.EstimatedBytes)));
    }
}
