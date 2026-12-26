using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Deployment;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DesktopOps.App.ViewModels;

/// <summary>执行终端日志级别（决定 kitty 调色板着色）。</summary>
public enum ExecutionLogLevel
{
    /// <summary>普通信息。</summary>
    Info,

    /// <summary>命令回显或命令执行结果。</summary>
    Command,

    /// <summary>成功。</summary>
    Success,

    /// <summary>警示。</summary>
    Warning,

    /// <summary>错误。</summary>
    Error,

    /// <summary>命令输出回显。</summary>
    Echo
}

/// <summary>执行步骤状态。</summary>
public enum ExecutionStepState
{
    /// <summary>尚未执行。</summary>
    Pending,

    /// <summary>正在执行。</summary>
    Active,

    /// <summary>已完成。</summary>
    Done,

    /// <summary>失败。</summary>
    Failed
}

/// <summary>执行中心终端日志行。</summary>
public sealed class ExecutionLogLineViewModel
{
    private static readonly SolidColorBrush InfoBrush = new(Color.FromArgb(0xFF, 0xDD, 0xDD, 0xDD));
    private static readonly SolidColorBrush CommandBrush = new(Color.FromArgb(0xFF, 0x0D, 0xCD, 0xCD));
    private static readonly SolidColorBrush SuccessBrush = new(Color.FromArgb(0xFF, 0x19, 0xCB, 0x00));
    private static readonly SolidColorBrush WarningBrush = new(Color.FromArgb(0xFF, 0xCE, 0xCB, 0x00));
    private static readonly SolidColorBrush ErrorBrush = new(Color.FromArgb(0xFF, 0xFF, 0x6B, 0x6B));
    private static readonly SolidColorBrush EchoBrush = new(Color.FromArgb(0xFF, 0x9A, 0x9A, 0x9A));

    /// <summary>创建终端日志行。</summary>
    /// <param name="timestamp">时间戳。</param>
    /// <param name="level">日志级别。</param>
    /// <param name="text">行文本。</param>
    public ExecutionLogLineViewModel(DateTimeOffset timestamp, ExecutionLogLevel level, string text)
    {
        Text = "[" + timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "] " + text;
        Foreground = level switch
        {
            ExecutionLogLevel.Command => CommandBrush,
            ExecutionLogLevel.Success => SuccessBrush,
            ExecutionLogLevel.Warning => WarningBrush,
            ExecutionLogLevel.Error => ErrorBrush,
            ExecutionLogLevel.Echo => EchoBrush,
            _ => InfoBrush
        };
    }

    /// <summary>完整行文本（含时间戳）。</summary>
    public string Text { get; }

    /// <summary>按级别取色的画笔。</summary>
    public Brush Foreground { get; }
}

/// <summary>执行中心步骤行。</summary>
public sealed partial class ExecutionStepViewModel : ObservableObject
{
    private readonly StringResources _strings;

    /// <summary>创建执行步骤行。</summary>
    /// <param name="strings">资源文案。</param>
    /// <param name="index">步骤序号（从 1 开始）。</param>
    /// <param name="title">步骤名称。</param>
    public ExecutionStepViewModel(StringResources strings, int index, string title)
    {
        _strings = strings;
        Index = index;
        Title = title;
    }

    /// <summary>步骤序号。</summary>
    public int Index { get; }

    /// <summary>步骤名称。</summary>
    public string Title { get; }

    /// <summary>状态标记字形。</summary>
    public string MarkerGlyph => State switch
    {
        ExecutionStepState.Done => "✓",
        ExecutionStepState.Active => "●",
        ExecutionStepState.Failed => "✕",
        _ => "○"
    };

    /// <summary>状态文案。</summary>
    public string StateText => State switch
    {
        ExecutionStepState.Done => _strings.Get("DeployCenter.StepDone"),
        ExecutionStepState.Active => _strings.Get("DeployCenter.StepActive"),
        ExecutionStepState.Failed => _strings.Get("DeployCenter.StepFailed"),
        _ => _strings.Get("DeployCenter.StepPending")
    };

    /// <summary>未开始步骤的弱化透明度。</summary>
    public double RowOpacity => State == ExecutionStepState.Pending ? 0.55 : 1.0;

    /// <summary>当前步骤状态。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MarkerGlyph))]
    [NotifyPropertyChangedFor(nameof(StateText))]
    [NotifyPropertyChangedFor(nameof(RowOpacity))]
    public partial ExecutionStepState State { get; set; }
}

/// <summary>执行中心运行状态：把闭环部署的阶段推进映射为进度条、步骤清单与 kitty 终端日志。</summary>
public sealed partial class ExecutionCenterViewModel : ObservableObject
{
    private const int TerminalCapacity = 1500;
    private readonly PeDeployViewModel _pe;
    private readonly ObservableLogStore _logStore;
    private readonly StringResources _strings;

