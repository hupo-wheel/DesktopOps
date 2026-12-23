using DesktopOps.Core.Images;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Images;

public sealed class P2PLinkParserTests
{
    private const string Ed2kHash = "0123456789ABCDEF0123456789ABCDEF";
    private const string MagnetHash = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public void TryParseEd2k_Parses_Msdn_I_Tell_You_Format()
    {
        var link = $"ed2k://|file|zh-cn_windows_10_business_editions_version_22h2_updated_x64_dvd_1234.iso|5771149312|{Ed2kHash}|/";

        P2PLinkParser.TryParseEd2k(link, out var parsed).Should().BeTrue();
        parsed.Should().NotBeNull();
        parsed!.FileName.Should().Be("zh-cn_windows_10_business_editions_version_22h2_updated_x64_dvd_1234.iso");
        parsed.SizeBytes.Should().Be(5771149312);
        parsed.FileHashHex.Should().Be(Ed2kHash.ToLowerInvariant());
    }

    [Fact]
    public void TryParseEd2k_Accepts_Html_Anchor_And_Escaped_Pipes_And_Optional_Tags()
    {
        var text = $"<a href=\"ed2k://\\|file\\|Win11.iso\\|5000000000\\|{Ed2kHash}\\|h=SQ7LUTYUSMDBP2TVE2M7T6VUBLU324KF\\|/\">下载</a>";

        P2PLinkParser.TryParseEd2k(text, out var parsed).Should().BeTrue();
        parsed!.FileName.Should().Be("Win11.iso");
        parsed.AichRootHash.Should().Be("SQ7LUTYUSMDBP2TVE2M7T6VUBLU324KF");
    }

    [Fact]
    public void TryParseEd2k_Rejects_Server_Link()
    {
        P2PLinkParser.TryParseEd2k("ed2k://|server|207.44.222.51|4242|/", out _).Should().BeFalse();
    }

    [Fact]
    public void TryParseMagnet_Parses_Next_I_Tell_You_Format_With_Html_Entities()
    {
        var text = $"magnet:?xt=urn:btih:{MagnetHash}&amp;dn=zh-cn_windows_11_consumer_editions.iso&amp;xl=6400000000&amp;tr=udp%3A%2F%2Ftracker.example.invalid%3A80%2Fannounce";

        P2PLinkParser.TryParseMagnet(text, out var parsed).Should().BeTrue();
        parsed.Should().NotBeNull();
        parsed!.InfoHashHex.Should().Be(MagnetHash);
        parsed.DisplayName.Should().Be("zh-cn_windows_11_consumer_editions.iso");
        parsed.SizeBytes.Should().Be(6400000000);
        parsed.Trackers.Should().ContainSingle().Which.Should().Be("udp://tracker.example.invalid:80/announce");
    }

    [Fact]
    public void TryParseMagnet_Accepts_Base32_InfoHash()
    {
        var base32 = "AERUKZ4JVPG66AJDIVTYTK6N54ASGRLH";

        P2PLinkParser.TryParseMagnet($"magnet:?xt=urn:btih:{base32}", out var parsed).Should().BeTrue();
        parsed!.InfoHashHex.Should().Be(MagnetHash);
    }

    [Fact]
    public void DetectKind_Recognizes_Ed2k_Magnet_And_TorrentFile()
    {
        P2PLinkParser.DetectKind($"ed2k://|file|a.iso|100|{Ed2kHash}|/").Should().Be(ImageSourceKind.Ed2k);
        P2PLinkParser.DetectKind($"magnet:?xt=urn:btih:{MagnetHash}").Should().Be(ImageSourceKind.BitTorrent);
        P2PLinkParser.DetectKind(Path.Combine(Path.GetTempPath(), "image.torrent")).Should().Be(ImageSourceKind.BitTorrent);
        P2PLinkParser.DetectKind("https://example.invalid/install.wim").Should().BeNull();
    }

    [Fact]
    public void GetSafeDisplay_Does_Not_Leak_Magnet_Trackers()
    {
        var source = new ImageSourceDescriptor(
            ImageSourceKind.BitTorrent,
            $"magnet:?xt=urn:btih:{MagnetHash}&dn=test.iso&tr=http://private.tracker.invalid/secret");

        var display = ImageSourceDisplay.GetSafeDisplay(source);

        display.Should().StartWith("magnet:btih:01234567");
        display.Should().Contain("test.iso");
        display.Should().NotContain("private.tracker");
    }

    [Fact]
    public void Validate_Accepts_Ed2k_And_Magnet_And_Rejects_Invalid()
    {
        ImageSourceValidator.Validate(new ImageSourceDescriptor(
            ImageSourceKind.Ed2k,
            $"ed2k://|file|a.iso|100|{Ed2kHash}|/")).Should().BeEmpty();
        ImageSourceValidator.Validate(new ImageSourceDescriptor(
            ImageSourceKind.BitTorrent,
            $"magnet:?xt=urn:btih:{MagnetHash}")).Should().BeEmpty();
        ImageSourceValidator.Validate(new ImageSourceDescriptor(
            ImageSourceKind.Ed2k,
            "ed2k://|server|1.2.3.4|4661|/")).Should().NotBeEmpty();
        ImageSourceValidator.Validate(new ImageSourceDescriptor(
            ImageSourceKind.BitTorrent,
            "magnet:?dn=missing-hash")).Should().NotBeEmpty();
    }
}
