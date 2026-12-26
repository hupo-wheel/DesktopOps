using System.Globalization;
using System.Text;

namespace DesktopOps.Infrastructure.Pe.Guided;

/// <summary>ILoveCandy 进度行输入。</summary>
/// <param name="Columns">终端列数。</param>
/// <param name="Stage">当前阶段序号（从 1 开始）。</param>
/// <param name="StageTotal">阶段总数。</param>
/// <param name="Action">动作词（如“正在应用”）。</param>
/// <param name="Target">目标名称（如“install 映像”）。</param>
/// <param name="Percent">当前步骤百分比（0-100）。</param>
public sealed record PacmanCandyLineRequest(
    int Columns,
    int Stage,
    int StageTotal,
    string Action,
    string Target,
    double Percent);

/// <summary>
/// pacman ILoveCandy 进度行纯格式化器：60/40 分栏、固定公式、CJK 宽度、省略号截断、精确可见宽度。
/// 不进行控制台 I/O；颜色能力由 TerminalStyler 决定，彩色与纯文本可见宽度一致。
/// </summary>
public static class PacmanCandyFormatter
{
    private const int MinInfoLength = 50;
    private const int MinColumnPercentForPercentText = 5;

    /// <summary>格式化一行（不含 \r 与换行；无颜色能力时输出纯文本图案）。</summary>
    /// <param name="request">行输入。</param>
    /// <param name="styler">颜色样式器。</param>
    /// <returns>精确可见宽度的进度行。</returns>
    public static string Format(PacmanCandyLineRequest request, TerminalStyler styler)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(styler);
        if (request.StageTotal < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "阶段总数必须大于 0。");
        }

        var cols = Math.Max(1, request.Columns);
        var total = request.StageTotal;
        var stage = Math.Clamp(request.Stage, 1, total);
        var digits = total.ToString(CultureInfo.InvariantCulture).Length;
        var prefixPlain = "("
            + stage.ToString(CultureInfo.InvariantCulture).PadLeft(digits)
            + "/"
            + total.ToString(CultureInfo.InvariantCulture).PadLeft(digits)
            + ") ";
        var prefixWidth = prefixPlain.Length;
        if (cols < prefixWidth)
        {
            return TerminalText.TruncateToWidth(prefixPlain, cols);
        }

        // pacman cb_progress()：infolen = max(50, cols * 6 / 10)，textlen = infolen - 4 - 2 * digits。
        var infolen = Math.Max(MinInfoLength, cols * 6 / 10);
        if (infolen > cols)
        {
            infolen = cols;
        }

        var textlen = Math.Max(0, infolen - 4 - (2 * digits));
        var proglen = cols - infolen;
        var percent = (int)Math.Floor(Math.Clamp(request.Percent, 0, 100));

        var builder = new StringBuilder(cols + 96);
        builder.Append(styler.Style(prefixPlain, TerminalColor.Cyan));
        builder.Append(BuildStyledText(request.Action ?? string.Empty, request.Target ?? string.Empty, textlen, styler));

        // pacman fill_progress()：hashlen = proglen - 8；百分比后缀 " %3d%%"。
        var hashlen = proglen > 8 ? proglen - 8 : 0;
        if (hashlen > 0)
        {
            builder.Append(" [");
            AppendCandyCells(builder, hashlen, percent, styler);
            builder.Append(']');
        }

        if (proglen >= MinColumnPercentForPercentText)
        {
            var percentText = " " + percent.ToString(CultureInfo.InvariantCulture).PadLeft(3) + "%";
            builder.Append(percent >= 100
                ? styler.Style(percentText, TerminalColor.BrightGreen, bold: true)
                : styler.Style(percentText, TerminalColor.Yellow));
        }

        var line = builder.ToString();
        if (styler.ColorsEnabled && !line.EndsWith(TerminalStyler.ResetCode, StringComparison.Ordinal))
        {
            line += TerminalStyler.ResetCode;
        }

        return line;
    }

    /// <summary>格式化纯文本（等价于无颜色能力）。</summary>
    /// <param name="request">行输入。</param>
    /// <returns>纯文本进度行。</returns>
    public static string FormatPlain(PacmanCandyLineRequest request)
        => Format(request, new TerminalStyler(TerminalColorSupport.None));

    private static string BuildStyledText(string action, string target, int textlen, TerminalStyler styler)
    {
        if (textlen <= 0)
        {
            return string.Empty;
        }

        action = action.Trim();
        target = target.Trim();
        var hasSeparator = action.Length > 0 && target.Length > 0;
        var plain = hasSeparator ? action + " " + target : action + target;
        if (plain.Length == 0)
        {
            return new string(' ', textlen);
        }

        var plainWidth = TerminalText.DisplayWidth(plain);
        if (plainWidth <= textlen)
        {
            var builder = new StringBuilder(textlen + 64);
            if (action.Length > 0)
            {
                builder.Append(styler.Style(action, TerminalColor.White, bold: true));
            }

            if (hasSeparator)
            {
                builder.Append(' ');
            }

            if (target.Length > 0)
            {
                builder.Append(styler.Style(target, TerminalColor.Magenta));
            }

            builder.Append(' ', textlen - plainWidth);
            return builder.ToString();
        }

        if (textlen <= 3)
        {
            return new string('.', textlen);
        }

        var budget = textlen - 3;
        var prefix = TerminalText.TakeRunes(plain, budget);
        var used = TerminalText.DisplayWidth(prefix);
        var actionLength = action.Length;
        var styled = new StringBuilder(textlen + 64);
        if (prefix.Length <= actionLength)
        {
            styled.Append(styler.Style(prefix, TerminalColor.White, bold: true));
        }
        else
        {
            var actionPart = action;
            var separatorLength = hasSeparator ? 1 : 0;
            if (prefix.Length <= actionLength + separatorLength || !hasSeparator)
            {
                styled.Append(styler.Style(prefix[..Math.Min(prefix.Length, actionLength)], TerminalColor.White, bold: true));
                if (prefix.Length > actionLength)
                {
                    styled.Append(prefix[actionLength..]);
                }
            }
            else
            {
                styled.Append(styler.Style(actionPart, TerminalColor.White, bold: true));
                styled.Append(' ');
                styled.Append(styler.Style(prefix[(actionLength + separatorLength)..], TerminalColor.Magenta));
            }
        }

        styled.Append("...");
        var remaining = textlen - used - 3;
        if (remaining > 0)
        {
            styled.Append(' ', remaining);
        }

        return styled.ToString();
    }

    private static void AppendCandyCells(StringBuilder builder, int hashlen, int percent, TerminalStyler styler)
    {
        if (percent >= 100)
        {
            // 100%：C 到最右端，保留 o 轨迹，不再显示 -。
            var cIndex = hashlen - 1;
            AppendTrail(builder, cIndex, styler);
            builder.Append(styler.Style("C", TerminalColor.BrightYellow, bold: true));
            return;
        }

        // pacman：hash = percent * hashlen / 100（整数向下取整）；
        // 吃豆人位于已消耗区末端：左侧为 o 轨迹（每 3 格），前方为尚未消耗的 -，随进度从左向右移动。
        var hash = percent * hashlen / 100;
        var pacmanIndex = Math.Clamp(hash, 0, hashlen - 1);
        var mouth = percent % 2 == 0 ? "C" : "c";
        for (var index = 0; index < hashlen; index++)
        {
            if (index < pacmanIndex)
            {
                builder.Append((pacmanIndex - 1 - index) % 3 == 0
                    ? styler.Style("o", TerminalColor.White)
                    : " ");
            }
            else if (index == pacmanIndex)
            {
                builder.Append(styler.Style(mouth, TerminalColor.BrightYellow, bold: true));
            }
            else
            {
                builder.Append('-');
            }
        }
    }

    private static void AppendTrail(StringBuilder builder, int trailLength, TerminalStyler styler)
    {
        for (var index = 0; index < trailLength; index++)
        {
            builder.Append((trailLength - 1 - index) % 3 == 0
                ? styler.Style("o", TerminalColor.White)
                : " ");
        }
    }
}
