using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Core.Tools;
using Microsoft.UI.Xaml;

namespace DesktopOps.App.ViewModels;

/// <summary>单个小工具清单条目的显示模型。</summary>
public sealed partial class ToolItemViewModel : ObservableObject
{
    private readonly StringResources _strings;

    public ToolItemViewModel(ToolDescriptor model, StringResources strings)
    {
        Model = model;
        _strings = strings;
        StatusTag = string.Empty;
        StatusText = string.Empty;
    }

    public ToolDescriptor Model { get; }

    public string Id => Model.Id;

    public string Name => Model.Name;

    public string Description => Model.Description;

    public string Kind => Model.Kind;

    public string ActionLabel => string.IsNullOrWhiteSpace(Model.ActionLabel)
        ? _strings.Get("Tools.RunAction")
        : Model.ActionLabel;

    public string RiskText => Model.RiskLevel switch
    {
        ToolRiskLevel.Low => _strings.Get("Tools.RiskLow"),
        ToolRiskLevel.Medium => _strings.Get("Tools.RiskMedium"),
        _ => _strings.Get("Tools.RiskHigh")
    };

    public Visibility ConfirmTagVisibility => Model.RequiresConfirmation ? Visibility.Visible : Visibility.Collapsed;

    public string RecoveryText => string.IsNullOrWhiteSpace(Model.RecoveryNote)
        ? string.Empty
        : _strings.Format("Tools.RecoveryFormat", Model.RecoveryNote);

    public Visibility RecoveryVisibility
        => string.IsNullOrWhiteSpace(RecoveryText) ? Visibility.Collapsed : Visibility.Visible;

    public string MetaText
    {
        get
        {
            var parts = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(Model.Source))
            {
                parts.Add(_strings.Format("Tools.SourceFormat", Model.Source));
            }

            if (!string.IsNullOrWhiteSpace(Model.License))
            {
                parts.Add(_strings.Format("Tools.LicenseFormat", Model.License));
            }

            if (!string.IsNullOrWhiteSpace(Model.Version))
            {
                parts.Add(_strings.Format("Tools.VersionFormat", Model.Version));
            }

            return string.Join(_strings.Get("Tools.MetaSeparator"), parts);
        }
    }

    public Visibility MetaVisibility => string.IsNullOrWhiteSpace(MetaText) ? Visibility.Collapsed : Visibility.Visible;

    public bool HasHomepage => !string.IsNullOrWhiteSpace(Model.HomepageUrl);

    public Visibility HomepageVisibility => HasHomepage ? Visibility.Visible : Visibility.Collapsed;

    public string HomepageUrl => Model.HomepageUrl;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusVisibility))]
    [NotifyPropertyChangedFor(nameof(StatusIsError))]
    [NotifyPropertyChangedFor(nameof(StatusIsNormal))]
    public partial string StatusTag { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusTextVisibility))]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusIsNormal))]
    [NotifyPropertyChangedFor(nameof(StatusIsErrorVisibility))]
    public partial bool StatusIsError { get; set; }

    public Visibility StatusVisibility => string.IsNullOrWhiteSpace(StatusTag) ? Visibility.Collapsed : Visibility.Visible;

    public Visibility StatusTextVisibility => string.IsNullOrWhiteSpace(StatusText) ? Visibility.Collapsed : Visibility.Visible;

    public Visibility StatusIsNormal => StatusVisibility == Visibility.Visible && !StatusIsError ? Visibility.Visible : Visibility.Collapsed;

    public Visibility StatusIsErrorVisibility => StatusVisibility == Visibility.Visible && StatusIsError ? Visibility.Visible : Visibility.Collapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultVisibility))]
    public partial string ResultText { get; set; } = string.Empty;

    public Visibility ResultVisibility
        => string.IsNullOrWhiteSpace(ResultText) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>应用状态探测结果。</summary>
    public void ApplyStatus(ToolStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        StatusTag = status.Kind switch
        {
            ToolStatusKind.Installed => _strings.Get("Tools.StatusTagInstalled"),
            ToolStatusKind.NotInstalled => _strings.Get("Tools.StatusTagNotInstalled"),
            ToolStatusKind.Ready => _strings.Get("Tools.StatusTagReady"),
            ToolStatusKind.Conflict => _strings.Get("Tools.StatusTagConflict"),
            ToolStatusKind.Error => _strings.Get("Tools.StatusTagError"),
            _ => string.Empty
        };
        StatusIsError = status.Kind is ToolStatusKind.Conflict or ToolStatusKind.Error;
        StatusText = string.IsNullOrWhiteSpace(status.Message)
            ? string.Empty
            : _strings.Format("Tools.StatusFormat", status.Message);
    }
}

