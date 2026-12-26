using System.Text;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Pe.Guided;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Pe.Guided;

public sealed class PacmanCandyFormatterTests
{
    private const string Action = "正在应用";
    private const string Target = "install 映像";

    [Fact]
    public void Golden_Line_At_80_Columns_56_Percent()
    {
        var line = PacmanCandyFormatter.FormatPlain(
            new PacmanCandyLineRequest(80, 3, 8, Action, Target, 56));

        line.Should().StartWith("(3/8) ");
        line.Should().Contain("[  o  o  o  oC---------]");
        line.Should().Contain("  56%");
        TerminalText.DisplayWidth(line).Should().Be(80);

        var barStart = line.IndexOf(" [", StringComparison.Ordinal);
        TerminalText.DisplayWidth(line[..barStart]).Should().Be(50);
        TerminalText.DisplayWidth(line[6..barStart]).Should().Be(44);
    }

    [Theory]
    [InlineData(56, 'C')]
    [InlineData(55, 'c')]
    [InlineData(0, 'C')]
    [InlineData(99, 'c')]
    public void Pacman_Mouth_Alternates_By_Percent_Parity(int percent, char expected)
    {
        var line = PacmanCandyFormatter.FormatPlain(
            new PacmanCandyLineRequest(80, 3, 8, Action, Target, percent));

        var bar = BarOf(line);
        bar.Should().Contain(expected.ToString());
        bar.Replace(expected.ToString(), string.Empty, StringComparison.Ordinal)
            .Should().NotContain("C").And.NotContain("c");
    }

    [Fact]
    public void Complete_Line_Has_No_Dashes_And_Pacman_At_Far_Right()
    {
        var line = PacmanCandyFormatter.FormatPlain(
            new PacmanCandyLineRequest(80, 3, 8, Action, Target, 100));

        var bar = BarOf(line);
        bar.Should().NotContain("-");
        bar.Should().EndWith("C");
        bar.Should().Contain("o");
        TerminalText.DisplayWidth(line).Should().Be(80);
    }

    [Fact]
    public void Pacman_Moves_Left_To_Right_As_Percent_Grows()
    {
        var low = PacmanCandyFormatter.FormatPlain(new PacmanCandyLineRequest(80, 3, 8, Action, Target, 0));
        var mid = PacmanCandyFormatter.FormatPlain(new PacmanCandyLineRequest(80, 3, 8, Action, Target, 56));
        var high = PacmanCandyFormatter.FormatPlain(new PacmanCandyLineRequest(80, 3, 8, Action, Target, 90));
        var done = PacmanCandyFormatter.FormatPlain(new PacmanCandyLineRequest(80, 3, 8, Action, Target, 100));

        var lowBar = BarOf(low);
        var midBar = BarOf(mid);
        var highBar = BarOf(high);
        var doneBar = BarOf(done);

        lowBar.IndexOfAny(['C', 'c']).Should().BeLessThan(midBar.IndexOfAny(['C', 'c']));
        midBar.IndexOfAny(['C', 'c']).Should().BeLessThan(highBar.IndexOfAny(['C', 'c']));
        highBar.IndexOfAny(['C', 'c']).Should().BeLessThan(doneBar.IndexOfAny(['C', 'c']));
        doneBar.IndexOf('C').Should().Be(doneBar.Length - 1);
        lowBar.Should().StartWith("C").And.EndWith("-");
    }

    [Theory]
    [InlineData(60)]
    [InlineData(80)]
    [InlineData(100)]
    [InlineData(120)]
    public void Lines_Fit_Exactly_To_Window_Width(int columns)
    {
        var line = PacmanCandyFormatter.FormatPlain(
            new PacmanCandyLineRequest(columns, 3, 8, Action, Target, 56));

        line.Should().NotContain("\n").And.NotContain("\r");
        TerminalText.DisplayWidth(line).Should().Be(columns);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(40)]
    [InlineData(20)]
    [InlineData(10)]
    [InlineData(5)]
    [InlineData(1)]
    public void Narrow_Terminals_Never_Wrap(int columns)
    {
        var line = PacmanCandyFormatter.FormatPlain(
            new PacmanCandyLineRequest(columns, 3, 8, Action, Target, 56));

        line.Should().NotContain("\n").And.NotContain("\r");
        TerminalText.DisplayWidth(line).Should().BeLessOrEqualTo(columns);
    }

