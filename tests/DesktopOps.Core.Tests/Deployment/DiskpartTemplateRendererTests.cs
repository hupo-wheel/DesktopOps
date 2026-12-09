using DesktopOps.Core.Deployment;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Deployment;

public sealed class DiskpartTemplateRendererTests
{
    [Fact]
    public void Renders_PlanR_Golden_Template_Exactly()
    {
        var template = File.ReadAllText(Path.Combine(FindTemplateRoot(), "esp-reuse-uefi.tpl"))
            .ReplaceLineEndings("\n");
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DISK_NUMBER"] = "0",
            ["WINDOWS_PARTITION_INDEX"] = "3",
            ["WINDOWS_LABEL"] = "WINDOWS",
            ["WINDOWS_LETTER"] = "W"
        };

        var rendered = DiskpartTemplateRenderer.Render(template, tokens);

        var expected = """
REM DesktopOps P4-C Plan R - reuse ESP, format Windows partition only
REM Scope: disk 0, partition 3. ESP/MSR/Recovery partitions are not modified.
select disk 0
select partition 3
detail partition
format fs=ntfs quick label="WINDOWS"
assign letter=W

""";
        rendered.Should().Be(expected.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Missing_Token_Value_Is_Rejected()
    {
        var act = () => DiskpartTemplateRenderer.Render(
            "select disk {{DISK_NUMBER}}",
            new Dictionary<string, string>(StringComparer.Ordinal));

        act.Should().Throw<ArgumentException>().WithMessage("*DISK_NUMBER*未提供取值*");
    }

    [Fact]
    public void Unused_Token_Is_Rejected()
    {
        var act = () => DiskpartTemplateRenderer.Render(
            "select disk {{DISK_NUMBER}}",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["DISK_NUMBER"] = "0",
                ["EXTRA"] = "x"
            });

        act.Should().Throw<ArgumentException>().WithMessage("*未在模板中使用*");
    }

    [Fact]
    public void Newline_Injection_In_Token_Is_Rejected()
    {
        var act = () => DiskpartTemplateRenderer.Render(
            "format fs=ntfs quick label=\"{{WINDOWS_LABEL}}\"",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["WINDOWS_LABEL"] = "WIN\nexit"
            });

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Invalid_Letter_Is_Rejected()
    {
        var act = () => DiskpartTemplateRenderer.Render(
            "assign letter={{WINDOWS_LETTER}}",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["WINDOWS_LETTER"] = "w"
            });

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Renders_Gate3_AssignLetters_Golden_Template_Exactly()
    {
        var template = File.ReadAllText(Path.Combine(FindTemplateRoot(), "assign-letters.tpl"))
            .ReplaceLineEndings("\n");
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DISK_NUMBER"] = "0",
            ["WINDOWS_PARTITION_INDEX"] = "3",
            ["WINDOWS_LETTER"] = "W",
            ["ESP_PARTITION_INDEX"] = "1",
            ["ESP_LETTER"] = "S"
        };

        var rendered = DiskpartTemplateRenderer.Render(template, tokens);

        var expected = """
REM DesktopOps P4-C Gate 3 - assign drive letters only (no partition changes)
REM Scope: disk 0, Windows partition 3 -> W, ESP partition 1 -> S
select disk 0
select partition 3
assign letter=W
select partition 1
assign letter=S

""";
        rendered.Should().Be(expected.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Renders_Gate3_VerifyLayout_Golden_Template_Exactly()
    {
        var template = File.ReadAllText(Path.Combine(FindTemplateRoot(), "verify-layout.tpl"))
            .ReplaceLineEndings("\n");
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DISK_NUMBER"] = "0",
            ["WINDOWS_PARTITION_INDEX"] = "3",
            ["ESP_PARTITION_INDEX"] = "1"
        };

        var rendered = DiskpartTemplateRenderer.Render(template, tokens);

        var expected = """
REM DesktopOps P4-C Gate 3 - read-only layout verification (select/detail only; no changes)
REM Expected: disk 0, Windows partition 3, ESP partition 1; fail-closed if any echo is missing.
select disk 0
list disk
select partition 3
detail partition
select partition 1
detail partition

""";
        rendered.Should().Be(expected.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Gate3_Esp_Letter_Must_Be_Uppercase_Single_Letter()
    {
        var act = () => DiskpartTemplateRenderer.Render(
            "assign letter={{ESP_LETTER}}",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ESP_LETTER"] = "s"
            });

        act.Should().Throw<ArgumentException>().WithMessage("*ESP_LETTER*");
    }

    private static string FindTemplateRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "templates", "diskpart");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 templates/diskpart 目录。");
    }
}
