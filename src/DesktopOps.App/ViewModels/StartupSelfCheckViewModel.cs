using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopOps.Core.Logging;
using DesktopOps.Core.SelfCheck;
using Microsoft.UI.Xaml;

namespace DesktopOps.App.ViewModels;

/// <summary>启动自检的 UI 状态。</summary>
public sealed partial class StartupSelfCheckViewModel : ObservableObject
{
    private readonly ISelfCheckService _selfCheckService;
    private readonly SelfCheckOptions _options;
    private readonly IStructuredLogger? _logger;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotRunning))]
    [NotifyPropertyChangedFor(nameof(ProgressVisibility))]
    [NotifyPropertyChangedFor(nameof(DeployReady))]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial string Summary { get; set; }

    [ObservableProperty]
    public partial string OverallText { get; set; }

    /// <summary>创建启动自检 UI 状态。</summary>
    /// <param name="selfCheckService">自检服务。</param>
    /// <param name="options">自检目录。</param>
    /// <param name="logger">日志器（可选）。</param>
    public StartupSelfCheckViewModel(
        ISelfCheckService selfCheckService,
        SelfCheckOptions options,
        IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(selfCheckService);
        ArgumentNullException.ThrowIfNull(options);
        _selfCheckService = selfCheckService;
        _options = options;
        _logger = logger;
        Summary = "正在等待启动自检。";
        OverallText = string.Empty;
    }

    /// <summary>自检项。</summary>
    public ObservableCollection<SelfCheckItemViewModel> Items { get; } = [];

    /// <summary>当前是否未运行。</summary>
    public bool IsNotRunning => !IsRunning;

    /// <summary>进度环可见性。</summary>
    public Visibility ProgressVisibility => IsRunning ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>是否满足进入部署的条件（自检完成且无失败项）。</summary>
    public bool DeployReady => !IsRunning && Items.All(item => item.Severity != SelfCheckSeverity.Fail);

    /// <summary>执行自检；并发调用会被忽略。</summary>
    /// <returns>执行任务。</returns>
    public async Task RunAsync()
    {
        if (IsRunning)
        {
            return;
        }

        IsRunning = true;
        Summary = "正在执行启动自检…";
        OverallText = string.Empty;

        try
        {
            var report = await _selfCheckService.RunAsync(_options, CancellationToken.None);
            Items.Clear();
            foreach (var item in report.Items)
            {
                Items.Add(new SelfCheckItemViewModel(item));
            }

            Summary = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                "自检完成：{0} 项通过，{1} 项警告，{2} 项失败。",
                report.PassCount,
                report.WarningCount,
                report.FailCount);
            OverallText = report.OverallSeverity switch
            {
                SelfCheckSeverity.Pass => "启动条件检查全部通过。",
                SelfCheckSeverity.Warning => "存在需要注意的项；本地/离线流程仍可继续。",
                _ => "存在失败项，请先修复后再执行部署。"
            };
        }
#pragma warning disable CA1031 // 自检失败必须显示在 UI，而不是让启动任务崩溃
        catch (Exception exception)
        {
            Items.Clear();
            Items.Add(new SelfCheckItemViewModel(new SelfCheckItem(
                "selfcheck-failed",
                "启动自检",
                SelfCheckSeverity.Fail,
                $"自检执行失败：{exception.Message}")));
            Summary = "启动自检未能完成。";
            OverallText = "存在失败项，请检查日志。";
            if (_logger is not null)
            {
                await _logger.LogAsync(
                    LogEntry.Create(
                        LogLevel.Error,
                        "selfcheck.failed",
                        properties: null,
                        exception: exception.Message),
                    CancellationToken.None);
            }
        }
#pragma warning restore CA1031
        finally
        {
            IsRunning = false;
            OnPropertyChanged(nameof(DeployReady));
        }
    }

    /// <summary>重新执行自检。</summary>
    /// <returns>执行任务。</returns>
    [RelayCommand]
    private Task RerunAsync() => RunAsync();
}