    [Fact]
    public void Long_Cjk_Text_Is_Truncated_With_Ellipsis_Without_Overflow()
    {
        var line = PacmanCandyFormatter.FormatPlain(new PacmanCandyLineRequest(
            80,
            3,
            8,
            "非常非常非常非常非常非常长的动作词",
            "非常非常非常非常非常非常长的目标名称",
            56));

        TerminalText.DisplayWidth(line).Should().Be(80);
        line.Should().Contain("...");
        line.Should().NotContain("目标名称");
    }

    [Fact]
    public void Two_Digit_Stage_Count_Uses_Padded_Width()
    {
        var line = PacmanCandyFormatter.FormatPlain(
            new PacmanCandyLineRequest(80, 3, 12, Action, Target, 50));

        line.Should().StartWith("( 3/12) ");
        TerminalText.DisplayWidth(line).Should().Be(80);
        var barStart = line.IndexOf(" [", StringComparison.Ordinal);
        TerminalText.DisplayWidth(line[..barStart]).Should().Be(50);
        TerminalText.DisplayWidth(line[8..barStart]).Should().Be(42);
    }

    [Theory]
    [InlineData(TerminalColorSupport.TrueColor)]
    [InlineData(TerminalColorSupport.Ansi256)]
    [InlineData(TerminalColorSupport.Ansi16)]
    [InlineData(TerminalColorSupport.None)]
    public void Colored_And_Plain_Visible_Width_Stays_Identical(TerminalColorSupport support)
    {
        var request = new PacmanCandyLineRequest(80, 3, 8, Action, Target, 56);
        var styler = new TerminalStyler(support);

        var line = PacmanCandyFormatter.Format(request, styler);
        var plain = PacmanCandyFormatter.FormatPlain(request);

        TerminalText.DisplayWidth(line).Should().Be(80);
        TerminalText.DisplayWidth(line).Should().Be(TerminalText.DisplayWidth(plain));
        if (support == TerminalColorSupport.None)
        {
            line.Should().Be(plain);
            line.Should().NotContain("\u001b");
        }
        else
        {
            line.Should().Contain("\u001b[");
            line.Should().EndWith(TerminalStyler.ResetCode);
        }
    }

    [Fact]
    public void TrueColor_Uses_Kitty_Rgb_Sequences_Without_Background()
    {
        var line = PacmanCandyFormatter.Format(
            new PacmanCandyLineRequest(80, 3, 8, Action, Target, 56),
            new TerminalStyler(TerminalColorSupport.TrueColor));

        line.Should().Contain("\u001b[38;2;13;205;205m(3/8) ");
        line.Should().Contain("\u001b[1;38;2;221;221;221m正在应用\u001b[0m");
        line.Should().Contain("\u001b[38;2;203;30;209minstall 映像\u001b[0m");
        line.Should().Contain("\u001b[1;38;2;255;253;0mC\u001b[0m");
        line.Should().Contain("\u001b[38;2;221;221;221mo\u001b[0m");
        line.Should().Contain("\u001b[38;2;206;203;0m  56%\u001b[0m");
        line.Should().NotContain("48;");
    }

    [Fact]
    public void Ansi256_Uses_Nearest_Color_Index()
    {
        var line = PacmanCandyFormatter.Format(
            new PacmanCandyLineRequest(80, 3, 8, Action, Target, 56),
            new TerminalStyler(TerminalColorSupport.Ansi256));

        line.Should().Contain("\u001b[38;5;");
        line.Should().Contain("\u001b[1;38;5;");
        line.Should().NotContain("38;2;");
        TerminalText.DisplayWidth(line).Should().Be(80);
    }

