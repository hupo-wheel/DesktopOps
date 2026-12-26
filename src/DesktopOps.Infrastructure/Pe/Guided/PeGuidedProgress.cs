using DesktopOps.Infrastructure.Deployment;

namespace DesktopOps.Infrastructure.Pe.Guided;

/// <summary>PE 部署控制台进度输出（无控制台实现时由调用方省略）。</summary>
public interface IPeGuidedProgress
{
    /// <summary>步骤开始执行（在耗时动作之前调用）。</summary>
    void StepStarted(string stepId, string title);

    /// <summary>步骤内细粒度进度（如 DISM 应用映像百分比）。</summary>
    void StepDetail(StageStepProgress progress);

    /// <summary>步骤结束（含跳过/阻断/失败）。</summary>
    void StepCompleted(StageStepResult result);

    /// <summary>整次部署结束。</summary>
    void Finish(bool succeeded, bool blocked);

    /// <summary>终止当前未换行的临时进度行（异常/取消时调用）。</summary>
    void Abort();
}

/// <summary>步骤号到“阶段序号 + 动作词 + 目标”的映射。</summary>
internal static class PeGuidedStepCatalog
{
    /// <summary>固定阶段总数（preflight/format/apply-image/drivers/packages/bcdboot/feature/unattend）。</summary>
    public const int StageCount = 8;

    /// <summary>解析步骤显示信息；未知步骤回退到标题。</summary>
    /// <param name="stepId">步骤号。</param>
    /// <param name="title">步骤标题（未知步骤的回退文案）。</param>
    /// <returns>阶段序号（1-8）、动作词、目标名称。</returns>
    public static (int Stage, string Action, string Target) Resolve(string stepId, string title)
        => stepId switch
        {
            "G01.preflight-pe" => (1, "正在校验", "WinPE 环境"),
            "G02.preflight-elevation" => (1, "正在校验", "管理员权限"),
            "G03.preflight-tokens" => (1, "正在校验", "确认串"),
            "D00.firmware" => (1, "正在探测", "引导固件"),
            "D01.wpeinit" => (1, "正在初始化", "WinPE 网络"),
            "D02.share" => (1, "正在挂载", "部署共享"),
            "G04.preflight-media" => (1, "正在检测", "安装介质"),
            "D03.assign-letters" => (1, "正在分配", "盘符"),
            "D04.env-check" => (1, "正在校验", "WinPE 环境"),
            "D05.elevation-check" => (1, "正在校验", "管理员权限"),
            "D06.confirm-tokens" => (1, "正在校验", "确认串"),
            "D07.verify-layout" => (2, "正在复测", "磁盘布局"),
            "D08a.copy-image" => (2, "正在复制", "install 映像"),
            "D08.format" => (2, "正在格式化", "Windows 分区"),
            "D09.apply-image" => (3, "正在应用", "install 映像"),
            "D09b.drivers" => (4, "正在注入", "离线驱动"),
            "D09c.packages" => (5, "正在安装", "离线补丁"),
            "D09e.clear-esp-bcd" => (6, "正在清理", "ESP 旧 BCD"),
            "D10.bcdboot" => (6, "正在写入", "引导"),
            "D11.feature" => (7, "正在启用", "NetFx3"),
            "D12.unattend" => (8, "正在配置", "unattend.xml"),
            _ => (1, "正在执行", string.IsNullOrWhiteSpace(title) ? stepId : title.Trim())
        };
}

/// <summary>pacman ILoveCandy 风格的 PE 部署进度呈现器（Kitty 配色，200ms 原位刷新）。</summary>
public sealed class PeGuidedProgressPresenter : IPeGuidedProgress, IDisposable
{
    /// <summary>默认刷新间隔（与 pacman UPDATE_SPEED_MS 一致）。</summary>
    public static readonly TimeSpan DefaultRefreshInterval = TimeSpan.FromMilliseconds(200);

    private const int FallbackWidth = 80;

    private readonly Action<string> _write;
    private readonly Func<int>? _getWindowWidth;
    private readonly bool _interactive;
    private readonly TimeSpan _refreshInterval;
    private readonly TimeProvider _time;
    private readonly TerminalStyler _styler;
    private readonly object _sync = new();

    private string? _runningStepId;
    private string? _runningTitle;
    private int _stage = 1;
    private string _action = string.Empty;
    private string _target = string.Empty;
    private double _percent;
    private bool _measured;
    private long _stepStartedTimestamp;
    private bool _stepFinalized;
    private Timer? _timer;
    private bool _lineOpen;
    private int _lineWidth;
    private int _lastWidth;

