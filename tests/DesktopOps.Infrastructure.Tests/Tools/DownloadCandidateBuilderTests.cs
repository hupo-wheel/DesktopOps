using DesktopOps.Infrastructure.Software;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Tools;

public sealed class DownloadCandidateBuilderTests
{
    private static RoutePolicySection Policy()
        => new()
        {
            GithubMirrors =
            [
                new GitHubMirrorDefinition { Id = "direct", Prefix = string.Empty },
                new GitHubMirrorDefinition { Id = "ghproxy", Prefix = "https://gh-proxy.com/" },
                new GitHubMirrorDefinition { Id = "ghfast", Prefix = "https://ghfast.top" }
            ]
        };

    [Fact]
    public void GitHub_Url_Expands_To_Direct_And_Mirrors()
    {
        var uri = new Uri("https://github.com/snowie2000/mactype/releases/download/v1.2025.6.9/MacTypeInstaller_2025.6.9.exe");

        var candidates = DownloadCandidateBuilder.Build(uri, Policy());

        candidates.Select(candidate => candidate.Id).Should().Equal("official", "mirror-ghproxy", "mirror-ghfast");
        candidates[1].Uri.AbsoluteUri.Should().StartWith("https://gh-proxy.com/https://github.com/");
        candidates[2].Uri.AbsoluteUri.Should().StartWith("https://ghfast.top/https://github.com/");
    }

    [Fact]
    public void Non_GitHub_Url_Uses_Direct_Only()
    {
        var uri = new Uri("https://mhoefs.eu/software_count.php?Uxtheme=UltraUXThemePatcher&id=Uxtheme");

        var candidates = DownloadCandidateBuilder.Build(uri, Policy());

        candidates.Should().ContainSingle().Which.Id.Should().Be("official");
    }
}
