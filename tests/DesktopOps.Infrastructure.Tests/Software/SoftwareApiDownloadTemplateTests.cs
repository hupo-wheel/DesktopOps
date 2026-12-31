using System.Security.Cryptography;
using System.Text;
using DesktopOps.Infrastructure.Software;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Software;

public sealed class SoftwareApiDownloadTemplateTests
{
    [Fact]
    public void Expand_Replaces_Timestamp_Nonce_And_Md5()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        const string Nonce = "0011223344556677";

        var expanded = SoftwareApiDownloadTemplate.Expand(
            "https://example.com/api?timestamp={timestamp}&nonce={nonce}&sign={md5(nonce={nonce}&timestamp={timestamp})}",
            now,
            Nonce);

        var expectedInner = $"nonce={Nonce}&timestamp=1700000000";
#pragma warning disable CA5351 // 官方签名算法即 MD5（非加密用途）
        var expectedHash = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(expectedInner)));
#pragma warning restore CA5351
        expanded.Should().Be($"https://example.com/api?timestamp=1700000000&nonce={Nonce}&sign={expectedHash}");
    }

    [Fact]
    public void Expand_Supports_Nested_Md5_And_Leaves_Other_Text_Untouched()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(42);

        var expanded = SoftwareApiDownloadTemplate.Expand("h={md5(a={md5({nonce})}&t={timestamp})}", now, "abcd");

#pragma warning disable CA5351 // 官方签名算法即 MD5（非加密用途）
        var innerHash = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes("abcd")));
        var expected = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes($"a={innerHash}&t=42")));
#pragma warning restore CA5351
        expanded.Should().Be($"h={expected}");
    }

    [Theory]
    [InlineData("https://example.com/{foo}")]
    [InlineData("https://example.com/{")]
    [InlineData("https://example.com/}")]
    [InlineData("https://example.com/{}")]
    [InlineData("https://example.com/{md5(a}")]
    [InlineData("https://example.com/{md5(a")]
    public void Expand_Throws_FormatException_On_Invalid_Template(string template)
    {
        var act = () => SoftwareApiDownloadTemplate.Expand(template, DateTimeOffset.FromUnixTimeSeconds(1), "n");

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void CreateNonce_Returns_Sixteen_Lowercase_Hex_Digits_And_Differs()
    {
        var first = SoftwareApiDownloadTemplate.CreateNonce();
        var second = SoftwareApiDownloadTemplate.CreateNonce();

        first.Should().MatchRegex("^[0-9a-f]{16}$");
        first.Should().NotBe(second);
    }

    [Fact]
    public void Validate_Accepts_Plain_Https_Url_Without_Placeholders()
    {
        SoftwareApiDownloadTemplate.Validate("https://example.com/api/download")
            .Should().Be("https://example.com/api/download");
    }

    [Fact]
    public void Expand_Replaces_Millisecond_Timestamp_For_Signed_Headers()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
#pragma warning disable CA5351 // 官方签名算法即 MD5（非加密用途）
        var expectedSign = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes("1700000000000gameId=35")));
#pragma warning restore CA5351

        SoftwareApiDownloadTemplate.Expand("{timestamp_ms}", now, "n").Should().Be("1700000000000");
        SoftwareApiDownloadTemplate.Expand("{md5({timestamp_ms}gameId=35)}", now, "n").Should().Be(expectedSign);
        SoftwareApiDownloadTemplate.Validate("{md5({timestamp_ms}gameId=35)}").Should().MatchRegex("^[0-9a-f]{32}$");
    }
}