    /// <summary>创建呈现器。</summary>
    /// <param name="write">原始文本写入（不自动换行）。</param>
    /// <param name="getWindowWidth">窗口列数读取（可空；每次重绘前重新读取，失败时按 80 列）。</param>
    /// <param name="interactive">是否允许用 \r 原地刷新。</param>
    /// <param name="refreshInterval">定时刷新间隔；零或负数表示禁用定时刷新（测试用）。</param>
    /// <param name="colorSupport">颜色能力（None 时输出纯文本图案）。</param>
    /// <param name="timeProvider">时间源（测试注入；缺省系统时钟）。</param>
    public PeGuidedProgressPresenter(
        Action<string> write,
        Func<int>? getWindowWidth = null,
        bool interactive = true,
        TimeSpan? refreshInterval = null,
        TerminalColorSupport colorSupport = TerminalColorSupport.None,
        TimeProvider? timeProvider = null)
    {
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _getWindowWidth = getWindowWidth;
        _interactive = interactive;
        _refreshInterval = refreshInterval ?? DefaultRefreshInterval;
        _styler = new TerminalStyler(colorSupport);
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public void StepStarted(string stepId, string title)
    {
        lock (_sync)
        {
            StopTimerLocked();
            _runningStepId = stepId;
            _runningTitle = title;
            var display = PeGuidedStepCatalog.Resolve(stepId, title);
            _stage = display.Stage;
            _action = display.Action;
            _target = display.Target;
            _percent = 0;
            _measured = false;
            _stepFinalized = false;
            _stepStartedTimestamp = _time.GetTimestamp();
            if (!_interactive)
            {
                return;
            }

            if (_refreshInterval > TimeSpan.Zero)
            {
                _timer = new Timer(_ => RefreshElapsed(), null, _refreshInterval, _refreshInterval);
            }

            WriteFrameLocked(newline: false);
        }
    }

    /// <inheritdoc />
    public void StepDetail(StageStepProgress progress)
    {
        lock (_sync)
        {
            if (_stepFinalized
                || !string.Equals(progress.StepId, _runningStepId, StringComparison.Ordinal))
            {
                return;
            }

            _measured = true;
            var value = double.IsFinite(progress.Percent)
                ? Math.Clamp(progress.Percent, 0, 100)
                : _percent;
            if (value > _percent)
            {
                _percent = value;
            }

            if (!_interactive)
            {
                return;
            }

            if (_percent >= 100)
            {
                FinalizeRunningLocked();
            }
            else
            {
                WriteFrameLocked(newline: false);
            }
        }
    }

    /// <inheritdoc />
    public void StepCompleted(StageStepResult result)
    {
        lock (_sync)
        {
            StopTimerLocked();
            var isRunning = string.Equals(result.StepId, _runningStepId, StringComparison.Ordinal);
            var display = PeGuidedStepCatalog.Resolve(result.StepId, result.Title);

            if (!_interactive)
            {
                var outcomeText = result.Outcome switch
                {
                    StageStepOutcome.Executed => "完成",
                    StageStepOutcome.Skipped => "跳过",
                    StageStepOutcome.Planned => "计划",
                    StageStepOutcome.NotEvaluated => "待复核",
                    StageStepOutcome.Blocked => "阻断",
                    _ => "失败"
                };
                _write("  [" + outcomeText + "] " + result.Title + "（" + result.StepId + "）" + Environment.NewLine);
                if (isRunning)
                {
                    ClearRunningLocked();
                }

                return;
            }

            if (result.Outcome is StageStepOutcome.Blocked or StageStepOutcome.Failed)
            {
                if (isRunning)
                {
                    if (!_stepFinalized)
                    {
                        // 冻结吃豆人与百分比，换行后输出红色错误摘要，不补到 100%。
                        WriteFrameLocked(newline: true);
                    }
                }
                else
                {
                    _stage = display.Stage;
                    _action = display.Action;
                    _target = display.Target;
                    _percent = 0;
                    _measured = true;
                    WriteFrameLocked(newline: true);
                }

                WriteFailureSummaryLocked(result);
                if (isRunning)
                {
                    ClearRunningLocked();
                }

                return;
            }

            if (isRunning)
            {
                if (!_stepFinalized)
                {
                    _percent = 100;
                    WriteFrameLocked(newline: true);
                    _stepFinalized = true;
                }

                ClearRunningLocked();
                return;
            }

            // 未触发 StepStarted 的步骤（如幂等跳过）：补一条 100% 完成行，作为该步骤的完成日志。
            _stage = display.Stage;
            _action = display.Action;
            _target = display.Target;
            _percent = 100;
            _measured = true;
            WriteFrameLocked(newline: true);
        }
    }

    /// <inheritdoc />
    public void Finish(bool succeeded, bool blocked)
    {
        lock (_sync)
        {
            StopTimerLocked();
            if (_interactive)
            {
                if (_lineOpen)
                {
                    _write(_styler.Reset + Environment.NewLine);
                    _lineOpen = false;
                    _lineWidth = 0;
                }

                var text = succeeded ? "部署链执行完成" : blocked ? "部署链存在阻断" : "部署链执行失败";
                var color = succeeded ? TerminalColor.BrightGreen : TerminalColor.BrightRed;
                var line = _styler.Style(":: ", TerminalColor.Cyan, bold: true)
                    + _styler.Style(text, color, bold: true)
                    + _styler.Reset;
                _write(line + Environment.NewLine);
            }
            else
            {
                var label = succeeded ? "[完成] " : blocked ? "[阻断] " : "[失败] ";
                var text = succeeded ? "部署链执行完成" : blocked ? "部署链存在阻断" : "部署链执行失败";
                _write(label + text + Environment.NewLine);
            }

            ClearRunningLocked();
        }
    }

    /// <inheritdoc />
    public void Abort()
    {
        lock (_sync)
        {
            StopTimerLocked();
            if (_interactive && _lineOpen)
            {
                _write(_styler.Reset + Environment.NewLine);
                _lineOpen = false;
                _lineWidth = 0;
            }

            ClearRunningLocked();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_sync)
        {
            StopTimerLocked();
        }
    }

    internal void RefreshForTest() => RefreshElapsed();

    internal static double EstimatePercent(string stepId, double seconds)
    {
        var tau = stepId switch
        {
            "D09.apply-image" => 120,
            "D08.format" => 12,
            "D08a.copy-image" => 15,
            "D09b.drivers" or "D09c.packages" => 20,
            "D10.bcdboot" => 8,
            "D11.feature" => 30,
            "D12.unattend" => 6,
            _ => 10
        };
        return Math.Min(92, 92 * (1 - Math.Exp(-Math.Max(0, seconds) / tau)));
    }

    private void RefreshElapsed()
    {
        lock (_sync)
        {
            if (!_interactive || _runningStepId is null || _stepFinalized)
            {
                return;
            }

            if (!_measured)
            {
                var seconds = _time.GetElapsedTime(_stepStartedTimestamp).TotalSeconds;
                var estimate = EstimatePercent(_runningStepId, seconds);
                if (estimate > _percent)
                {
                    _percent = Math.Min(99, estimate);
                }

                WriteFrameLocked(newline: false);
            }
            else if (ResolveWidth() != _lastWidth)
            {
                // 窗口缩放：保持当前百分比重新排版。
                WriteFrameLocked(newline: false);
            }
        }
    }

    private void FinalizeRunningLocked()
    {
        StopTimerLocked();
        _percent = 100;
        WriteFrameLocked(newline: true);
        _stepFinalized = true;
    }

    private void WriteFrameLocked(bool newline)
    {
        var width = ResolveWidth();
        _lastWidth = width;
        var line = PacmanCandyFormatter.Format(
            new PacmanCandyLineRequest(width, _stage, PeGuidedStepCatalog.StageCount, _action, _target, _percent),
            _styler);
        var visibleWidth = TerminalText.DisplayWidth(line);
        var pad = Math.Max(0, _lineWidth - visibleWidth);
        var frame = "\r" + line + new string(' ', pad);
        _write(frame);
        if (newline)
        {
            _write(_styler.Reset + Environment.NewLine);
            _lineOpen = false;
            _lineWidth = 0;
        }
        else
        {
            _lineOpen = true;
            _lineWidth = Math.Max(_lineWidth, visibleWidth);
        }
    }

    private void WriteFailureSummaryLocked(StageStepResult result)
    {
        var label = result.Outcome == StageStepOutcome.Blocked ? "[阻断] " : "[失败] ";
        var body = string.IsNullOrWhiteSpace(result.Message)
            ? result.Title
            : result.Title + "：" + result.Message;
        var line = _styler.Style(label, TerminalColor.BrightRed, bold: true)
            + _styler.Style(body, TerminalColor.BrightRed)
            + _styler.Style("（" + result.StepId + "）", TerminalColor.BrightBlack)
            + _styler.Reset;
        _write(line + Environment.NewLine);
        _lineOpen = false;
        _lineWidth = 0;
    }

    private int ResolveWidth()
    {
        if (_getWindowWidth is not null)
        {
            try
            {
                var windowWidth = _getWindowWidth();
                if (windowWidth > 0)
                {
                    return windowWidth;
                }
            }
            catch (IOException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        return FallbackWidth;
    }

    private void StopTimerLocked()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void ClearRunningLocked()
    {
        _runningStepId = null;
        _runningTitle = null;
        _percent = 0;
        _measured = false;
        _stepFinalized = false;
    }
}
