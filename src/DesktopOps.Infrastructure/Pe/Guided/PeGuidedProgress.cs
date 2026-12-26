using System.Diagnostics;
using System.Globalization;
using System.Text;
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

    /// <summary>整次部署结束；只有成功才把进度补到 100%。</summary>
    void Finish(bool succeeded, bool blocked);

    /// <summary>终止当前未换行的临时进度行（异常/取消时调用）。</summary>
    void Abort();
}

/// <summary>部署阶段进度快照。</summary>
public sealed record DeploymentStageSnapshot(
    int StageNumber,
    int StageCount,
    int CompletedStages,
    int Percent,
    string StageKey,
    bool Succeeded);

/// <summary>按既有部署阶段顺序推进的纯进度模型。</summary>
public sealed class DeploymentStageProgress
{
    private static readonly string[] WorkStages = DeploymentProgressDefaults.Stages
        .Where(stage => !string.Equals(stage, "done", StringComparison.Ordinal))
        .ToArray();

    // 与 DeploymentProgressDefaults.Stages（不含 done）一一对应；应用映像为主要耗时阶段。
    private static readonly int[] StageWeights = [5, 5, 75, 3, 2, 3, 3, 4];

    private static readonly Dictionary<string, int> StepStages = BuildStepStages();

    private int _currentStage = -1;
    private int _completedStages;
    private double _activeStageFraction;
    private bool _succeeded;

    /// <summary>实际工作阶段数（不含 done）。</summary>
    public static int StageCount => WorkStages.Length;

    /// <summary>标记步骤开始：推进到所属阶段，并结算此前阶段。</summary>
    public void Begin(string stepId)
    {
        if (!StepStages.TryGetValue(stepId, out var stage))
        {
            return;
        }

        AdvanceTo(stage);
        _completedStages = Math.Max(_completedStages, Math.Min(stage, StageCount));
    }

    /// <summary>步骤内进度：记录当前阶段的完成比例，只会递增。</summary>
    public void Detail(string stepId, double percent)
    {
        if (!StepStages.TryGetValue(stepId, out var stage)
            || stage != _currentStage
            || double.IsNaN(percent)
            || double.IsInfinity(percent))
        {
            return;
        }

        _activeStageFraction = Math.Max(_activeStageFraction, Math.Clamp(percent / 100, 0, 1));
    }

    /// <summary>标记步骤结束；成功或跳过才把所属阶段计入完成。</summary>
    public void Complete(string stepId, bool countsAsDone)
    {
        if (!StepStages.TryGetValue(stepId, out var stage))
        {
            return;
        }

        AdvanceTo(stage);
        if (countsAsDone)
        {
            var completed = Math.Min(stage + 1, StageCount);
            if (completed > _completedStages)
            {
                _completedStages = completed;
                _activeStageFraction = 0;
            }
        }
    }

    /// <summary>整次部署成功：补满进度。</summary>
    public void Succeed()
    {
        _succeeded = true;
        _currentStage = StageCount - 1;
        _completedStages = StageCount;
    }

    /// <summary>取当前只读快照。</summary>
    public DeploymentStageSnapshot Snapshot()
    {
        var stage = Math.Clamp(_currentStage, 0, StageCount - 1);
        var completed = Math.Clamp(_completedStages, 0, StageCount);
        var percent = _succeeded ? 100 : ComputePercent(stage, completed);
        return new DeploymentStageSnapshot(
            _succeeded ? StageCount : stage + 1,
            StageCount,
            completed,
            percent,
            WorkStages[stage],
            _succeeded);
    }

    private int ComputePercent(int currentStage, int completedStages)
    {
        double percent = 0;
        for (var index = 0; index < completedStages && index < StageWeights.Length; index++)
        {
            percent += StageWeights[index];
        }

        if (currentStage >= completedStages && currentStage < StageWeights.Length)
        {
            percent += StageWeights[currentStage] * _activeStageFraction;
        }

        return Math.Min(99, (int)Math.Round(percent, MidpointRounding.AwayFromZero));
    }

    private void AdvanceTo(int stage)
    {
        if (stage > _currentStage)
        {
            _currentStage = stage;
            _activeStageFraction = 0;
        }
    }