    /// <summary>创建执行中心运行状态视图模型。</summary>
    /// <param name="pe">闭环部署视图模型。</param>
    /// <param name="logStore">结构化日志实时集合（命令回显来源）。</param>
    /// <param name="strings">资源文案。</param>
    public ExecutionCenterViewModel(
        PeDeployViewModel pe,
        ObservableLogStore logStore,
        StringResources strings)
    {
        ArgumentNullException.ThrowIfNull(pe);
        ArgumentNullException.ThrowIfNull(logStore);
        ArgumentNullException.ThrowIfNull(strings);
        _pe = pe;
        _logStore = logStore;
        _strings = strings;
        Steps =
        [
            new(strings, 1, strings.Get("DeployCenter.Step1")),
            new(strings, 2, strings.Get("DeployCenter.Step2")),
            new(strings, 3, strings.Get("DeployCenter.Step3")),
            new(strings, 4, strings.Get("DeployCenter.Step4")),
            new(strings, 5, strings.Get("DeployCenter.Step5")),
            new(strings, 6, strings.Get("DeployCenter.Step6")),
            new(strings, 7, strings.Get("DeployCenter.Step7")),
            new(strings, 8, strings.Get("DeployCenter.Step8"))
        ];
        ProgressText = strings.Format("DeployCenter.RunPercent", 0);
        RunStatusText = strings.Get("DeployCenter.RunStatusIdle");
        CurrentStepText = strings.Get("DeployCenter.RunIdle");
        TerminalLines.Add(new ExecutionLogLineViewModel(DateTimeOffset.Now, ExecutionLogLevel.Info, strings.Get("DeployCenter.TerminalReady")));
        _pe.PropertyChanged += OnPePropertyChanged;
        _pe.LogEmitted += OnPeLogEmitted;
        ((INotifyCollectionChanged)_logStore.Entries).CollectionChanged += OnLogEntriesChanged;
        Refresh();
    }

    /// <summary>执行步骤清单（1-8）。</summary>
    public ObservableCollection<ExecutionStepViewModel> Steps { get; }

    /// <summary>终端日志行（kitty 样式渲染）。</summary>
    public ObservableCollection<ExecutionLogLineViewModel> TerminalLines { get; } = [];

    /// <summary>进度条数值（0-100）。</summary>
    [ObservableProperty]
    public partial double ProgressValue { get; set; }

    /// <summary>百分比文案。</summary>
    [ObservableProperty]
    public partial string ProgressText { get; set; }

    /// <summary>当前执行到哪一步的文案。</summary>
    [ObservableProperty]
    public partial string CurrentStepText { get; set; }

    /// <summary>整体运行状态文案。</summary>
    [ObservableProperty]
    public partial string RunStatusText { get; set; }

    /// <summary>是否正在执行（用于进度条脉动）。</summary>
    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    /// <summary>进度条是否处于不确定态（已开始但尚无具体百分比）。</summary>
    [ObservableProperty]
    public partial bool IsIndeterminate { get; set; }

    /// <summary>终端全量文本（供复制）。</summary>
    public string TerminalText => string.Join(Environment.NewLine, TerminalLines.Select(line => line.Text));

