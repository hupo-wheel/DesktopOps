using DesktopOps.Core.Unattend;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Unattend;

public sealed class WindowsPasswordComplexityTests
{
    [Fact]
    public void Empty_Password_Is_Allowed()
    {
        WindowsPasswordComplexity.Validate(string.Empty, "Administrator").Should().BeEmpty();
        WindowsPasswordComplexity.Validate(null, "Administrator").Should().BeEmpty();
    }

    [Theory]
    [InlineData("Aa1!@#$")]      // 大写 + 小写 + 数字 + 符号
    [InlineData("Abcdef1")]      // 大写 + 小写 + 数字
    [InlineData("Az#12Xy")]      // 四类，且不含 Administrator 片段
    public void Valid_Passwords_Pass(string password)
    {
        WindowsPasswordComplexity.Validate(password, "Administrator").Should().BeEmpty();
    }

    [Fact]
    public void Too_Short_Is_Rejected()
    {
        var issues = WindowsPasswordComplexity.Validate("Ab1!", "Administrator");

        issues.Should().ContainSingle(item => item.Contains("6 个字符"));
    }

    [Fact]
    public void Fewer_Than_Three_Categories_Is_Rejected()
    {
        var issues = WindowsPasswordComplexity.Validate("abcdefgh", "Administrator");

        issues.Should().ContainSingle(item => item.Contains("至少三类"));
    }

    [Fact]
    public void Password_Containing_Account_Name_Is_Rejected()
    {
        // “Admin” 是 Administrator 中连续超过两个字符的片段。
        var issues = WindowsPasswordComplexity.Validate("XxxAdmin123!", "Administrator");

        issues.Should().ContainSingle(item => item.Contains("不能包含用户名"));
    }

    [Fact]
    public void Password_Containing_Three_Char_Fragment_Is_Rejected()
    {
        // “str” 是 Administrator 中的连续三个字符。
        var issues = WindowsPasswordComplexity.Validate("astr1Q!", "Administrator");

        issues.Should().ContainSingle(item => item.Contains("连续 3 个"));
    }

    [Fact]
    public void Blank_Account_Name_Is_Not_Checked()
    {
        WindowsPasswordComplexity.Validate("XxxAdmin123!", string.Empty).Should().BeEmpty();
    }

    [Fact]
    public void Multiple_Violations_Are_All_Reported()
    {
        var issues = WindowsPasswordComplexity.Validate("ab", "Administrator");

        issues.Should().HaveCount(2);
    }
}
