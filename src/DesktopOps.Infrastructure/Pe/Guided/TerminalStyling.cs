using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace DesktopOps.Infrastructure.Pe.Guided;

/// <summary>终端颜色能力（按降级顺序）。</summary>
public enum TerminalColorSupport
{
    /// <summary>纯文本（无 ANSI 颜色）。</summary>
    None,

    /// <summary>标准 16 色。</summary>
    Ansi16,

    /// <summary>xterm 256 色。</summary>
    Ansi256,

    /// <summary>24 位真彩色。</summary>
    TrueColor
}

/// <summary>Kitty 默认调色板的 16 个调色槽（0-7 标准色，8-15 亮色）。</summary>
public enum TerminalColor
{
    /// <summary>color0 #000000。</summary>
    Black = 0,

    /// <summary>color1 #cc0403。</summary>
    Red,

    /// <summary>color2 #19cb00。</summary>
    Green,

    /// <summary>color3 #cecb00。</summary>
    Yellow,

    /// <summary>color4 #0d73cc。</summary>
    Blue,

    /// <summary>color5 #cb1ed1。</summary>
    Magenta,

    /// <summary>color6 #0dcdcd。</summary>
    Cyan,

    /// <summary>color7 #dddddd（与 Kitty 前景色一致）。</summary>
    White,

    /// <summary>color8 #767676。</summary>
    BrightBlack,

    /// <summary>color9 #f2201f。</summary>
    BrightRed,

    /// <summary>color10 #23fd00。</summary>
    BrightGreen,

    /// <summary>color11 #fffd00。</summary>
    BrightYellow,

    /// <summary>color12 #1a8fff。</summary>
    BrightBlue,

    /// <summary>color13 #fd28ff。</summary>
    BrightMagenta,

    /// <summary>color14 #14ffff。</summary>
    BrightCyan,

    /// <summary>color15 #ffffff。</summary>
    BrightWhite
}

/// <summary>Kitty 默认主题色值（不绘制背景，沿用控制台黑底）。</summary>
public static class KittyPalette
{
    private static readonly (byte R, byte G, byte B)[] Colors =
    [
        (0x00, 0x00, 0x00), // color0
        (0xcc, 0x04, 0x03), // color1
        (0x19, 0xcb, 0x00), // color2
        (0xce, 0xcb, 0x00), // color3
        (0x0d, 0x73, 0xcc), // color4
        (0xcb, 0x1e, 0xd1), // color5
        (0x0d, 0xcd, 0xcd), // color6
        (0xdd, 0xdd, 0xdd), // color7
        (0x76, 0x76, 0x76), // color8
        (0xf2, 0x20, 0x1f), // color9
        (0x23, 0xfd, 0x00), // color10
        (0xff, 0xfd, 0x00), // color11
        (0x1a, 0x8f, 0xff), // color12
        (0xfd, 0x28, 0xff), // color13
        (0x14, 0xff, 0xff), // color14
        (0xff, 0xff, 0xff)  // color15
    ];

    private static readonly byte[] CubeLevels = [0, 95, 135, 175, 215, 255];

    /// <summary>取指定调色槽的 RGB。</summary>
    /// <param name="color">调色槽。</param>
    /// <returns>RGB。</returns>
    public static (byte R, byte G, byte B) Rgb(TerminalColor color)
    {
        var index = (int)color;
        if (index < 0 || index >= Colors.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(color));
        }