    private void OnPePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PeDeployViewModel.RunProgress)
            or nameof(PeDeployViewModel.RunStepIndex)
            or nameof(PeDeployViewModel.LoopState)
            or nameof(PeDeployViewModel.LoopStage)
            or nameof(PeDeployViewModel.CenterState))
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        var loop = _pe.LoopState;
        var center = _pe.CenterState;
        var awaitingConfirm = loop == ClosedLoopState.Running && _pe.LoopStage == ClosedLoopStage.AwaitingConfirm;
        var currentIndex = 0;
        var progress = 0.0;
        var allDone = false;

        switch (loop)
        {
            case ClosedLoopState.Running:
                currentIndex = Math.Clamp(_pe.RunStepIndex, 1, Steps.Count);
                progress = Math.Clamp(_pe.RunProgress, 0, 100);
                break;
            case ClosedLoopState.RebootPending:
                currentIndex = Steps.Count;
                progress = 100;
                allDone = true;
                break;
            case ClosedLoopState.Failed:
                currentIndex = Math.Clamp(_pe.RunStepIndex, 1, Steps.Count);
                progress = Math.Clamp(_pe.RunProgress, 0, 100);
                break;
            default:
                switch (center)
                {
                    case DeploymentCenterState.Prepared:
                        currentIndex = 6;
                        progress = 75;
                        break;
                    case DeploymentCenterState.BootRegistered:
                        currentIndex = Steps.Count;
                        progress = 90;
                        break;
                    case DeploymentCenterState.Completed:
                        currentIndex = Steps.Count;
                        progress = 100;
                        allDone = true;
                        break;
                    case DeploymentCenterState.Failed:
                        currentIndex = 1;
                        progress = 0;
                        break;
                }

                break;
        }

        foreach (var step in Steps)
        {
            if (allDone || loop == ClosedLoopState.RebootPending)
            {
                step.State = ExecutionStepState.Done;
            }
            else if (loop == ClosedLoopState.Failed && step.Index == currentIndex)
            {
                step.State = ExecutionStepState.Failed;
            }
            else if (currentIndex > 0 && step.Index == currentIndex)
            {
                step.State = loop == ClosedLoopState.Failed ? ExecutionStepState.Failed : ExecutionStepState.Active;
            }
            else if (step.Index < currentIndex)
            {
                step.State = ExecutionStepState.Done;
            }
            else
            {
                step.State = ExecutionStepState.Pending;
            }
        }

        ProgressValue = progress;
        ProgressText = _strings.Format("DeployCenter.RunPercent", (int)Math.Round(progress));
        CurrentStepText = currentIndex == 0
            ? _strings.Get("DeployCenter.RunIdle")
            : _strings.Format("DeployCenter.RunStepFormat", currentIndex, Steps.Count, Steps[currentIndex - 1].Title);
        RunStatusText = loop switch
        {
            ClosedLoopState.Running when awaitingConfirm => _strings.Get("DeployCenter.RunStatusAwaitingConfirm"),
            ClosedLoopState.Running => _strings.Get("DeployCenter.RunStatusRunning"),
            ClosedLoopState.RebootPending => _strings.Get("DeployCenter.RunStatusRebootPending"),
            ClosedLoopState.Failed => _strings.Get("DeployCenter.RunStatusFailed"),
            _ => center switch
            {
                DeploymentCenterState.Completed => _strings.Get("DeployCenter.RunStatusCompleted"),
                DeploymentCenterState.Failed => _strings.Get("DeployCenter.RunStatusFailed"),
                DeploymentCenterState.BootRegistered => _strings.Get("DeployCenter.RunStatusAwaitingReboot"),
                DeploymentCenterState.Prepared => _strings.Get("DeployCenter.RunStatusAwaitingConfirm"),
                _ => _strings.Get("DeployCenter.RunStatusIdle")
            }
        };
        IsRunning = loop == ClosedLoopState.Running && !awaitingConfirm;
        IsIndeterminate = loop == ClosedLoopState.Running && progress <= 0;
    }

    private void OnPeLogEmitted(ExecutionLogLevel level, string text)
    {
        Append(new ExecutionLogLineViewModel(DateTimeOffset.Now, level, text));
    }

    private void OnLogEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is null)
        {
            return;
        }

        foreach (var entry in e.NewItems.OfType<LogEntry>())
        {
            if (entry.Message == "process.started")
            {
                var command = ReadProperty(entry, "command");
                if (!string.IsNullOrWhiteSpace(command))
                {
                    Append(new ExecutionLogLineViewModel(entry.Timestamp, ExecutionLogLevel.Command, "$ " + command));
                }
            }
            else if (entry.Message == "process.completed")
            {
                AppendCompletedProcess(entry);
            }
        }
    }

    private void AppendCompletedProcess(LogEntry entry)
    {
        var exitCode = ReadProperty(entry, "exitCode") ?? "?";
        var duration = ReadProperty(entry, "durationMs");
        var timedOut = string.Equals(ReadProperty(entry, "timedOut"), "True", StringComparison.OrdinalIgnoreCase);
        var durationText = double.TryParse(duration, NumberStyles.Float, CultureInfo.InvariantCulture, out var ms)
            ? ms.ToString("0", CultureInfo.InvariantCulture)
            : (duration ?? "?");
        var success = exitCode == "0" && !timedOut;
        var summary = _strings.Format(
            timedOut ? "DeployCenter.TerminalExitTimeout" : "DeployCenter.TerminalExit",
            exitCode,
            durationText);
        Append(new ExecutionLogLineViewModel(
            entry.Timestamp,
            success ? ExecutionLogLevel.Success : ExecutionLogLevel.Warning,
            summary));

        var output = ReadProperty(entry, "output");
        if (!string.IsNullOrWhiteSpace(output))
        {
            foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                Append(new ExecutionLogLineViewModel(
                    entry.Timestamp,
                    ExecutionLogLevel.Echo,
                    "  " + line.TrimEnd()));
            }
        }

        var errorOutput = ReadProperty(entry, "errorOutput");
        if (!string.IsNullOrWhiteSpace(errorOutput))
        {
            foreach (var line in errorOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                Append(new ExecutionLogLineViewModel(
                    entry.Timestamp,
                    ExecutionLogLevel.Warning,
                    "  ! " + line.TrimEnd()));
            }
        }
    }

    private static string? ReadProperty(LogEntry entry, string key)
        => entry.Properties is not null && entry.Properties.TryGetValue(key, out var value)
            ? Convert.ToString(value, CultureInfo.InvariantCulture)
            : null;

    private void Append(ExecutionLogLineViewModel line)
    {
        TerminalLines.Add(line);
        while (TerminalLines.Count > TerminalCapacity)
        {
            TerminalLines.RemoveAt(0);
        }
    }
}
