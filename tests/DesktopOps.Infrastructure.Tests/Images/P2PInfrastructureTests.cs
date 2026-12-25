using DesktopOps.Infrastructure.Images.P2P;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class P2PInfrastructureTests
{
    [Fact]
    public void Ed2kHash_Matches_Known_MD4_Vectors()
    {
        Ed2kHash.Compute("abc"u8).Should().Be("a448017aaf21d8525fc10ae87aa6729d");
        Ed2kHash.Compute(ReadOnlySpan<byte>.Empty).Should().Be("31d6cfe0d16ae931b73c59d7e0c089c0");
    }

    [Fact]
    public void Ed2kHash_Computes_Small_File_From_Stream()
    {
        using var stream = new MemoryStream("abc"u8.ToArray());

        Ed2kHash.Compute(stream).Should().Be("a448017aaf21d8525fc10ae87aa6729d");
    }

    [Fact]
    public void DownloadConcurrency_Respects_Safe_Caps()
    {
        DownloadConcurrency.DetectParallelism().Should().BeInRange(1, DownloadConcurrency.MaxParallelSegments);
        DownloadConcurrency.DetectPeerConnections().Should().BeInRange(8, DownloadConcurrency.MaxPeerConnectionsCap);
        DownloadConcurrency.DiskCacheBytes.Should().Be(64 * 1024 * 1024);
    }

    [Fact]
    public void Ed2kServerList_Parses_Manifest_And_Skips_Invalid_Entries()
    {
        const string yaml = """
            schemaVersion: 1
            kind: ed2k.servers
            servers:
              - host: 176.123.5.89
                port: 4725
                name: Sunrise
              - host: ""
                port: 4661
              - host: 45.82.80.155
                port: 0
            """;

        var servers = Ed2kServerList.Parse(yaml);

        servers.Should().ContainSingle();
        servers[0].Host.Should().Be("176.123.5.89");
        servers[0].Port.Should().Be(4725);
    }

    [Fact]
    public void TorrentTrackerList_Parses_Manifest_And_Skips_Invalid_Entries()
    {
        const string yaml = """
            schemaVersion: 1
            kind: bt.trackers
            trackers:
              - http://tracker.example.invalid:1337/announce
              - "not a url"
              - ftp://tracker.example.invalid/announce
              - ""
              - http://tracker.example.invalid:1337/announce
              - udp://tracker.example.invalid:6969/announce
            """;

        var trackers = TorrentTrackerList.Parse(yaml);

        trackers.Should().Equal(
            "http://tracker.example.invalid:1337/announce",
            "udp://tracker.example.invalid:6969/announce");
    }

    [Fact]
    public void TorrentTrackerList_Appends_Missing_Trackers_Without_Duplicates()
    {
        const string magnet = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Win11.iso";
        var defaults = new[]
        {
            "http://tracker.example.invalid:1337/announce",
            "udp://tracker.example.invalid:6969/announce"
        };

        var withDefaults = TorrentTrackerList.AppendMissing(magnet, [], defaults);
        var again = TorrentTrackerList.AppendMissing(withDefaults, defaults, defaults);

        withDefaults.Should().Contain("&tr=" + Uri.EscapeDataString(defaults[0]));
        withDefaults.Should().Contain("&tr=" + Uri.EscapeDataString(defaults[1]));
        again.Should().Be(withDefaults);
    }
}