    private static Dictionary<string, int> BuildStepStages()
    {
        if (StageWeights.Length != WorkStages.Length || StageWeights.Sum() != 100)
        {
            throw new InvalidOperationException("部署阶段权重数量或总和错误。");
        }

        var stepToStageKey = new (string StepId, string StageKey)[]
        {
            ("G01.preflight-pe", "preflight"),
            ("G02.preflight-elevation", "preflight"),
            ("G03.preflight-tokens", "preflight"),
            ("G04.preflight-media", "preflight"),
            ("D00.firmware", "preflight"),
            ("D01.wpeinit", "preflight"),
            ("D02.share", "preflight"),
            ("D03.assign-letters", "preflight"),
            ("D04.env-check", "preflight"),
            ("D05.elevation-check", "preflight"),
            ("D06.confirm-tokens", "preflight"),
            ("D07.verify-layout", "preflight"),
            ("D08a.copy-image", "format"),
            ("D08.format", "format"),
            ("D09.apply-image", "apply-image"),
            ("D09b.drivers", "drivers"),
            ("D09c.packages", "packages"),
            ("D09e.clear-esp-bcd", "bcdboot"),
            ("D10.bcdboot", "bcdboot"),
            ("D11.feature", "feature"),
            ("D12.unattend", "unattend")
        };

        var result = new Dictionary<string, int>(stepToStageKey.Length, StringComparer.Ordinal);
        foreach (var (stepId, stageKey) in stepToStageKey)
        {
            var index = Array.IndexOf(WorkStages, stageKey);
            if (index < 0)
            {
                throw new InvalidOperationException("进度阶段不存在：" + stageKey);
            }

            result.Add(stepId, index);
        }

        return result;
    }
}

/// <summary>Pacman 风格的终端进度渲染器。</summary>
public sealed class PeGuidedProgressPresenter : IPeGuidedProgress, IDisposable
{
    private const int MaxBarWidth = 24;
    private const int MinBarWidth = 10;
    private const int FallbackWidth = 79;

    private readonly Action<string> _write;
    private readonly Func<int>? _getWindowWidth;
    private readonly bool _interactive;
    private readonly TimeSpan _refreshInterval;
    private readonly DeploymentStageProgress _progress = new();
    private readonly object _sync = new();
    private int _lineWidth;
    private bool _lineOpen;
    private string? _runningStepId;
    private string? _runningTitle;
    private double _stepPercent;
    private bool _detailMeasured;
    private Stopwatch? _stepWatch;
    private Timer? _timer;

    /// <summary>创建渲染器。</summary>
    /// <param name="write">原始文本写入（不自动换行）。</param>
    /// <param name="getWindowWidth">窗口列数读取（可空；失败时按 79 列）。</param>
    /// <param name="interactive">是否允许用 CR 原地刷新。</param>
    /// <param name="refreshInterval">实时刷新间隔；零或无限表示禁用定时刷新。</param>
    public PeGuidedProgressPresenter(
        Action<string> write,
        Func<int>? getWindowWidth = null,
        bool interactive = true,
        TimeSpan? refreshInterval = null)
    {
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _getWindowWidth = getWindowWidth;
        _interactive = interactive;
        _refreshInterval = refreshInterval ?? TimeSpan.FromMilliseconds(500);
    }

    /// <inheritdoc />
    public void StepStarted(string stepId, string title)
    {
        lock (_sync)
        {
            _progress.Begin(stepId);
            _runningStepId = stepId;
            _runningTitle = title;
            _stepPercent = 0;
            _detailMeasured = false;
            _stepWatch = Stopwatch.StartNew();
            if (!_interactive)
            {
                return;
            }

            if (_refreshInterval > TimeSpan.Zero)
            {
                _timer?.Dispose();
                _timer = new Timer(_ => RefreshElapsed(), null, _refreshInterval, _refreshInterval);
            }

            UpdateRunningLine();
        }
    }

    /// <inheritdoc />
    public void StepDetail(StageStepProgress progress)
    {
        lock (_sync)
        {
            if (!string.Equals(progress.StepId, _runningStepId, StringComparison.Ordinal))
            {
                return;
            }

            _detailMeasured = true;
            _stepPercent = Math.Max(_stepPercent, Math.Clamp(progress.Percent, 0, 100));
            _progress.Detail(progress.StepId, _stepPercent);
            if (_interactive)
            {
                UpdateRunningLine();
            }
        }
    }

