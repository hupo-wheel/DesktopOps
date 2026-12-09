using DesktopOps.Core.Unattend;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Unattend;

public sealed class NetworkAddressingTests
{
    [Theory]
    [InlineData("192.168.1.20", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("255.255.255.255", true)]
    [InlineData("192.168.01.1", false)]
    [InlineData("256.1.1.1", false)]
    [InlineData("1.2.3", false)]
    [InlineData("1.2.3.4.5", false)]
    [InlineData("", false)]
    [InlineData("a.b.c.d", false)]
    public void TryParseIPv4_Validates_Strictly(string text, bool expected)
    {
        NetworkAddressing.TryParseIPv4(text, out _).Should().Be(expected);
    }

    [Fact]
    public void FormatIPv4_RoundTrips()
    {
        NetworkAddressing.TryParseIPv4("192.168.1.20", out var value).Should().BeTrue();
        NetworkAddressing.FormatIPv4(value).Should().Be("192.168.1.20");
    }

    [Theory]
    [InlineData("255.255.255.0", 24)]
    [InlineData("255.255.0.0", 16)]
    [InlineData("255.255.255.255", 32)]
    [InlineData("255.255.255.128", 25)]
    [InlineData("24", 24)]
    [InlineData("/24", 24)]
    [InlineData("32", 32)]
    public void TryParseMask_Accepts_Dotted_And_Prefix(string text, int expectedPrefix)
    {
        NetworkAddressing.TryParseMask(text, out var prefix).Should().BeTrue();
        prefix.Should().Be(expectedPrefix);
    }

    [Theory]
    [InlineData("255.0.255.0")]
    [InlineData("0")]
    [InlineData("33")]
    [InlineData("255.255.255.256")]
    [InlineData("")]
    public void TryParseMask_Rejects_Invalid(string text)
    {
        NetworkAddressing.TryParseMask(text, out _).Should().BeFalse();
    }

    [Fact]
    public void PrefixToMask_Converts()
    {
        NetworkAddressing.PrefixToMask(1).Should().Be("128.0.0.0");
        NetworkAddressing.PrefixToMask(24).Should().Be("255.255.255.0");
        NetworkAddressing.PrefixToMask(32).Should().Be("255.255.255.255");
    }

    [Fact]
    public void IsSameSubnet_Compares_Network_Bits()
    {
        NetworkAddressing.TryParseIPv4("192.168.1.10", out var first).Should().BeTrue();
        NetworkAddressing.TryParseIPv4("192.168.1.200", out var second).Should().BeTrue();
        NetworkAddressing.TryParseIPv4("192.168.2.1", out var third).Should().BeTrue();

        NetworkAddressing.IsSameSubnet(first, second, 24).Should().BeTrue();
        NetworkAddressing.IsSameSubnet(first, third, 24).Should().BeFalse();
        NetworkAddressing.IsSameSubnet(first, third, 16).Should().BeTrue();
    }

    [Theory]
    [InlineData("aa:bb:cc:dd:ee:ff", "AA-BB-CC-DD-EE-FF")]
    [InlineData("AABB.CCDD.EEFF", "AA-BB-CC-DD-EE-FF")]
    [InlineData("aa bb cc dd ee ff", "AA-BB-CC-DD-EE-FF")]
    [InlineData("aa-bb-cc-dd-ee-ff", "AA-BB-CC-DD-EE-FF")]
    public void NormalizeMac_Produces_Dash_Format(string text, string expected)
    {
        NetworkAddressing.NormalizeMac(text).Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("aa-bb-cc-dd-ee")]
    [InlineData("gg-bb-cc-dd-ee-ff")]
    [InlineData("aa-bb-cc-dd-ee-ff-00")]
    public void NormalizeMac_Rejects_Invalid(string text)
    {
        NetworkAddressing.NormalizeMac(text).Should().BeNull();
    }

    [Fact]
    public void TryParseDnsList_Accepts_Multiple()
    {
        NetworkAddressing.TryParseDnsList(" 223.5.5.5, 223.6.6.6 ", out var servers).Should().BeTrue();
        servers.Should().Equal("223.5.5.5", "223.6.6.6");
    }

    [Theory]
    [InlineData("223.5.5.5,bad")]
    [InlineData("")]
    [InlineData("1.2.3")]
    public void TryParseDnsList_Rejects_Invalid(string text)
    {
        NetworkAddressing.TryParseDnsList(text, out _).Should().BeFalse();
    }
}