        return Colors[index];
    }

    /// <summary>把任意 RGB 映射到最接近的 xterm 256 色索引（0-15 标准色 + 6x6x6 色立方 + 24 级灰阶）。</summary>
    /// <param name="red">红。</param>
    /// <param name="green">绿。</param>
    /// <param name="blue">蓝。</param>
    /// <returns>xterm 256 色索引。</returns>
    public static int NearestXterm256(byte red, byte green, byte blue)
    {
        var bestIndex = 0;
        var bestDistance = int.MaxValue;
        for (var index = 0; index < 256; index++)
        {
            var (r, g, b) = Xterm256Rgb(index);
            var dr = r - red;
            var dg = g - green;
            var db = b - blue;
            var distance = (dr * dr) + (dg * dg) + (db * db);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestIndex = index;
                if (distance == 0)
                {
                    break;
                }
            }
        }

        return bestIndex;
    }

    private static (byte R, byte G, byte B) Xterm256Rgb(int index)
    {
        if (index < 16)
        {
            return StandardColors[index];
        }

        if (index < 232)
        {
            var cube = index - 16;
            var r = CubeLevels[(cube / 36) % 6];
            var g = CubeLevels[(cube / 6) % 6];
            var b = CubeLevels[cube % 6];
            return (r, g, b);
        }

        var level = (byte)(8 + ((index - 232) * 10));
        return (level, level, level);
    }

    private static readonly (byte R, byte G, byte B)[] StandardColors =
    [
        (0x00, 0x00, 0x00), (0xcd, 0x00, 0x00), (0x00, 0xcd, 0x00), (0xcd, 0xcd, 0x00),
        (0x00, 0x00, 0xee), (0xcd, 0x00, 0xcd), (0x00, 0xcd, 0xcd), (0xe5, 0xe5, 0xe5),
        (0x7f, 0x7f, 0x7f), (0xff, 0x00, 0x00), (0x00, 0xff, 0x00), (0xff, 0xff, 0x00),
        (0x5c, 0x5c, 0xff), (0xff, 0x00, 0xff), (0x00, 0xff, 0xff), (0xff, 0xff, 0xff)
    ];
}

/// <summary>ANSI 样式生成与语义高亮（无颜色能力时一律原样返回纯文本）。</summary>
public sealed class TerminalStyler
{
    /// <summary>重置 SGR。</summary>
    public const string ResetCode = "\u001b[0m";

    private const string Escape = "\u001b[";

    private static readonly Regex HighlightPattern = new(
        "(?<id>(?<![A-Za-z0-9])[A-Z]\\d{2}[a-z]?\\.[A-Za-z0-9-]+)"
        + "|(?<unc>\\\\\\\\[^\\s，；、,;。()（）]+)"
        + "|(?<path>(?<![A-Za-z0-9])[A-Za-z]:\\\\[^\\s，；、,;。()（）]*|[A-Za-z]:(?![A-Za-z0-9]))"
        + "|(?<cmd>(?<![A-Za-z0-9])[A-Za-z0-9_.-]+\\.exe)"
        + "|(?<arg>(?<![A-Za-z0-9])(?:--[A-Za-z][A-Za-z0-9-]*|/[A-Za-z][A-Za-z0-9-]*)(?::[^\\s，；、,;。()（）]*)?)"
        + "|(?<warn>警告|跳过|待复核|不匹配|请重试)"
        + "|(?<fail>阻断|失败|错误|拒绝|取消|不可撤销)"
        + "|(?<ok>成功|完成|通过|已就绪)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    private readonly TerminalColorSupport _support;

    /// <summary>创建样式器。</summary>
    /// <param name="support">颜色能力。</param>
    public TerminalStyler(TerminalColorSupport support)
    {
        ValidateSupport(support);
        _support = support;
    }

    /// <summary>颜色能力。</summary>
    public TerminalColorSupport Support => _support;

    /// <summary>是否启用颜色。</summary>
    public bool ColorsEnabled => _support != TerminalColorSupport.None;

    /// <summary>重置序列（无颜色能力时为空串）。</summary>
    public string Reset => ColorsEnabled ? ResetCode : string.Empty;

    /// <summary>生成前景色 SGR 序列。</summary>
    /// <param name="color">Kitty 调色槽。</param>
    /// <param name="bold">是否加粗。</param>
    /// <returns>SGR 序列；无颜色能力时为空串。</returns>
    public string Sgr(TerminalColor color, bool bold = false)
    {
        if (!ColorsEnabled)
        {
            return string.Empty;
        }

        if (_support == TerminalColorSupport.Ansi16)
        {
            var index = (int)color;
            var code = index < 8 ? 30 + index : 90 + (index - 8);
            return bold ? Escape + "1;" + code + "m" : Escape + code + "m";
        }

        var (red, green, blue) = KittyPalette.Rgb(color);
        if (_support == TerminalColorSupport.Ansi256)
        {
            var index = KittyPalette.NearestXterm256(red, green, blue);
            return bold
                ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Escape}1;38;5;{index}m")
                : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Escape}38;5;{index}m");
        }

