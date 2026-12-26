using System.Globalization;
using System.Text;
using DesktopOps.Infrastructure.Deployment;

namespace DesktopOps.Infrastructure.Pe.Guided;

/// <summary>PE 部署控制台进度输出（无控制台实现时由调用方省略）。</summary>
public interface IPeGuidedProgress
{
    /// <summary>步骤开始执行（在耗时动作之前调用）。</summary>
    void StepStarted(string stepId, string title);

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

    private static readonly Dictionary<string, int> StepStages = BuildStepStages();

    private int _currentStage = -1;
    private int _completedStages;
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
        _completedStages = Math.Max(_completedStages, Math.Min(stage, StageCount - 1));
    }

    /// <summary>标记步骤结束；成功或跳过才把所属阶段计入完成，且整次成功前最多到 7/8。</summary>
    public void Complete(string stepId, bool countsAsDone)
    {
        if (!StepStages.TryGetValue(stepId, out var stage))
        {
            return;
        }

        AdvanceTo(stage);
        if (countsAsDone)
        {
            _completedStages = Math.Max(_completedStages, Math.Min(stage + 1, StageCount - 1));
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
        return new DeploymentStageSnapshot(
            _succeeded ? StageCount : stage + 1,
            StageCount,
            completed,
            completed * 100 / StageCount,
            WorkStages[stage],
            _succeeded);
    }

    private void AdvanceTo(int stage)
    {
        if (stage > _currentStage)
        {
            _currentStage = stage;
        }
    }

    private static Dictionary<string, int> BuildStepStages()
    {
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
public sealed class PeGuidedProgressPresenter : IPeGuidedProgress
{
    private const int MaxBarWidth = 24;
    private const int FallbackWidth = 79;

    private readonly Action<string> _write;
    private readonly Func<int>? _getWindowWidth;
    private readonly bool _interactive;
    private readonly DeploymentStageProgress _progress = new();
    private int _lineWidth;
    private bool _lineOpen;

    /// <summary>创建渲染器。</summary>
    /// <param name="write">原始文本写入（不自动换行）。</param>
    /// <param name="getWindowWidth">窗口列数读取（可空；失败时按 79 列）。</param>
    /// <param name="interactive">是否允许用 CR 原地刷新。</param>
    public PeGuidedProgressPresenter(
        Action<string> write,
        Func<int>? getWindowWidth = null,
        bool interactive = true)
    {
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _getWindowWidth = getWindowWidth;
        _interactive = interactive;
    }

    /// <inheritdoc />
    public void StepStarted(string stepId, string title)
    {
        _progress.Begin(stepId);
        if (!_interactive)
        {
            return;
        }

        WriteInPlace(FormatLine("正在执行：", title, string.Empty, _progress.Snapshot()), newline: false);
    }

    /// <inheritdoc />
    public void StepCompleted(StageStepResult result)
    {
        var counts = result.Outcome is StageStepOutcome.Executed or StageStepOutcome.Skipped;
        _progress.Complete(result.StepId, counts);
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

    /// <inheritdoc />
    public void Finish(bool succeeded, bool blocked)
    {
        if (succeeded)
        {
            _progress.Succeed();
        }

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

    /// <inheritdoc />
    public void Abort()
    {
        if (!_interactive || !_lineOpen)
        {
            return;
        }

        _write(Environment.NewLine);
        _lineOpen = false;
        _lineWidth = 0;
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

        var barWidth = MaxBarWidth;
        while (barWidth > 0
            && prefixWidth + barWidth + 3 + percentWidth + 2 + labelWidth + suffixWidth + 1 > maxWidth)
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