    [Fact]
    public void Ansi16_Uses_Standard_Foreground_Sequences()
    {
        var line = PacmanCandyFormatter.Format(
            new PacmanCandyLineRequest(80, 3, 8, Action, Target, 56),
            new TerminalStyler(TerminalColorSupport.Ansi16));

        line.Should().Contain("\u001b[36m(3/8) \u001b[0m");
        line.Should().Contain("\u001b[1;93mC\u001b[0m");
        line.Should().Contain("\u001b[33m  56%\u001b[0m");
        line.Should().NotContain("38;5;").And.NotContain("38;2;");
        TerminalText.DisplayWidth(line).Should().Be(80);
    }

    [Fact]
    public void Complete_Line_Percent_Uses_Bright_Green_Bold()
    {
        var line = PacmanCandyFormatter.Format(
            new PacmanCandyLineRequest(80, 3, 8, Action, Target, 100),
            new TerminalStyler(TerminalColorSupport.TrueColor));

        line.Should().Contain("\u001b[1;38;2;35;253;0m 100%\u001b[0m");
        line.Should().EndWith(TerminalStyler.ResetCode);
    }

    private static string BarOf(string line)
    {
        var start = line.IndexOf('[');
        var end = line.IndexOf(']', start);
        return line[(start + 1)..end];
    }
}

public sealed class TerminalStylingTests
{
    [Fact]
    public void Kitty_Palette_Matches_Default_Theme()
    {
        KittyPalette.Rgb(TerminalColor.Cyan).Should().Be((0x0d, 0xcd, 0xcd));
        KittyPalette.Rgb(TerminalColor.Magenta).Should().Be((0xcb, 0x1e, 0xd1));
        KittyPalette.Rgb(TerminalColor.Yellow).Should().Be((0xce, 0xcb, 0x00));
        KittyPalette.Rgb(TerminalColor.BrightGreen).Should().Be((0x23, 0xfd, 0x00));
        KittyPalette.Rgb(TerminalColor.BrightYellow).Should().Be((0xff, 0xfd, 0x00));
        KittyPalette.Rgb(TerminalColor.BrightRed).Should().Be((0xf2, 0x20, 0x1f));
        KittyPalette.Rgb(TerminalColor.White).Should().Be((0xdd, 0xdd, 0xdd));
        KittyPalette.Rgb(TerminalColor.BrightBlack).Should().Be((0x76, 0x76, 0x76));
    }

    [Fact]
    public void None_Support_Returns_Input_Without_Ansi()
    {
        var styler = new TerminalStyler(TerminalColorSupport.None);

        styler.Style("abc", TerminalColor.Cyan, bold: true).Should().Be("abc");
        styler.Sgr(TerminalColor.Cyan, bold: true).Should().BeEmpty();
        styler.Reset.Should().BeEmpty();
        const string Line = "执行 dism.exe /Apply-Image D:\\x.wim（D09.apply-image）失败";
        styler.Highlight(Line).Should().Be(Line);
    }

    [Fact]
    public void Highlight_Applies_Lightweight_Semantic_Colors()
    {
        var styler = new TerminalStyler(TerminalColorSupport.TrueColor);

        var line = styler.Highlight("执行 dism.exe /Apply-Image D:\\sources\\install.wim（D09.apply-image）成功");

        line.Should().Contain("\u001b[1;38;2;25;203;0mdism.exe\u001b[0m");
        line.Should().Contain("\u001b[38;2;13;205;205m/Apply-Image\u001b[0m");
        line.Should().Contain("\u001b[38;2;203;30;209mD:\\sources\\install.wim\u001b[0m");
        line.Should().Contain("\u001b[38;2;118;118;118mD09.apply-image\u001b[0m");
        line.Should().Contain("\u001b[38;2;35;253;0m成功\u001b[0m");
    }