        return bold
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Escape}1;38;2;{red};{green};{blue}m")
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Escape}38;2;{red};{green};{blue}m");
    }

    /// <summary>给文本着色（每段独立重置，避免颜色泄漏）。</summary>
    /// <param name="text">文本。</param>
    /// <param name="color">Kitty 调色槽。</param>
    /// <param name="bold">是否加粗。</param>
    /// <returns>着色文本；无颜色能力或空文本时原样返回。</returns>
    public string Style(string text, TerminalColor color, bool bold = false)
    {
        if (string.IsNullOrEmpty(text) || !ColorsEnabled)
        {
            return text;
        }

        return Sgr(color, bold) + text + ResetCode;
    }

    /// <summary>命令行/状态词的轻量语义高亮（不做完整语法解析）。</summary>
    /// <param name="line">原始文本行。</param>
    /// <returns>高亮文本；无颜色能力时原样返回。</returns>
    public string Highlight(string line)
    {
        if (!ColorsEnabled || string.IsNullOrEmpty(line))
        {
            return line;
        }

        var trimmedStart = line.TrimStart();
        if (trimmedStart.StartsWith("::", StringComparison.Ordinal)
            || trimmedStart.StartsWith("====", StringComparison.Ordinal)
            || trimmedStart.StartsWith("DesktopOps PE 向导", StringComparison.Ordinal))
        {
            return Style(line, TerminalColor.Cyan, bold: true);
        }

        MatchCollection matches;
        try
        {
            matches = HighlightPattern.Matches(line);
        }
        catch (RegexMatchTimeoutException)
        {
            return line;
        }

        if (matches.Count == 0)
        {
            return line;
        }

        var builder = new StringBuilder(line.Length + (matches.Count * 16));
        var position = 0;
        foreach (Match match in matches)
        {
            if (match.Index < position)
            {
                continue;
            }

            if (match.Index > position)
            {
                builder.Append(line, position, match.Index - position);
            }

            var group = match.Groups["id"].Success ? (TerminalColor.BrightBlack, false)
                : match.Groups["unc"].Success || match.Groups["path"].Success ? (TerminalColor.Magenta, false)
                : match.Groups["cmd"].Success ? (TerminalColor.Green, true)
                : match.Groups["arg"].Success ? (TerminalColor.Cyan, false)
                : match.Groups["warn"].Success ? (TerminalColor.BrightYellow, true)
                : match.Groups["fail"].Success ? (TerminalColor.BrightRed, true)
                : (TerminalColor.BrightGreen, false);
            builder.Append(Style(match.Value, group.Item1, group.Item2));
            position = match.Index + match.Length;
        }

        if (position < line.Length)
        {
            builder.Append(line, position, line.Length - position);
        }

        return builder.ToString();
    }

    private static void ValidateSupport(TerminalColorSupport support)
    {
        if (support is not (TerminalColorSupport.None
            or TerminalColorSupport.Ansi16
            or TerminalColorSupport.Ansi256
            or TerminalColorSupport.TrueColor))
        {
            throw new ArgumentOutOfRangeException(nameof(support));
        }
    }
}

/// <summary>终端能力探测：交互终端判断、Windows VT 开启、颜色能力回退链。</summary>
public static class TerminalCapabilities
{
    private const int StdOutputHandle = -11;
    private const uint EnableVirtualTerminalProcessing = 0x0004;

    /// <summary>按环境变量与终端能力决定颜色级别：TrueColor → 256 → 16 → 纯文本。</summary>
    /// <param name="interactive">是否真实交互终端（输出未重定向）。</param>
    /// <param name="vtEnabled">虚拟终端处理是否可用。</param>
    /// <param name="getEnvironmentVariable">环境变量读取（测试注入；缺省 Environment.GetEnvironmentVariable）。</param>
    /// <returns>颜色能力。</returns>
    public static TerminalColorSupport DetectColorSupport(
        bool interactive,
        bool vtEnabled,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        if (!interactive || !vtEnabled)
        {
            return TerminalColorSupport.None;
        }

        getEnvironmentVariable ??= Environment.GetEnvironmentVariable;
        if (!string.IsNullOrEmpty(getEnvironmentVariable("NO_COLOR")))
        {
            return TerminalColorSupport.None;
        }

        var forced = getEnvironmentVariable("DESKTOPOPS_COLOR")?.Trim().ToLowerInvariant();
        switch (forced)
        {
            case "truecolor":
            case "24bit":
                return TerminalColorSupport.TrueColor;
            case "256":
                return TerminalColorSupport.Ansi256;
            case "16":
                return TerminalColorSupport.Ansi16;
            case "none":
            case "plain":
                return TerminalColorSupport.None;
        }

        var colorTerm = getEnvironmentVariable("COLORTERM") ?? string.Empty;
        if (colorTerm.Contains("truecolor", StringComparison.OrdinalIgnoreCase)
            || colorTerm.Contains("24bit", StringComparison.OrdinalIgnoreCase))
        {
            return TerminalColorSupport.TrueColor;
        }

        var term = getEnvironmentVariable("TERM") ?? string.Empty;
        if (string.Equals(term, "dumb", StringComparison.OrdinalIgnoreCase))
        {
            return TerminalColorSupport.None;
        }

        if (term.Contains("256color", StringComparison.OrdinalIgnoreCase))
        {
            return TerminalColorSupport.Ansi256;
        }

        if (string.Equals(term, "xterm", StringComparison.OrdinalIgnoreCase)
            || string.Equals(term, "screen", StringComparison.OrdinalIgnoreCase))
        {
            return TerminalColorSupport.Ansi16;
        }

        if (!string.IsNullOrEmpty(getEnvironmentVariable("WT_SESSION")))
        {
            return TerminalColorSupport.TrueColor;
        }

        // Windows 10/11 conhost 在开启 VT 后支持 24 位 SGR；默认走 TrueColor。
        return TerminalColorSupport.TrueColor;
    }