    /// <inheritdoc />
    public void StepCompleted(StageStepResult result)
    {
        lock (_sync)
        {
            var counts = result.Outcome is StageStepOutcome.Executed or StageStepOutcome.Skipped;
            _progress.Complete(result.StepId, counts);
            _stepWatch?.Stop();
            _stepWatch = null;
            _timer?.Dispose();
            _timer = null;
            _runningStepId = null;
            _runningTitle = null;
            _stepPercent = 0;
            _detailMeasured = false;
            var outcome = result.Outcome switch
            {
                StageStepOutcome.Executed => "完成",
                StageStepOutcome.Skipped => "跳过",
                StageStepOutcome.Planned => "计划",
                StageStepOutcome.NotEvaluated => "待复核",
                StageStepOutcome.Blocked => "阻断",
                _ => "失败"
            };
            var line = FormatLine(
                "[" + outcome + "] ",
                result.Title,
                "（" + result.StepId + "）",
                _progress.Snapshot());

            if (_interactive)
            {
                WriteInPlace(line, newline: true);
            }
            else
            {
                _write(line + Environment.NewLine);
            }
        }
    }

    /// <inheritdoc />
    public void Finish(bool succeeded, bool blocked)
    {
        lock (_sync)
        {
            if (succeeded)
            {
                _progress.Succeed();
            }

            _stepWatch?.Stop();
            _stepWatch = null;
            _timer?.Dispose();
            _timer = null;
            _runningStepId = null;
            var label = succeeded ? "[完成] " : blocked ? "[阻断] " : "[失败] ";
            var text = succeeded ? "部署链执行完成" : blocked ? "部署链存在阻断" : "部署链执行失败";
            var line = FormatLine(label, text, string.Empty, _progress.Snapshot());
            if (_interactive)
            {
                WriteInPlace(line, newline: true);
            }
            else
            {
                _write(line + Environment.NewLine);
            }
        }
    }

    /// <inheritdoc />
    public void Abort()
    {
        lock (_sync)
        {
            _stepWatch?.Stop();
            _stepWatch = null;
            _timer?.Dispose();
            _timer = null;
            _runningStepId = null;
            if (!_interactive || !_lineOpen)
            {
                return;
            }

            _write(Environment.NewLine);
            _lineOpen = false;
            _lineWidth = 0;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_sync)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    internal void RefreshForTest() => RefreshElapsed();

    private void RefreshElapsed()
    {
        lock (_sync)
        {
            if (!_interactive || _runningStepId is null)
            {
                return;
            }

            if (!_detailMeasured)
            {
                _stepPercent = EstimateStepPercent();
                _progress.Detail(_runningStepId, _stepPercent);
            }

            UpdateRunningLine();
        }
    }

    private void UpdateRunningLine()
    {
        if (_runningStepId is null)
        {
            return;
        }

        var elapsed = _stepWatch?.Elapsed ?? TimeSpan.Zero;
        var elapsedText = string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}");
        var suffix = _detailMeasured
            ? string.Create(CultureInfo.InvariantCulture, $"  {_stepPercent:0.0}% | {elapsedText}")
            : string.Create(CultureInfo.InvariantCulture, $"  实时约 {Math.Round(_stepPercent):0}% | {elapsedText}");
        WriteInPlace(
            FormatLine("正在执行：", _runningTitle ?? string.Empty, suffix, _progress.Snapshot()),
            newline: false);
    }

    private double EstimateStepPercent()
    {
        var seconds = _stepWatch?.Elapsed.TotalSeconds ?? 0;
        var tau = _runningStepId switch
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
        return Math.Min(92, 92 * (1 - Math.Exp(-seconds / tau)));
    }

    private void WriteInPlace(string text, bool newline)
    {
        var width = DisplayWidth(text);
        var padded = text + new string(' ', Math.Max(0, _lineWidth - width));
        _write("\r" + padded + (newline ? Environment.NewLine : string.Empty));
        if (newline)
        {
            _lineOpen = false;
            _lineWidth = 0;
        }
        else
        {
            _lineOpen = true;
            _lineWidth = Math.Max(_lineWidth, width);
        }
    }

