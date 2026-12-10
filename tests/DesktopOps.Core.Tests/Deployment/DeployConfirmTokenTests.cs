using DesktopOps.Core.Deployment;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Deployment;

public sealed class DeployConfirmTokenTests
{
    private const long Gib = 1024L * 1024 * 1024;

    [Fact]
    public void R_Token_Has_Four_Elements_Before_Capacity()
    {
        var token = DeployConfirmTokens.BuildRToken(0, 3, "WIN11", 137 * Gib + 5);

        token.Should().Be("DEPLOY-R-0-3-WIN11-137");
    }

    [Fact]
    public void R_Token_Requires_Exact_Match()
    {
        var expected = DeployConfirmTokens.BuildRToken(1, 2, "LABEL", 100 * Gib);

        DeployConfirmTokens.MatchesRToken(expected, expected).Should().BeTrue();
        DeployConfirmTokens.MatchesRToken(" " + expected + " ", expected).Should().BeTrue();
        DeployConfirmTokens.MatchesRToken(expected + "x", expected).Should().BeFalse();
        DeployConfirmTokens.MatchesRToken(null, expected).Should().BeFalse();
    }

    [Fact]
    public void Bcd_Overwrite_Token_Is_Separate_From_R_Token()
    {
        var rToken = DeployConfirmTokens.BuildRToken(0, 3, "WIN11", 100 * Gib);

        DeployConfirmTokens.MatchesBcdOverwrite(DeployConfirmTokens.BcdOverwriteToken).Should().BeTrue();
        DeployConfirmTokens.MatchesBcdOverwrite(rToken).Should().BeFalse();
        DeployConfirmTokens.MatchesRToken(DeployConfirmTokens.BcdOverwriteToken, rToken).Should().BeFalse();
    }

    [Theory]
    [InlineData("WIN-11")]
    [InlineData("WIN 11")]
    [InlineData("")]
    public void Discriminator_With_Space_Or_Dash_Is_Rejected(string discriminator)
    {
        var act = () => DeployConfirmTokens.BuildRToken(0, 3, discriminator, 100 * Gib);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Cjk_Discriminator_Is_Allowed()
    {
        var token = DeployConfirmTokens.BuildRToken(0, 3, "系统盘", 100 * Gib);

        token.Should().Be("DEPLOY-R-0-3-系统盘-100");
    }

    [Fact]
    public void Sub_Gigabyte_Partition_Is_Rejected()
    {
        var act = () => DeployConfirmTokens.BuildRToken(0, 3, "WIN11", Gib / 2);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData("系统-盘 A!", "系统盘A")]
    [InlineData("WIN 11", "WIN11")]
    [InlineData("WIN.11_x", "WIN.11_x")]
    public void Sanitize_Discriminator_Keeps_Selective_Characters(string input, string expected)
    {
        DeployConfirmTokens.SanitizeDiscriminator(input).Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!!")]
    public void Sanitize_Discriminator_Falls_Back_To_Windows(string? input)
    {
        DeployConfirmTokens.SanitizeDiscriminator(input).Should().Be("WINDOWS");
    }

    [Fact]
    public void Sanitized_Label_With_Space_Builds_Valid_Token()
    {
        var token = DeployConfirmTokens.BuildRToken(
            0,
            3,
            DeployConfirmTokens.SanitizeDiscriminator("WIN 11"),
            100 * Gib);

        token.Should().Be("DEPLOY-R-0-3-WIN11-100");
    }
}