/// <summary>小工具页状态模型：读取清单与状态、展示内置 Python 状态并执行选中的小工具。</summary>
public sealed partial class ToolsViewModel : ObservableObject
{
    private readonly IToolService _tools;
    private readonly IPythonRuntime _python;
    private readonly StringResources _strings;

    public ToolsViewModel(IToolService tools, IPythonRuntime python, StringResources strings)
    {
        _tools = tools;
        _python = python;
        _strings = strings;
        StatusText = strings.Get("Tools.StatusInitial");
        PythonStatusText = strings.Get("Tools.PythonChecking");
    }

    public ObservableCollection<ToolItemViewModel> Items { get; } = [];

    public string EmptyTitle => _strings.Get("Tools.EmptyTitle");

    public string EmptyDescription => _strings.Get("Tools.EmptyDescription");

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PythonStatusText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyPropertyChangedFor(nameof(EmptyVisibility))]
    public partial bool IsBusy { get; set; }

    public bool IsNotBusy => !IsBusy;

    public Visibility EmptyVisibility => !IsBusy && Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ItemsVisibility => Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>读取小工具清单、逐项状态与内置 Python 状态并刷新列表。</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            try
            {
                var result = await _tools.ListAsync(cancellationToken);
                Items.Clear();
                foreach (var item in result.Items)
                {
                    Items.Add(new ToolItemViewModel(item, _strings));
                }

                StatusText = result.Message;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Items.Clear();
                StatusText = _strings.Format("Tools.LoadFailedFormat", exception.Message);
            }

            foreach (var item in Items)
            {
                await RefreshStatusAsync(item, cancellationToken);
            }

            try
            {
                var python = await _python.GetStatusAsync(cancellationToken);
                PythonStatusText = python.Available
                    ? _strings.Format("Tools.PythonStatusFormat", python.Version)
                    : _strings.Format("Tools.PythonUnavailableFormat", python.Message);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                PythonStatusText = _strings.Format("Tools.PythonUnavailableFormat", exception.Message);
            }
        }
        finally
        {
            RefreshCollectionState();
            IsBusy = false;
        }
    }

    /// <summary>生成执行前的确认文案。</summary>
    public string BuildConfirmationText(ToolItemViewModel item)
        => _strings.Format(
                "Tools.ConfirmBodyFormat",
                item.Name,
                item.Description,
                item.RiskText,
                item.Model.RecoveryNote ?? string.Empty)
            + "\n\n"
            + _strings.Get("Tools.ConfirmWarning");

    /// <summary>执行（或预演）指定小工具并写入结果文案；执行后刷新该项状态。</summary>
    public async Task ExecuteAsync(
        ToolItemViewModel item,
        IReadOnlyDictionary<string, string>? parameters = null,
        bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        item.ResultText = _strings.Get(dryRun ? "Tools.PreviewRunningMessage" : "Tools.RunningMessage");
        try
        {
            var request = new ToolExecutionRequest(item.Id, DryRun: dryRun, Confirmed: true)
            {
                Parameters = parameters
            };
            var result = await _tools.ExecuteAsync(request, null, cancellationToken);
            var prefix = result.Succeeded
                ? _strings.Get("Tools.ResultSuccessPrefix")
                : _strings.Get("Tools.ResultFailurePrefix");
            item.ResultText = prefix + result.Message;
            await RefreshStatusAsync(item, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            item.ResultText = _strings.Get("Tools.ResultFailurePrefix") + exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshStatusAsync(ToolItemViewModel item, CancellationToken cancellationToken)
    {
        try
        {
            item.ApplyStatus(await _tools.GetStatusAsync(item.Id, cancellationToken));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            item.ApplyStatus(new ToolStatus(ToolStatusKind.Error, exception.Message));
        }
    }

    private void RefreshCollectionState()
    {
        SummaryText = _strings.Format("Tools.SummaryFormat", Items.Count);
        OnPropertyChanged(nameof(EmptyVisibility));
        OnPropertyChanged(nameof(ItemsVisibility));
    }
}