    private string FormatLine(string label, string body, string suffix, DeploymentStageSnapshot snapshot)
    {
        var maxWidth = ResolveLineWidth();
        var prefix = string.Create(
            CultureInfo.InvariantCulture,
            $"({snapshot.StageNumber}/{snapshot.StageCount}) ");
        var percent = snapshot.Percent.ToString(CultureInfo.InvariantCulture).PadLeft(3) + "%";
        var prefixWidth = DisplayWidth(prefix);
        var percentWidth = DisplayWidth(percent);
        var labelWidth = DisplayWidth(label);
        var suffixWidth = DisplayWidth(suffix);
        var bodyWidth = DisplayWidth(body);

        var statusWidth = prefixWidth + 3 + percentWidth + 2 + labelWidth + suffixWidth;
        var barWidth = MaxBarWidth;
        while (barWidth > MinBarWidth
            && statusWidth + barWidth + bodyWidth > maxWidth)
        {
            barWidth--;
        }

        while (barWidth > 0
            && statusWidth + barWidth + 4 > maxWidth)
        {
            barWidth--;
        }

        var fixedWidth = prefixWidth + barWidth + 3 + percentWidth + 2;
        var bodyCells = Math.Max(0, maxWidth - fixedWidth - labelWidth - suffixWidth);
        var fittedBody = TruncateToWidth(body, bodyCells);
        var filled = barWidth == 0 ? 0 : Math.Clamp(snapshot.CompletedStages * barWidth / snapshot.StageCount, 0, barWidth);
        var bar = "[" + new string('#', filled) + new string('-', barWidth - filled) + "] ";
        return prefix + bar + percent + "  " + label + fittedBody + suffix;
    }

    private int ResolveLineWidth()
    {
        if (_getWindowWidth is not null)
        {
            try
            {
                var windowWidth = _getWindowWidth();
                if (windowWidth > 1)
                {
                    return Math.Max(20, windowWidth - 1);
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

    private static string TruncateToWidth(string text, int maxWidth)
    {
        if (maxWidth <= 0 || string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        if (DisplayWidth(text) <= maxWidth)
        {
            return text;
        }

        const string Suffix = "...";
        var budget = maxWidth - Suffix.Length;
        if (budget <= 0)
        {
            return Suffix[..maxWidth];
        }

        var builder = new StringBuilder();
        var used = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var cells = RuneWidth(rune.Value);
            if (used + cells > budget)
            {
                break;
            }

            builder.Append(rune.ToString());
            used += cells;
        }

        return builder.Append(Suffix).ToString();
    }

    private static int DisplayWidth(string text)
    {
        var width = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            width += RuneWidth(rune.Value);
        }

        return width;
    }

    private static int RuneWidth(int codePoint)
    {
        if (codePoint == 0)
        {
            return 0;
        }

        if (codePoint < 32 || (codePoint >= 0x7F && codePoint < 0xA0))
        {
            return 0;
        }

        if ((codePoint >= 0x0300 && codePoint <= 0x036F)
            || (codePoint >= 0x1AB0 && codePoint <= 0x1AFF)
            || (codePoint >= 0x1DC0 && codePoint <= 0x1DFF)
            || (codePoint >= 0x20D0 && codePoint <= 0x20FF)
            || (codePoint >= 0xFE20 && codePoint <= 0xFE2F))
        {
            return 0;
        }

        return codePoint >= 0x1100 && (
            codePoint <= 0x115F
            || codePoint == 0x2329
            || codePoint == 0x232A
            || (codePoint >= 0x2E80 && codePoint <= 0xA4CF && codePoint != 0x303F)
            || (codePoint >= 0xAC00 && codePoint <= 0xD7A3)
            || (codePoint >= 0xF900 && codePoint <= 0xFAFF)
            || (codePoint >= 0xFE10 && codePoint <= 0xFE19)
            || (codePoint >= 0xFE30 && codePoint <= 0xFE6F)
            || (codePoint >= 0xFF00 && codePoint <= 0xFF60)
            || (codePoint >= 0xFFE0 && codePoint <= 0xFFE6)
            || (codePoint >= 0x1F300 && codePoint <= 0x1FAFF)
            || (codePoint >= 0x20000 && codePoint <= 0x3FFFD))
            ? 2
            : 1;
    }
}