    [Fact]
    public void Highlight_Headings_Use_Cyan_Bold()
    {
        var styler = new TerminalStyler(TerminalColorSupport.TrueColor);

        var line = styler.Highlight(":: 开始部署");

        line.Should().Be("\u001b[1;38;2;13;205;205m:: 开始部署\u001b[0m");
    }

    [Fact]
    public void StripAnsi_Removes_Sequences()
    {
        TerminalText.StripAnsi("\u001b[1;38;2;1;2;3mabc\u001b[0m").Should().Be("abc");
        TerminalText.DisplayWidth("中文").Should().Be(4);
        TerminalText.TruncateToWidth("中文中文中文", 7).Should().Be("中文...");
    }

    [Fact]
    public void Color_Capability_Falls_Back_To_Plain_When_Not_Interactive_Or_Vt_Failed()
    {
        TerminalCapabilities.DetectColorSupport(false, true, _ => null).Should().Be(TerminalColorSupport.None);
        TerminalCapabilities.DetectColorSupport(true, false, _ => null).Should().Be(TerminalColorSupport.None);
    }

    [Fact]
    public void Color_Capability_Respects_NoColor()
    {
        TerminalCapabilities.DetectColorSupport(
                true,
                true,
                name => name == "NO_COLOR" ? "1" : name == "COLORTERM" ? "truecolor" : null)
            .Should().Be(TerminalColorSupport.None);
    }

    [Fact]
    public void Color_Capability_Detects_TrueColor_256_And_16()
    {
        TerminalCapabilities.DetectColorSupport(
                true,
                true,
                name => name == "COLORTERM" ? "truecolor" : null)
            .Should().Be(TerminalColorSupport.TrueColor);
        TerminalCapabilities.DetectColorSupport(
                true,
                true,
                name => name == "TERM" ? "xterm-256color" : null)
            .Should().Be(TerminalColorSupport.Ansi256);
        TerminalCapabilities.DetectColorSupport(
                true,
                true,
                name => name == "TERM" ? "xterm" : null)
            .Should().Be(TerminalColorSupport.Ansi16);
        TerminalCapabilities.DetectColorSupport(true, true, _ => null)
            .Should().Be(TerminalColorSupport.TrueColor);
    }
}