    /// <summary>仅在真实控制台开启 ENABLE_VIRTUAL_TERMINAL_PROCESSING；不设置背景、不清屏、不改字体。</summary>
    /// <returns>VT 处理是否可用。</returns>
    public static bool TryEnableVirtualTerminal()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            var handle = GetStdHandle(StdOutputHandle);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            {
                return false;
            }

            if (!GetConsoleMode(handle, out var mode))
            {
                return false;
            }

            if ((mode & EnableVirtualTerminalProcessing) != 0)
            {
                return true;
            }

            return SetConsoleMode(handle, mode | EnableVirtualTerminalProcessing);
        }
        catch (Exception exception) when (
            exception is DllNotFoundException
            or EntryPointNotFoundException
            or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);
}

/// <summary>ANSI 感知的可见宽度计算。</summary>
public static class TerminalText
{
    /// <summary>剥离 ANSI CSI 转义序列。</summary>
    /// <param name="text">可能含 ANSI 的文本。</param>
    /// <returns>纯文本。</returns>
    public static string StripAnsi(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        if (text.IndexOf('\u001b') < 0)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '\u001b' || index + 1 >= text.Length || text[index + 1] != '[')
            {
                builder.Append(text[index]);
                continue;
            }

            var cursor = index + 2;
            while (cursor < text.Length && (text[cursor] < '@' || text[cursor] > '~'))
            {
                cursor++;
            }

            if (cursor >= text.Length)
            {
                break;
            }

            index = cursor;
        }

        return builder.ToString();
    }

    /// <summary>终端显示宽度（CJK 宽字符 2 格，组合字符 0 格，ANSI 不计）。</summary>
    /// <param name="text">文本（可含 ANSI）。</param>
    /// <returns>可见列数。</returns>
    public static int DisplayWidth(string? text)
    {
        var width = 0;
        foreach (var rune in StripAnsi(text).EnumerateRunes())
        {
            width += RuneWidth(rune.Value);
        }

        return width;
    }

    /// <summary>按显示宽度截断并以 ASCII "..." 结尾。</summary>
    /// <param name="text">纯文本。</param>
    /// <param name="maxWidth">最大可见列数。</param>
    /// <returns>截断后的文本。</returns>
    public static string TruncateToWidth(string text, int maxWidth)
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
        if (maxWidth <= Suffix.Length)
        {
            return Suffix[..maxWidth];
        }

        var budget = maxWidth - Suffix.Length;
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

    /// <summary>取不超过给定显示宽度的最长前缀（不拆分代理对）。</summary>
    /// <param name="text">纯文本。</param>
    /// <param name="maxWidth">最大可见列数。</param>
    /// <returns>前缀文本。</returns>
    public static string TakeRunes(string text, int maxWidth)
    {
        if (maxWidth <= 0 || string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        var used = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var cells = RuneWidth(rune.Value);
            if (used + cells > maxWidth)
            {
                break;
            }

            builder.Append(rune.ToString());
            used += cells;
        }

        return builder.ToString();
    }

    /// <summary>单个码点的终端列宽。</summary>
    /// <param name="codePoint">Unicode 码点。</param>
    /// <returns>0、1 或 2。</returns>
    public static int RuneWidth(int codePoint)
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
