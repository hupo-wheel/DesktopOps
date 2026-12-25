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
    }

    public ToolDescriptor Model { get; }

    public string Id => Model.Id;

    public string Name => Model.Name;

    public string Description => Model.Description;

    public string Kind => Model.Kind;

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultVisibility))]
    public partial string ResultText { get; set; } = string.Empty;

    public Visibility ResultVisibility
        => string.IsNullOrWhiteSpace(ResultText) ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>小工具页状态模型：读取清单、展示内置 Python 状态并执行选中的小工具。</summary>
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

    /// <summary>读取小工具清单与内置 Python 状态并刷新列表。</summary>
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

    /// <summary>执行指定小工具并写入结果文案。</summary>
    public async Task ExecuteAsync(ToolItemViewModel item, CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        item.ResultText = _strings.Get("Tools.RunningMessage");
        try
        {
            var result = await _tools.ExecuteAsync(
                new ToolExecutionRequest(item.Id, DryRun: false, Confirmed: true),
                null,
                cancellationToken);
            var prefix = result.Succeeded
                ? _strings.Get("Tools.ResultSuccessPrefix")
                : _strings.Get("Tools.ResultFailurePrefix");
            item.ResultText = prefix + result.Message;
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

    private void RefreshCollectionState()
    {
        SummaryText = _strings.Format("Tools.SummaryFormat", Items.Count);
        OnPropertyChanged(nameof(EmptyVisibility));
        OnPropertyChanged(nameof(ItemsVisibility));
    }
}