public sealed class PeGuidedProgressPresenterTests
{
    [Fact]
    public void Default_Refresh_Interval_Is_200ms()
    {
        PeGuidedProgressPresenter.DefaultRefreshInterval.Should().Be(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public void Interactive_Step_Streams_Pacman_Line_With_Real_Percent()
    {
        var writes = new List<string>();
        using var presenter = new PeGuidedProgressPresenter(
            writes.Add, () => 80, interactive: true, refreshInterval: TimeSpan.Zero);

        presenter.StepStarted("D09.apply-image", "应用 install 映像（DISM /Apply-Image）");
        var started = writes[^1];
        started.Should().StartWith("\r");
        started.Should().Contain("(3/8) 正在应用 install 映像");
        started.Should().Contain("  0%");
        started.Should().NotEndWith(Environment.NewLine);

        presenter.StepDetail(new StageStepProgress("D09.apply-image", 56, "DISM 应用映像"));
        var detail = writes[^1];
        detail.Should().StartWith("\r");
        detail.Should().Contain("[  o  o  o  oC---------]");
        detail.Should().Contain(" 56%");
        TerminalText.DisplayWidth(detail.TrimStart('\r')).Should().Be(80);

        presenter.StepDetail(new StageStepProgress("D09.apply-image", 40, "DISM 应用映像"));
        writes[^1].Should().Contain(" 56%").And.NotContain(" 40%");

        presenter.StepCompleted(Step("D09.apply-image", "应用 install 映像（DISM /Apply-Image）"));

        var output = string.Concat(writes);
        output.Should().Contain("[  o  o  o  o  o  o  oC]");
        output.Should().Contain("100%");
        output.Should().NotContain("[完成]");
        output.Should().Contain("正在应用").And.NotContain("（D09.apply-image）");
        writes[^1].Should().Be(Environment.NewLine);
    }

    [Fact]
    public void Detail_At_100_Emits_Final_Line_Once()
    {
        var writes = new List<string>();
        using var presenter = new PeGuidedProgressPresenter(
            writes.Add, () => 80, interactive: true, refreshInterval: TimeSpan.Zero);

        presenter.StepStarted("D09.apply-image", "应用 install 映像");
        presenter.StepDetail(new StageStepProgress("D09.apply-image", 100));
        var count = writes.Count;
        var finalFrame = writes[^2];
        finalFrame.Should().StartWith("\r");
        finalFrame.Should().Contain("100%");
        finalFrame.Should().NotContain("-");
        writes[^1].Should().Be(Environment.NewLine);

        presenter.StepCompleted(Step("D09.apply-image", "应用 install 映像"));

        writes.Should().HaveCount(count);
    }

    [Fact]
    public void Blocked_Step_Freezes_Percent_And_Prints_Red_Summary()
    {
        var writes = new List<string>();
        using var presenter = new PeGuidedProgressPresenter(
            writes.Add,
            () => 80,
            interactive: true,
            refreshInterval: TimeSpan.Zero,
            colorSupport: TerminalColorSupport.TrueColor);

        presenter.StepStarted("D09.apply-image", "应用 install 映像");
        presenter.StepDetail(new StageStepProgress("D09.apply-image", 56));
        presenter.StepCompleted(new StageStepResult(
            "D09.apply-image",
            "应用 install 映像",
            "dism",
            StageStepOutcome.Failed,
            5,
            "磁盘写入错误"));

        var output = string.Concat(writes);
        output.Should().NotContain("100%");
        output.Should().Contain(" 56%");
        output.Should().Contain("[失败] ");
        output.Should().Contain("磁盘写入错误");
        output.Should().Contain("D09.apply-image");
        output.Should().Contain("\u001b[38;2;242;32;31m");
        var summaryWrite = writes[^1];
        summaryWrite.Should().EndWith(Environment.NewLine);
        summaryWrite.Should().Contain("磁盘写入错误");
        summaryWrite.IndexOf("[失败]", StringComparison.Ordinal).Should().BeGreaterThan(-1);
    }

    [Fact]
    public void Abort_Resets_Color_And_Newline_Only_Once()
    {
        var writes = new List<string>();
        using var presenter = new PeGuidedProgressPresenter(
            writes.Add,
            () => 80,
            interactive: true,
            refreshInterval: TimeSpan.Zero,
            colorSupport: TerminalColorSupport.TrueColor);

        presenter.StepStarted("D09.apply-image", "应用 install 映像");
        var count = writes.Count;
        presenter.Abort();
        presenter.Abort();

        writes.Should().HaveCount(count + 1);
        writes[^1].Should().Be(TerminalStyler.ResetCode + Environment.NewLine);
    }

    [Fact]
    public void Resize_Rerenders_Same_Percent_At_New_Width()
    {
        var width = 80;
        var writes = new List<string>();
        using var presenter = new PeGuidedProgressPresenter(
            writes.Add, () => width, interactive: true, refreshInterval: TimeSpan.Zero);

        presenter.StepStarted("D09.apply-image", "应用 install 映像");
        presenter.StepDetail(new StageStepProgress("D09.apply-image", 56));
        TerminalText.DisplayWidth(writes[^1].TrimStart('\r')).Should().Be(80);

        width = 100;
        presenter.RefreshForTest();

        var line = writes[^1].TrimStart('\r');
        line.Should().Contain(" 56%");
        TerminalText.DisplayWidth(line).Should().Be(100);
    }

    [Fact]
    public void NonMeasured_Step_Estimates_Realtime_Percent_And_Jumps_To_100_On_Complete()
    {
        var clock = new ManualTimeProvider();
        var writes = new List<string>();
        using var presenter = new PeGuidedProgressPresenter(
            writes.Add,
            () => 80,
            interactive: true,
            refreshInterval: TimeSpan.Zero,
            timeProvider: clock);

        presenter.StepStarted("D10.bcdboot", "写入 UEFI 引导");
        writes[^1].Should().Contain("正在写入 引导").And.Contain("  0%");

        clock.Advance(TimeSpan.FromSeconds(8));
        presenter.RefreshForTest();
        var estimated = writes[^1];
        estimated.Should().NotContain("  0%");
        estimated.Should().NotContain("100%");

        clock.Advance(TimeSpan.FromSeconds(60));
        presenter.RefreshForTest();
        var later = PercentOf(writes[^1]);
        later.Should().BeGreaterThan(PercentOf(estimated)).And.BeLessThan(100);

        presenter.StepCompleted(Step("D10.bcdboot", "写入 UEFI 引导"));
        string.Concat(writes).Should().Contain("100%");
    }

    [Fact]
    public void Estimate_Is_Monotonic_And_Capped_Below_100()
    {
        PeGuidedProgressPresenter.EstimatePercent("D09.apply-image", 0).Should().Be(0);
        PeGuidedProgressPresenter.EstimatePercent("D09.apply-image", 10)
            .Should().BeLessThan(PeGuidedProgressPresenter.EstimatePercent("D09.apply-image", 30));
        PeGuidedProgressPresenter.EstimatePercent("D09.apply-image", 100000).Should().Be(92);
    }

    [Fact]
    public void Redirected_Output_Has_Only_Clean_Final_Lines()
    {
        var output = new StringBuilder();
        using var presenter = new PeGuidedProgressPresenter(
            text => output.Append(text), () => 80, interactive: false);

        presenter.StepStarted("G01.preflight-pe", "环境校验（MiniNT 注册表）");
        output.ToString().Should().BeEmpty();
        presenter.StepCompleted(Step("G01.preflight-pe", "环境校验（MiniNT 注册表）"));
        presenter.Finish(succeeded: true, blocked: false);

        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        lines.Should().HaveCount(2);
        lines.Should().OnlyContain(line => !line.Contains('\r') && !line.Contains('\u001b'));
        lines[0].Should().Contain("[完成]").And.Contain("G01.preflight-pe");
        lines[1].Should().Contain("部署链执行完成");
    }

    [Fact]
    public void Finish_Prints_Pacman_Style_Summary()
    {
        var writes = new List<string>();
        using var presenter = new PeGuidedProgressPresenter(
            writes.Add,
            () => 80,
            interactive: true,
            refreshInterval: TimeSpan.Zero,
            colorSupport: TerminalColorSupport.TrueColor);

        presenter.Finish(succeeded: true, blocked: false);

        writes.Should().ContainSingle();
        writes[0].Should().Contain(":: ").And.Contain("部署链执行完成");
        writes[0].Should().Contain("\u001b[1;38;2;35;253;0m");
        writes[0].Should().EndWith(TerminalStyler.ResetCode + Environment.NewLine);
    }

    private static StageStepResult Step(string id, string title)
        => new(id, title, "cmd", StageStepOutcome.Executed);

    private static int PercentOf(string frame)
    {
        var match = System.Text.RegularExpressions.Regex.Match(frame, "(\\d{1,3})%");
        match.Success.Should().BeTrue(frame);
        return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _milliseconds;

        public void Advance(TimeSpan delta) => _milliseconds += (long)delta.TotalMilliseconds;

        public override long GetTimestamp() => _milliseconds;

        public override long TimestampFrequency => 1000;
    }
}
