using System.ComponentModel;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using DesktopOps.Core.Software;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Software;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Software;

public sealed class SoftwareDownloadAndInstallTests
{
    [Fact]
    public async Task RouteSelector_Prefers_Low_Latency_Weighted_Winner()
    {
        var candidates = new[]
        {
            new DownloadCandidate("a", new Uri("https://a.example/file.exe"), false),
            new DownloadCandidate("b", new Uri("https://b.example/file.exe"), false)
        };
        var probe = new FakeProbe(candidate => candidate.Id == "a"
            ? new DownloadRouteProbeResult("a", candidate.Uri, true, TimeSpan.FromMilliseconds(20), 10_000_000, null)
            : new DownloadRouteProbeResult("b", candidate.Uri, true, TimeSpan.FromMilliseconds(100), 100_000_000, null));
        var selector = new DownloadRouteSelector(probe);

        var choice = await selector.SelectAsync(
            candidates,
            new RoutePolicySection
            {
                LatencyWeight = 0.6,
                ThroughputWeight = 0.4,
                CacheMinutes = 30
            });

        choice.RankedCandidates[0].Id.Should().Be("a");
        choice.Reason.Should().Contain("a");
        probe.CallCount.Should().Be(2);

        await selector.SelectAsync(
            candidates,
            new RoutePolicySection { LatencyWeight = 0.6, ThroughputWeight = 0.4, CacheMinutes = 30 });
        probe.CallCount.Should().Be(2, "短期结果应命中缓存");
    }

    [Fact]
    public async Task RouteSelector_Falls_Back_To_Manifest_Order_When_All_Fail()
    {
        var candidates = new[]
        {
            new DownloadCandidate("first", new Uri("https://first.example/a.exe"), false),
            new DownloadCandidate("second", new Uri("https://second.example/a.exe"), true)
        };
        var probe = new FakeProbe(candidate => new DownloadRouteProbeResult(
            candidate.Id, candidate.Uri, false, TimeSpan.Zero, 0, "timeout"));
        var selector = new DownloadRouteSelector(probe);

        var choice = await selector.SelectAsync(candidates, new RoutePolicySection { CacheMinutes = 0 });

        choice.RankedCandidates.Select(candidate => candidate.Id).Should().Equal("first", "second");
        choice.Reason.Should().Contain("回退");
    }

    [Fact]
    public async Task RouteProbe_Rejects_Empty_Or_Html_Response()
    {
        var htmlHandler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<!DOCTYPE html><html><body>error</body></html>", Encoding.UTF8, "text/html")
        });
        using var htmlClient = new HttpClient(htmlHandler);
        var htmlProbe = new HttpDownloadRouteProbe(htmlClient);
        var htmlResult = await htmlProbe.ProbeAsync(
            new DownloadCandidate("mirror", new Uri("https://mirror.example/scoop.zip"), true),
            new RoutePolicySection { ProbeTimeoutMilliseconds = 2500, ProbeBytes = 4096 });
        htmlResult.Healthy.Should().BeFalse();
        htmlResult.Error.Should().Contain("HTML");

        var emptyHandler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([])
        });
        using var emptyClient = new HttpClient(emptyHandler);
        var emptyProbe = new HttpDownloadRouteProbe(emptyClient);
        var emptyResult = await emptyProbe.ProbeAsync(
            new DownloadCandidate("mirror", new Uri("https://mirror.example/scoop.zip"), true),
            new RoutePolicySection { ProbeTimeoutMilliseconds = 2500, ProbeBytes = 4096 });
        emptyResult.Healthy.Should().BeFalse();
        emptyResult.Error.Should().Contain("为空");
    }

    [Fact]
    public async Task Downloader_Downloads_And_Caches_Direct_File()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("installer-bytes");
        var handler = new StubHttpHandler(request =>
        {
            request.RequestUri!.AbsoluteUri.Should().Be("https://example.test/setup.exe");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        });
        using var client = new HttpClient(handler);
        var selector = new FixedSelector();
        var downloader = new SoftwarePackageDownloader(client, selector, workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "demo",
            Name = "Demo",
            Download = new DownloadDefinition
            {
                Type = "direct",
                Url = "https://example.test/setup.exe",
                FileName = "setup.exe",
                Sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload))
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var first = await downloader.DownloadAsync(item, null, null);
        var second = await downloader.DownloadAsync(item, null, null);

        first.FromCache.Should().BeFalse();
        first.FilePath.Should().EndWith("setup.exe");
        File.ReadAllBytes(first.FilePath).Should().Equal(payload);
        second.FromCache.Should().BeTrue();
        selector.Candidates.Should().ContainSingle(candidate => candidate.Id == "official-example.test");
    }

    [Fact]
    public async Task Downloader_Resolves_GitHub_Release_And_Uses_Selected_Mirror()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("github-release-bytes");
        var releaseJson = """
            [
              {
                "tag_name": "v1.2.3",
                "draft": false,
                "prerelease": false,
                "assets": [
                  { "name": "App-1.2.3-win-x64.exe", "browser_download_url": "https://github.com/acme/app/releases/download/v1.2.3/App-1.2.3-win-x64.exe", "digest": null }
                ]
              }
            ]
            """;
        var seenHosts = new List<string>();
        var handler = new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!;
            seenHosts.Add(uri.Host);
            if (uri.Host == "api.github.com")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                };
            }

            uri.Host.Should().Be("mirror.example");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        });
        using var client = new HttpClient(handler);
        var selector = new FixedSelector(preferMirror: true);
        var downloader = new SoftwarePackageDownloader(client, selector, workspace.Root);
        var policy = new RoutePolicySection
        {
            GithubMirrors =
            [
                new GitHubMirrorDefinition { Id = "direct", Prefix = string.Empty },
                new GitHubMirrorDefinition { Id = "ghproxy", Prefix = "https://mirror.example/" }
            ]
        };
        var item = new SoftwareItemDefinition
        {
            Id = "app",
            Name = "App",
            Download = new DownloadDefinition
            {
                Type = "githubRelease",
                Repo = "acme/app",
                AssetRegex = "App-.*win.*\\.exe$",
                Sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload))
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var outcome = await downloader.DownloadAsync(item, policy, null);

        File.ReadAllBytes(outcome.FilePath).Should().Equal(payload);
        outcome.FilePath.Should().EndWith("App-1.2.3-win-x64.exe");
        selector.Candidates.Select(candidate => candidate.Id).Should().Contain(["github-direct", "mirror-ghproxy"]);
        selector.Candidates.Single(candidate => candidate.Id == "mirror-ghproxy").Uri.AbsoluteUri
            .Should().Be("https://mirror.example/https://github.com/acme/app/releases/download/v1.2.3/App-1.2.3-win-x64.exe");
        seenHosts.Should().Contain("mirror.example");
    }

    [Fact]
    public async Task Downloader_Falls_Back_To_Html_When_GitHub_Api_Is_Rate_Limited()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("fallback-bytes");
        var handler = new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri.StartsWith("https://api.github.com/", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }

            if (uri.EndsWith("/releases/latest", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://github.com/acme/app/releases/tag/v1.2.3")
                };
            }

            if (uri.Contains("/releases/expanded_assets/", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "<a href=\"/acme/app/releases/download/v1.2.3/App-1.2.3-win-x64.exe\">App</a>")
                };
            }

            if (uri == "https://github.com/acme/app/releases/download/v1.2.3/App-1.2.3-win-x64.exe")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload)
                };
            }

            throw new InvalidOperationException("unexpected url " + uri);
        });
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "app",
            Name = "App",
            Download = new DownloadDefinition
            {
                Type = "githubRelease",
                Repo = "acme/app",
                AssetRegex = "App-.*win.*\\.exe$",
                Sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload))
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var outcome = await downloader.DownloadAsync(item, null, null);

        File.ReadAllBytes(outcome.FilePath).Should().Equal(payload);
        outcome.FilePath.Should().EndWith("App-1.2.3-win-x64.exe");
    }

    [Fact]
    public async Task Downloader_Injects_GitHubRelease_Template_Candidates_Before_Direct()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("official-cdn-bytes");
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload));
        var releaseJson = $$"""
            [
              {
                "tag_name": "v2.0.0",
                "draft": false,
                "prerelease": false,
                "assets": [
                  { "name": "Tool_2.0.0_win_x64.exe", "browser_download_url": "https://github.com/acme/tool/releases/download/v2.0.0/Tool_2.0.0_win_x64.exe", "digest": "sha256:{{digest}}" }
                ]
              }
            ]
            """;
        var handler = new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "api.github.com")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                };
            }

            if (uri.Host == "gitee.example")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload)
                };
            }

            throw new InvalidOperationException("unexpected url " + uri);
        });
        using var client = new HttpClient(handler);
        var selector = new FixedSelector(preferMirror: true);
        var downloader = new SoftwarePackageDownloader(client, selector, workspace.Root);
        var policy = new RoutePolicySection
        {
            GithubMirrors =
            [
                new GitHubMirrorDefinition { Id = "direct", Prefix = string.Empty },
                new GitHubMirrorDefinition { Id = "ghproxy", Prefix = "https://mirror.example/" }
            ]
        };
        var item = new SoftwareItemDefinition
        {
            Id = "tool",
            Name = "Tool",
            Download = new DownloadDefinition
            {
                Type = "githubRelease",
                Repo = "acme/tool",
                AssetRegex = "Tool_.*_win_x64\\.exe$",
                Urls =
                [
                    "https://gitee.example/Tool/releases/download/{tag}/Tool%20%20_v{tag}_x64.exe",
                    "https://cdn.example/{tag}/{asset}"
                ]
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var outcome = await downloader.DownloadAsync(item, policy, null);

        selector.Candidates.Select(candidate => candidate.Id).Should().Equal(
            "mirror-gitee.example", "mirror-cdn.example", "github-direct", "mirror-ghproxy");
        selector.Candidates[0].Uri.AbsoluteUri
            .Should().Be("https://gitee.example/Tool/releases/download/v2.0.0/Tool%20%20_vv2.0.0_x64.exe");
        selector.Candidates[1].Uri.AbsoluteUri
            .Should().Be("https://cdn.example/v2.0.0/Tool_2.0.0_win_x64.exe");
        selector.Candidates[0].IsMirror.Should().BeTrue();
        selector.Candidates[2].IsMirror.Should().BeFalse();
        File.ReadAllBytes(outcome.FilePath).Should().Equal(payload);
        outcome.Message.Should().Contain("mirror-gitee.example");
    }

    [Fact]
    public async Task Downloader_Rejects_Direct_File_When_Sha256_Mismatch()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("tampered-direct-bytes");
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload)
        });
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "demo-bad-sha",
            Name = "Demo",
            Download = new DownloadDefinition
            {
                Type = "direct",
                Url = "https://example.test/setup.exe",
                FileName = "setup.exe",
                Sha256 = new string('0', 64)
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var act = () => downloader.DownloadAsync(item, null, null);

        await act.Should().ThrowAsync<SoftwareDownloadException>().WithMessage("*SHA256 校验失败*");
        File.Exists(Path.Combine(workspace.Root, "demo-bad-sha", "setup.exe")).Should().BeFalse();
        File.Exists(Path.Combine(workspace.Root, "demo-bad-sha", "setup.exe.part")).Should().BeFalse();
    }

    [Fact]
    public async Task Downloader_Rejects_When_Manifest_Sha256_Differs_From_GitHub_Digest()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("api-bytes");
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload));
        var releaseJson = $$"""
            [
              {
                "tag_name": "v1.0.0",
                "draft": false,
                "prerelease": false,
                "assets": [
                  { "name": "Tool-1.0.0.exe", "browser_download_url": "https://github.com/acme/tool/releases/download/v1.0.0/Tool-1.0.0.exe", "digest": "sha256:{{digest}}" }
                ]
              }
            ]
            """;
        var handler = new StubHttpHandler(request =>
            request.RequestUri!.Host == "api.github.com"
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                }
                : throw new InvalidOperationException("不应下载不一致的文件"));
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "tool-mismatch",
            Name = "Tool",
            Download = new DownloadDefinition
            {
                Type = "githubRelease",
                Repo = "acme/tool",
                AssetRegex = "Tool-1\\.0\\.0\\.exe$",
                Sha256 = new string('1', 64)
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var act = () => downloader.DownloadAsync(item, null, null);

        await act.Should().ThrowAsync<SoftwareDownloadException>().WithMessage("*不一致*");
        Directory.Exists(Path.Combine(workspace.Root, "tool-mismatch")).Should().BeFalse();
    }

    [Fact]
    public async Task Downloader_Rejects_GitHub_Asset_Without_Digest_When_Manifest_Sha256_Missing()
    {
        using var workspace = new TestWorkspace();
        var releaseJson = """
            [
              {
                "tag_name": "v1.0.0",
                "draft": false,
                "prerelease": false,
                "assets": [
                  { "name": "Tool-1.0.0.exe", "browser_download_url": "https://github.com/acme/tool/releases/download/v1.0.0/Tool-1.0.0.exe" }
                ]
              }
            ]
            """;
        var handler = new StubHttpHandler(request =>
            request.RequestUri!.Host == "api.github.com"
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                }
                : throw new InvalidOperationException("不应在无法校验时下载"));
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "tool-no-digest",
            Name = "Tool",
            Download = new DownloadDefinition
            {
                Type = "githubRelease",
                Repo = "acme/tool",
                AssetRegex = "Tool-1\\.0\\.0\\.exe$"
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var act = () => downloader.DownloadAsync(item, null, null);

        await act.Should().ThrowAsync<SoftwareDownloadException>().WithMessage("*未获得可校验的 SHA256*");
        Directory.Exists(Path.Combine(workspace.Root, "tool-no-digest")).Should().BeFalse();
    }

    [Fact]
    public async Task Downloader_Rejects_Html_Fallback_When_Manifest_Sha256_Missing()
    {
        using var workspace = new TestWorkspace();
        var handler = new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri.StartsWith("https://api.github.com/", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }

            if (uri.EndsWith("/releases/latest", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://github.com/acme/app/releases/tag/v1.2.3")
                };
            }

            if (uri.Contains("/releases/expanded_assets/", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "<a href=\"/acme/app/releases/download/v1.2.3/App-1.2.3-win-x64.exe\">App</a>")
                };
            }

            throw new InvalidOperationException("不应在无法校验时回退下载：" + uri);
        });
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "app-html-no-sha",
            Name = "App",
            Download = new DownloadDefinition
            {
                Type = "githubRelease",
                Repo = "acme/app",
                AssetRegex = "App-.*win.*\\.exe$"
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var act = () => downloader.DownloadAsync(item, null, null);

        await act.Should().ThrowAsync<SoftwareDownloadException>()
            .WithMessage("*拒绝在无法校验时回退 HTML 下载*");
    }

    [Fact]
    public async Task Downloader_Accepts_When_Manifest_Sha256_Matches_GitHub_Digest_Case_Insensitively()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("matching-bytes");
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload));
        var releaseJson = $$"""
            [
              {
                "tag_name": "v1.0.0",
                "draft": false,
                "prerelease": false,
                "assets": [
                  { "name": "Tool-1.0.0.exe", "browser_download_url": "https://github.com/acme/tool/releases/download/v1.0.0/Tool-1.0.0.exe", "digest": "sha256:{{digest}}" }
                ]
              }
            ]
            """;
        var handler = new StubHttpHandler(request =>
        {
            if (request.RequestUri!.Host == "api.github.com")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                };
            }

            request.RequestUri.AbsoluteUri.Should().Be(
                "https://github.com/acme/tool/releases/download/v1.0.0/Tool-1.0.0.exe");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        });
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "tool-matching-sha",
            Name = "Tool",
            Download = new DownloadDefinition
            {
                Type = "githubRelease",
                Repo = "acme/tool",
                AssetRegex = "Tool-1\\.0\\.0\\.exe$",
                Sha256 = digest.ToUpperInvariant()
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var outcome = await downloader.DownloadAsync(item, null, null);

        File.ReadAllBytes(outcome.FilePath).Should().Equal(payload);
    }

    [Fact]
    public async Task Downloader_Replaces_Corrupted_Cached_File_Instead_Of_Reusing()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("fresh-bytes");
        var cacheDirectory = Path.Combine(workspace.Root, "demo-cache");
        Directory.CreateDirectory(cacheDirectory);
        await File.WriteAllTextAsync(Path.Combine(cacheDirectory, "setup.exe"), "corrupted-cache");
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload)
        });
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "demo-cache",
            Name = "Demo",
            Download = new DownloadDefinition
            {
                Type = "direct",
                Url = "https://example.test/setup.exe",
                FileName = "setup.exe",
                Sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload))
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var outcome = await downloader.DownloadAsync(item, null, null);

        outcome.FromCache.Should().BeFalse("缓存文件哈希不匹配时应重新下载");
        File.ReadAllBytes(outcome.FilePath).Should().Equal(payload);
    }

    [Fact]
    public async Task Downloader_Fails_Over_When_Template_Candidate_Fails_Digest()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("github-direct-bytes");
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload));
        var releaseJson = $$"""
            [
              {
                "tag_name": "0.19.6",
                "draft": false,
                "prerelease": false,
                "assets": [
                  { "name": "Star_Setup_0.19.6_x64.exe", "browser_download_url": "https://github.com/acme/app/releases/download/0.19.6/Star_Setup_0.19.6_x64.exe", "digest": "sha256:{{digest}}" }
                ]
              }
            ]
            """;
        var handler = new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "api.github.com")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                };
            }

            if (uri.Host == "cdn.example")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Encoding.UTF8.GetBytes("tampered-bytes"))
                };
            }

            uri.AbsoluteUri.Should().Be("https://github.com/acme/app/releases/download/0.19.6/Star_Setup_0.19.6_x64.exe");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        });
        using var client = new HttpClient(handler);
        var selector = new FixedSelector(preferMirror: true);
        var downloader = new SoftwarePackageDownloader(client, selector, workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "app",
            Name = "App",
            Download = new DownloadDefinition
            {
                Type = "githubRelease",
                Repo = "acme/app",
                AssetRegex = "Star_Setup_.*_x64\\.exe$",
                Urls = ["https://cdn.example/Star_Setup_{tag}_x64.exe"]
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var outcome = await downloader.DownloadAsync(item, null, null);

        selector.Candidates.Select(candidate => candidate.Id).Should().Equal("mirror-cdn.example", "github-direct");
        File.ReadAllBytes(outcome.FilePath).Should().Equal(payload);
        outcome.Message.Should().Contain("github-direct");
    }

    [Fact]
    public async Task Downloader_Direct_Candidates_Are_Named_By_Host_And_Mirrors_Filtered_By_Hosts()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("direct-bytes");
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload)
        });
        using var client = new HttpClient(handler);
        var selector = new FixedSelector();
        var downloader = new SoftwarePackageDownloader(client, selector, workspace.Root);
        var policy = new RoutePolicySection
        {
            Mirrors =
            [
                new GitHubMirrorDefinition { Id = "proxy", Prefix = "https://mirror.example/", Hosts = ["github.com"] }
            ]
        };
        var item = new SoftwareItemDefinition
        {
            Id = "demo",
            Name = "Demo",
            Download = new DownloadDefinition
            {
                Type = "direct",
                Url = "https://github.com/acme/demo/releases/download/v1/demo.exe",
                Urls = ["https://mirrors.huaweicloud.com/demo/demo.exe"],
                FileName = "demo.exe"
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        await downloader.DownloadAsync(item, policy, null);

        selector.Candidates.Select(candidate => candidate.Id).Should().Equal(
            "official-github.com", "mirror-proxy-github.com", "official-mirrors.huaweicloud.com");
        selector.Candidates.Single(candidate => candidate.Id == "mirror-proxy-github.com")
            .Uri.AbsoluteUri.Should()
            .Be("https://mirror.example/https://github.com/acme/demo/releases/download/v1/demo.exe");
    }

    [Fact]
    public async Task InstallService_DryRun_Never_Downloads_Or_Runs()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["vscode"], DryRun: true));

        result.Succeeded.Should().BeTrue();
        result.DryRun.Should().BeTrue();
        result.Steps.Should().ContainSingle();
        downloader.Requests.Should().BeEmpty();
        runner.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallPackage_When_WingetExecutableMissing_Returns_Actionable_Message()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => throw new Win32Exception(2, "系统找不到指定的文件。"));
        var manifestPath = Path.Combine(workspace.Root, "catalog.yaml");
        await File.WriteAllTextAsync(manifestPath, """
            schemaVersion: 1
            kind: desktopops.software-catalog
            metadata:
              id: winget-missing-test
              requiresApproval: true
            items:
              - id: openal-runtime
                name: OpenAL
                publisher: Creative Technology
                version: latest
                category: 运行库
                phase: 0
                download:
                  type: winget
                  packageId: CreativeTechnology.OpenAL
                install:
                  kind: winget
                  args: '--silent'
                  successExitCodes: [0]
            """);
        var service = new SoftwareInstallService(
            manifestPath, downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallPackageAsync("openal-runtime");

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("无法启动 winget.exe").And.Contain("App Installer").And.Contain("官方直链");
        downloader.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallPackage_Vcredist2005_PassesQuoteFreeInnerCommand()
    {
        using var workspace = new TestWorkspace();
        var pkg = Path.Combine(workspace.Root, "vcredist_x86.exe");
        await File.WriteAllBytesAsync(pkg, [0x4D, 0x5A, 0x01]);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, "ok", string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), new FakeDownloader(workspace.Root), runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallPackageAsync("vcredist-2005-x86", pkg);

        result.Succeeded.Should().BeTrue(result.Message);
        var call = runner.Requests.Last();
        call.FileName.Should().Be(Path.GetFullPath(pkg));
        call.Arguments.Should().Equal("/Q", "/C:msiexec /i vcredist.msi /quiet /norestart");
        call.Arguments.Should().OnlyContain(argument => !argument.Contains('"'));
    }

    [Fact]
    public async Task InstallPackage_DirectZipWithEntryFile_RunsInnerInstaller()
    {
        using var workspace = new TestWorkspace();
        var zipPath = Path.Combine(workspace.Root, "oalinst.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("oalinst.exe");
            await using var stream = entry.Open();
            await stream.WriteAsync(new byte[] { 0x4D, 0x5A, 0x00, 0x01 });
        }

        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), new FakeDownloader(workspace.Root), runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallPackageAsync("openal-runtime", zipPath);

        result.Succeeded.Should().BeTrue(result.Message);
        result.Message.Should().Contain("oalinst.exe");
        var call = runner.Requests.Last();
        call.FileName.Should().EndWith("oalinst.exe");
        call.Arguments.Should().Equal("/s");
        File.Exists(call.FileName).Should().BeTrue();
    }

    [Fact]
    public async Task Downloader_Direct_WithHeaders_Sends_Headers_On_ProbeCandidate_And_Download()
    {
        using var workspace = new TestWorkspace();
        var payload = new byte[1024];
        new Random(7).NextBytes(payload);
        var seenReferer = new List<string?>();
        var handler = new StubHttpHandler(request =>
        {
            seenReferer.Add(request.Headers.TryGetValues("Referer", out var values) ? values.FirstOrDefault() : null);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
        });
        using var client = new HttpClient(handler);
        var selector = new FixedSelector();
        var downloader = new SoftwarePackageDownloader(client, selector, workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "physx-test",
            Name = "PhysX Test",
            Download = new DownloadDefinition
            {
                Type = "direct",
                Url = "https://us.download.nvidia.com/Windows/x/PhysX.exe",
                Headers = new Dictionary<string, string> { ["Referer"] = "https://www.nvidia.com/" },
                Sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload))
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var outcome = await downloader.DownloadAsync(item, null, null);

        File.Exists(outcome.FilePath).Should().BeTrue();
        selector.Candidates.Should().ContainSingle();
        selector.Candidates[0].Headers!["Referer"].Should().Be("https://www.nvidia.com/");
        seenReferer.Should().ContainSingle().Which.Should().Be("https://www.nvidia.com/");
    }

    [Fact]
    public async Task Downloader_Direct_Retries_On_Transient_Dns_Failure()
    {
        using var workspace = new TestWorkspace();
        var payload = new byte[2048];
        new Random(11).NextBytes(payload);
        var calls = 0;
        var handler = new StubHttpHandler(_ =>
        {
            calls++;
            if (calls == 1)
            {
                throw new HttpRequestException(
                    "不知道这样的主机。 (download.microsoft.com:443)",
                    new SocketException((int)SocketError.HostNotFound));
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
        });
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "vcredist-retry",
            Name = "VCRedist Retry",
            Download = new DownloadDefinition
            {
                Type = "direct",
                Url = "https://download.microsoft.com/download/x/vcredist_x86.EXE",
                Sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload))
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var outcome = await downloader.DownloadAsync(item, null, null);

        calls.Should().Be(2, "首次 DNS 失败应自动重试一次后成功");
        File.ReadAllBytes(outcome.FilePath).Should().Equal(payload);
    }

    [Fact]
    public async Task Downloader_Direct_Does_Not_Retry_On_Sha256_Mismatch()
    {
        using var workspace = new TestWorkspace();
        var payload = new byte[512];
        new Random(13).NextBytes(payload);
        var calls = 0;
        var handler = new StubHttpHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
        });
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "vcredist-badsha",
            Name = "VCRedist BadSha",
            Download = new DownloadDefinition
            {
                Type = "direct",
                Url = "https://download.microsoft.com/download/y/vcredist_x86.EXE",
                Sha256 = new string('a', 64)
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var act = async () => await downloader.DownloadAsync(item, null, null);

        await act.Should().ThrowAsync<SoftwareDownloadException>().WithMessage("*SHA256*");
        calls.Should().Be(1, "SHA256 校验失败是确定性错误，不应重试");
    }

    [Fact]
    public async Task InstallService_DryRun_Lists_PostInstall_Actions_Without_Running()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["python"], DryRun: true));

        result.Succeeded.Should().BeTrue();
        var step = result.Steps.Should().ContainSingle().Subject;
        step.Message.Should().Contain("装后：");
        step.Message.Should().Contain("配置软件源镜像");
        step.Message.Should().Contain("写入 pwsh 补全配置");
        downloader.Requests.Should().BeEmpty();
        runner.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallService_Runs_Exe_After_Download()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, "ok", string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["vscode"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        downloader.Requests.Should().ContainSingle(request => request.Id == "vscode");
        var call = runner.Requests.Should().ContainSingle().Subject;
        call.FileName.Should().EndWith("vscode.exe");
        call.Arguments.Should().Contain(argument => argument.Contains("/VERYSILENT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InstallService_Uses_Winget_And_Reports_Reboot()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(3010, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["7zip"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        result.RebootRequired.Should().BeTrue();
        result.Message.Should().Contain("不会自动重启");
        downloader.Requests.Should().BeEmpty();
        var call = runner.Requests.Last();
        call.FileName.Should().Be("winget");
        call.Arguments.Should().ContainInOrder("install", "--id", "7zip.7zip", "-e");
    }

    [Fact]
    public async Task InstallService_Skips_Manual_Items_Without_Running_Process()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["vmware-workstation"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        result.Steps.Should().ContainSingle(step => step.Skipped);
        runner.Requests.Should().BeEmpty();
        downloader.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallService_Downloads_Package_Then_Installs_On_Separate_Call()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, "ok", string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var download = await service.DownloadPackageAsync("vscode");

        download.Succeeded.Should().BeTrue();
        download.FilePath.Should().NotBeNullOrWhiteSpace();
        downloader.Requests.Should().ContainSingle(request => request.Id == "vscode");
        runner.Requests.Should().BeEmpty("仅下载时不应执行安装器");

        var install = await service.InstallPackageAsync("vscode", download.FilePath);

        install.Succeeded.Should().BeTrue();
        runner.Requests.Should().ContainSingle(request => request.FileName.EndsWith("vscode.exe", StringComparison.Ordinal));
        downloader.Requests.Should().ContainSingle("安装已下载包时不应重复下载");
    }

    [Fact]
    public async Task InstallService_Winget_Item_Is_Ready_Without_PreDownload_And_Installs_By_Button()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var ready = await service.DownloadPackageAsync("7zip");

        ready.Succeeded.Should().BeTrue();
        ready.Skipped.Should().BeTrue();
        ready.FilePath.Should().BeNull();
        downloader.Requests.Should().BeEmpty();
        runner.Requests.Should().BeEmpty();

        var install = await service.InstallPackageAsync("7zip");

        install.Succeeded.Should().BeTrue();
        runner.Requests.Should().ContainSingle(request => request.FileName == "winget" && request.Arguments.Contains("install"));
    }

    [Fact]
    public async Task InstallService_Installs_Ww_CliManager_After_Development_Phase()
    {
        using var workspace = new TestWorkspace();
        var python = workspace.CreateFile(Path.Combine("python", "python.exe"), "fake");
        var pythonScriptsUv = workspace.CreateFile(Path.Combine("python", "Scripts", "uv.exe"), "fake");
        var pwshProfile = workspace.CreateDirectory("pwsh-profile");
        var appendedPaths = new List<string>();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(request =>
        {
            if (request.Arguments.SequenceEqual(ExecutionPolicyProbeArgs))
            {
                return new ProcessResult(0, "RemoteSigned", string.Empty, TimeSpan.FromSeconds(1));
            }

            if (IsPythonRequest(request) && request.Arguments.Contains("config"))
            {
                return request.Arguments.Contains("get")
                    ? new ProcessResult(1, string.Empty, "No such key", TimeSpan.FromSeconds(1))
                    : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
            }

            if (IsPythonRequest(request) && request.Arguments.Contains("completion"))
            {
                return new ProcessResult(0, "# pip powershell completion start", string.Empty, TimeSpan.FromSeconds(1));
            }

            if (request.Arguments.Contains("--show-completion"))
            {
                return new ProcessResult(0, "Register-ArgumentCompleter -Native -CommandName 'ww' { }", string.Empty, TimeSpan.FromSeconds(1));
            }

            if (IsUvRequest(request))
            {
                if (request.Arguments.Contains("generate-shell-completion"))
                {
                    return new ProcessResult(0, "Register-ArgumentCompleter -Native -CommandName 'uv' { }", string.Empty, TimeSpan.FromSeconds(1));
                }

                if (request.Arguments.Contains("list"))
                {
                    return new ProcessResult(0, "ww-manager v0.1.0\n- ww", string.Empty, TimeSpan.FromSeconds(1));
                }

                return new ProcessResult(0, "installed", string.Empty, TimeSpan.FromSeconds(1));
            }

            return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
        });
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            routeSelector: CreatePipRouteSelector(),
            userPathAppender: appendedPaths.Add,
            pythonExecutablePath: python,
            pwshProfileDirectory: pwshProfile);

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["haiyu"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        var calls = runner.Requests;
        var haiyuIndex = calls.FindIndex(request => request.FileName.EndsWith("haiyu.exe", StringComparison.OrdinalIgnoreCase));
        var pipConfigSetIndex = calls.FindIndex(request => IsPythonRequest(request) && request.Arguments.Contains("config") && request.Arguments.Contains("set"));
        var pipInstallIndex = calls.FindIndex(request => IsPythonRequest(request) && request.Arguments.Contains("install"));
        var uvInstallIndex = calls.FindIndex(request => IsUvRequest(request) && request.Arguments.Contains("tool") && request.Arguments.Contains("install"));
        var uvListIndex = calls.FindIndex(request => IsUvRequest(request) && request.Arguments.Contains("list"));
        haiyuIndex.Should().BeGreaterThanOrEqualTo(0);
        pipConfigSetIndex.Should().BeGreaterThan(haiyuIndex, "uv 的 pip 源配置在 P6 执行，晚于 P4 的 haiyu");
        pipInstallIndex.Should().BeGreaterThan(pipConfigSetIndex, "先写入测速选优的 pip 源，再执行 pip install");
        uvInstallIndex.Should().BeGreaterThan(pipInstallIndex);
        uvListIndex.Should().BeGreaterThan(uvInstallIndex);

        calls[pipConfigSetIndex].FileName.Should().Be(Path.GetFullPath(python));
        calls[pipConfigSetIndex].Arguments.Should().Equal("-m", "pip", "config", "set", "global.index-url", "https://pypi.tuna.tsinghua.edu.cn/simple");
        calls[pipInstallIndex].FileName.Should().Be(Path.GetFullPath(python));
        calls[pipInstallIndex].Arguments.Should().ContainInOrder("-m", "pip", "install");
        calls[pipInstallIndex].Arguments.Should().Contain(["uv", "--upgrade"]);
        calls[uvInstallIndex].FileName.Should().Be(Path.GetFullPath(pythonScriptsUv), "uvTool 应能从 Python 同级 Scripts 目录定位 pip 安装的 uv.exe");
        calls[uvInstallIndex].Arguments.Should().ContainInOrder("tool", "install", "ww-manager");
        calls[uvInstallIndex].Arguments.Should().ContainInOrder("--default-index", "https://pypi.tuna.tsinghua.edu.cn/simple");

        appendedPaths.Should().ContainSingle(path => path == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"));
        result.Steps.Single(step => step.PackageId == "python").Message.Should().Contain("PowerShell 补全");
        var uvStep = result.Steps.Single(step => step.PackageId == "uv");
        uvStep.Succeeded.Should().BeTrue();
        uvStep.Message.Should().Contain("已配置 global.index-url → tuna");
        var wwStep = result.Steps.Single(step => step.PackageId == "ww-climanager");
        wwStep.Succeeded.Should().BeTrue();
        wwStep.Message.Should().Contain("uv tool list");
        wwStep.Message.Should().Contain("默认索引：tuna");
        File.Exists(Path.Combine(pwshProfile, "completions", "uv.ps1")).Should().BeTrue();
        File.Exists(Path.Combine(pwshProfile, "completions", "pip.ps1")).Should().BeTrue();
        File.Exists(Path.Combine(pwshProfile, "completions", "ww.ps1")).Should().BeTrue();
        File.ReadAllText(Path.Combine(pwshProfile, "Profile.ps1")).Should().Contain(ShellCompletionPostInstaller.ManagedBlockStart);
    }

    [Fact]
    public async Task InstallService_UserBinZip_Strips_Single_Root_And_Is_Idempotent()
    {
        using var workspace = new TestWorkspace();
        var userBin = workspace.CreateDirectory("userbin");
        var appendedPaths = new List<string>();
        var manifest = workspace.CreateFile("catalog.yaml", """
            schemaVersion: 1
            kind: desktopops.software-catalog
            metadata:
              id: test
              requiresApproval: true
            items:
              - id: portablesample
                name: Portable Sample
                publisher: Test
                version: latest
                category: 开发
                phase: 6
                download:
                  type: direct
                  url: 'https://example.com/portable.zip'
                  fileName: portable.zip
                install:
                  kind: userBinZip
                  successExitCodes: [0]
            """);
        var downloader = new FakeDownloader(workspace.Root, userBinZipEntries: ["portable-x64/tool.exe", "portable-x64/toolx.exe"]);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            manifest,
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            userBinDirectory: userBin,
            userPathAppender: appendedPaths.Add);

        var first = await service.InstallPackageAsync("portablesample");
        var second = await service.InstallPackageAsync("portablesample");

        first.Succeeded.Should().BeTrue();
        first.Message.Should().Contain("已解压 2 个文件");
        second.Succeeded.Should().BeTrue(second.Message);
        File.Exists(Path.Combine(userBin, "tool.exe")).Should().BeTrue();
        File.Exists(Path.Combine(userBin, "toolx.exe")).Should().BeTrue();
        Directory.Exists(Path.Combine(userBin, "portable-x64")).Should().BeFalse("单一顶层目录应被去掉");
        appendedPaths.Should().HaveCount(2).And.OnlyContain(path => path == userBin);
    }

    [Fact]
    public async Task InstallService_UvTool_Reports_Clear_Error_When_Uv_Missing()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(request => IsUvRequest(request)
            ? throw new System.ComponentModel.Win32Exception("The system cannot find the file specified")
            : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var step = await service.InstallPackageAsync("ww-climanager");

        step.Succeeded.Should().BeFalse();
        step.Message.Should().Contain("uv");
    }

    [Fact]
    public async Task InstallService_UvTool_Fails_When_Tool_List_Misses_Package()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(request =>
        {
            if (IsUvRequest(request))
            {
                return request.Arguments.Contains("list")
                    ? new ProcessResult(0, "No tools installed", string.Empty, TimeSpan.FromSeconds(1))
                    : new ProcessResult(0, "installed", string.Empty, TimeSpan.FromSeconds(1));
            }

            return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
        });
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var step = await service.InstallPackageAsync("ww-climanager");

        step.Succeeded.Should().BeFalse();
        step.Message.Should().Contain("uv tool list");
    }

    private static bool IsUvRequest(ProcessRequest request)
        => request.FileName == "uv" || request.FileName.EndsWith("uv.exe", StringComparison.OrdinalIgnoreCase);

    private static bool IsPythonRequest(ProcessRequest request)
        => Path.GetFileNameWithoutExtension(request.FileName).Equals("python", StringComparison.OrdinalIgnoreCase);

    private static readonly string[] ExecutionPolicyProbeArgs = ["-NoProfile", "-NonInteractive", "-Command", "Get-ExecutionPolicy"];

    private static DownloadRouteSelector CreatePipRouteSelector()
        => new DownloadRouteSelector(new FakeProbe(candidate =>
        {
            if (candidate.Id == "tuna")
            {
                return new DownloadRouteProbeResult(candidate.Id, candidate.Uri, true, TimeSpan.FromMilliseconds(20), 5_000_000, null);
            }

            if (candidate.Id == "official")
            {
                return new DownloadRouteProbeResult(candidate.Id, candidate.Uri, true, TimeSpan.FromMilliseconds(50), 2_000_000, null);
            }

            return new DownloadRouteProbeResult(candidate.Id, candidate.Uri, false, TimeSpan.Zero, 0, "timeout");
        }));

    [Fact]
    public async Task InstallService_Uses_User_Provided_EspNet_Path()
    {
        using var workspace = new TestWorkspace();
        var inbox = workspace.CreateDirectory("inbox");
        var installerPath = workspace.CreateFile(Path.Combine("my-downloads", "user-chosen-ensp-setup.exe"), "user-file");
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            inboxDirectory: inbox);
        var request = new SoftwareSelectionRequest(["ensp"], DryRun: false)
        {
            UserProvidedFiles = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ensp"] = installerPath
            }
        };

        var result = await service.InstallSelectionAsync(request);

        result.Succeeded.Should().BeTrue();
        downloader.Requests.Should().NotContain(request => request.Id == "ensp");
        runner.Requests.Should().Contain(request => request.FileName == Path.GetFullPath(installerPath));
    }

    [Fact]
    public async Task InstallService_Runs_EspNet_From_Local_Inbox_Without_Downloading()
    {
        using var workspace = new TestWorkspace();
        var inbox = workspace.CreateDirectory("inbox");
        var installerPath = workspace.CreateFile(
            Path.Combine("inbox", "eNSP V100R003C00SPC100 Setup.exe"),
            "user-provided-official-installer");
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            inboxDirectory: inbox);

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["ensp"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        downloader.Requests.Should().NotContain(request => request.Id == "ensp");
        runner.Requests.Should().Contain(request => request.FileName == installerPath);
    }

    [Fact]
    public async Task InstallService_Fails_EspNet_When_Local_Inbox_Missing_Package()
    {
        using var workspace = new TestWorkspace();
        var inbox = workspace.CreateDirectory("inbox");
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            inboxDirectory: inbox);

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["ensp"], DryRun: false));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("本地收件箱");
        downloader.Requests.Should().NotContain(request => request.Id == "ensp");
    }

    [Fact]
    public async Task InstallService_Stops_On_Failure_ExitCode()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(1, string.Empty, "boom", TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["vscode"], DryRun: false));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("退出码 1");
    }

    [Fact]
    public void DesktopShortcutRenamer_Renames_Matching_Shortcuts_And_Keeps_Others()
    {
        using var workspace = new TestWorkspace();
        var desktop = workspace.CreateDirectory("desktop");
        var simplified = workspace.CreateFile(Path.Combine("desktop", "异环.lnk"), "shortcut-1");
        var prefixed = workspace.CreateFile(Path.Combine("desktop", "异环官方启动器.lnk"), "shortcut-2");
        var other = workspace.CreateFile(Path.Combine("desktop", "其他软件.lnk"), "shortcut-3");

        var outcomes = DesktopShortcutRenamer.Apply(
            [new DesktopShortcutRenameDefinition { From = "异环", To = "異環" }],
            [desktop]);

        outcomes.Should().HaveCount(2).And.OnlyContain(outcome => outcome.Renamed);
        File.Exists(simplified).Should().BeFalse();
        File.Exists(prefixed).Should().BeFalse();
        File.ReadAllText(Path.Combine(desktop, "異環.lnk")).Should().Be("shortcut-1");
        File.ReadAllText(Path.Combine(desktop, "異環官方启动器.lnk")).Should().Be("shortcut-2");
        File.ReadAllText(other).Should().Be("shortcut-3");
    }

    [Fact]
    public async Task InstallService_Renames_Nte_Desktop_Shortcut_After_Install()
    {
        using var workspace = new TestWorkspace();
        var desktop = workspace.CreateDirectory("desktop");
        var simplified = workspace.CreateFile(Path.Combine("desktop", "异环.lnk"), "shortcut");
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, "ok", string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            desktopDirectories: [desktop]);

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["nte-official"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        File.Exists(simplified).Should().BeFalse();
        File.Exists(Path.Combine(desktop, "異環.lnk")).Should().BeTrue();
        result.Steps.Should().ContainSingle().Which.Message.Should().Contain("異環.lnk");
    }

    [Fact]
    public async Task InstallService_Uses_Winget_Metadata_And_Routed_Download_For_Winget_Item()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var expectedSha = new string('a', 64);
        var runner = new FakeProcessRunner(request => request.FileName == "winget"
            ? new ProcessResult(0, $"""
                Found 7-Zip [7zip.7zip]
                Installer Url: https://example.test/7zip-setup.exe
                Installer Type: nullsoft
                Installer SHA256: {expectedSha}
                """, string.Empty, TimeSpan.FromSeconds(1))
            : new ProcessResult(0, "ok", string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["7zip"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        result.Steps.Should().ContainSingle().Which.Message.Should().Contain("BGP 选路下载");
        downloader.Requests.Should().ContainSingle(request => request.Id == "7zip"
            && request.Download!.Url == "https://example.test/7zip-setup.exe"
            && request.Download.Sha256 == expectedSha);
        var showCall = runner.Requests.First(call => call.FileName == "winget" && call.Arguments.Contains("show"));
        showCall.Arguments.Should().Contain("--source");
        showCall.Arguments.Should().ContainInOrder("--source", "winget");
        showCall.Timeout.Should().Be(TimeSpan.FromSeconds(45));
        var installerCall = runner.Requests.Last();
        installerCall.FileName.Should().EndWith("7zip.exe");
        installerCall.Arguments.Should().Contain("/S");
    }

    [Fact]
    public async Task InstallService_Winget_Routing_Show_Failure_Falls_Back_With_Reason_And_Rich_ExitCode_Summary()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var secretOutput = new string('x', 400) + " password=supersecretvalue";
        var runner = new FakeProcessRunner(request =>
        {
            if (request.Arguments.Contains("show"))
            {
                return new ProcessResult(1, "No package found matching input criteria.", string.Empty, TimeSpan.FromSeconds(1));
            }

            return new ProcessResult(-2147024891, "header\r\n" + secretOutput, string.Empty, TimeSpan.FromSeconds(1));
        });
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallPackageAsync("7zip");

        result.Succeeded.Should().BeFalse();
        downloader.Requests.Should().BeEmpty();
        result.Message.Should().StartWith("路由直装未执行（winget show 退出码 1");
        result.Message.Should().Contain("），回退 winget install：退出码 -2147024891 (0x80070005)：");
        result.Message.Should().NotContain("supersecretvalue");
        result.Message.Should().Contain("<redacted:");
        var installCall = runner.Requests.Last(call => call.FileName == "winget" && call.Arguments.Contains("install"));
        installCall.Arguments.Should().ContainInOrder("--source", "winget");
    }

    [Fact]
    public async Task InstallService_Winget_Timeout_Message_Includes_Output_Summary()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(request =>
            request.Arguments.Contains("show")
                ? new ProcessResult(1, string.Empty, string.Empty, TimeSpan.FromSeconds(1))
                : new ProcessResult(-1, "still downloading packages", "some progress", TimeSpan.FromSeconds(60), TimedOut: true));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallPackageAsync("7zip");

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("安装超时。");
        result.Message.Should().Contain("still downloading packages some progress");
    }

    [Fact]
    public async Task InstallService_Winget_Routing_Invalid_Sha_Skips_Download_And_Runs_Native_Winget()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(request => request.Arguments.Contains("show")
            ? new ProcessResult(0, """
                Installer Url: https://example.test/7zip-setup.exe
                Installer Type: nullsoft
                Installer SHA256: abc
                """, string.Empty, TimeSpan.FromSeconds(1))
            : new ProcessResult(0, "ok", string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallPackageAsync("7zip");

        result.Succeeded.Should().BeTrue();
        downloader.Requests.Should().BeEmpty("SHA256 非法时不得经路由下载，应回退 winget 自校哈希");
        var installCall = runner.Requests.Should().ContainSingle(request =>
            request.FileName == "winget" && request.Arguments.Contains("install")).Subject;
        installCall.Arguments.Should().ContainInOrder("--source", "winget");
    }

    [Fact]
    public async Task Downloader_GitHubRelease_Invalid_Json_Is_Wrapped_As_SoftwareDownloadException()
    {
        using var workspace = new TestWorkspace();
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>bad gateway</html>", Encoding.UTF8, "application/json")
        });
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "app",
            Name = "App",
            Download = new DownloadDefinition
            {
                Type = "githubRelease",
                Repo = "acme/app",
                AssetRegex = "App-.*\\.exe$",
                Sha256 = new string('b', 64)
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var act = () => downloader.DownloadAsync(item, null, null);

        await act.Should().ThrowAsync<SoftwareDownloadException>()
            .WithMessage("*非预期 JSON*acme/app*");
    }

    [Fact]
    public async Task Downloader_GitHubRelease_Endpoint_Timeout_Continues_To_Next_Endpoint()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("mirror-payload");
        var sha = Convert.ToHexStringLower(SHA256.HashData(payload));
        var releaseJson = $$"""
            [
              {
                "tag_name": "v1.0.0",
                "draft": false,
                "prerelease": false,
                "assets": [
                  { "name": "App-1.0.0-win.exe", "browser_download_url": "https://github.com/acme/app/releases/download/v1.0.0/App-1.0.0-win.exe", "digest": "sha256:{{sha}}" }
                ]
              }
            ]
            """;
        var handler = new StubHttpHandler(request =>
        {
            if (request.RequestUri!.Host == "api.github.com")
            {
                throw new TaskCanceledException("simulated endpoint timeout");
            }

            if (request.RequestUri.Host == "mirror.example"
                && request.RequestUri.AbsolutePath.StartsWith("/https://api.github.com/", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        });
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), workspace.Root);
        var policy = new RoutePolicySection
        {
            GithubMirrors = [new GitHubMirrorDefinition { Id = "ghproxy", Prefix = "https://mirror.example/" }]
        };
        var item = new SoftwareItemDefinition
        {
            Id = "app",
            Name = "App",
            Download = new DownloadDefinition
            {
                Type = "githubRelease",
                Repo = "acme/app",
                AssetRegex = "App-.*\\.exe$"
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var outcome = await downloader.DownloadAsync(item, policy, null);

        outcome.FilePath.Should().NotBeNullOrWhiteSpace();
        File.ReadAllBytes(outcome.FilePath).Should().Equal(payload);
    }

    [Fact]
    public async Task Downloader_GitHubRelease_Html_Timeout_Is_Reported_As_Download_Failure_Not_User_Cancellation()
    {
        using var workspace = new TestWorkspace();
        var handler = new StubHttpHandler(request =>
        {
            if (request.RequestUri!.Host == "api.github.com")
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            throw new TaskCanceledException("simulated html timeout");
        });
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "app",
            Name = "App",
            Download = new DownloadDefinition
            {
                Type = "githubRelease",
                Repo = "acme/app",
                AssetRegex = "App-.*\\.exe$",
                Sha256 = new string('b', 64)
            },
            Install = new InstallDefinition { Kind = "exe", SuccessExitCodes = [0] }
        };

        var act = () => downloader.DownloadAsync(item, null, null);

        await act.Should().ThrowAsync<SoftwareDownloadException>()
            .WithMessage("*GitHub Release 查询失败*超时*");
    }

    [Fact]
    public async Task InstallService_ManualDownload_Downloads_And_Launches_Installer()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["huorong"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        downloader.Requests.Should().ContainSingle(request => request.Id == "huorong");
        result.Steps.Should().ContainSingle().Which.Message.Should().Contain("等待手动完成安装");
        runner.Requests.Should().ContainSingle(request => request.FileName.EndsWith("huorong.exe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task InstallService_Msix_Installs_With_AddAppxPackage_Without_Launching()
    {
        using var workspace = new TestWorkspace();
        var pwshProfile = workspace.CreateDirectory("pwsh-profile");
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(request =>
            request.Arguments.Contains("Get-ExecutionPolicy")
                ? new ProcessResult(0, "RemoteSigned", string.Empty, TimeSpan.FromSeconds(1))
                : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            pwshProfileDirectory: pwshProfile);

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["powershell-7"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        downloader.Requests.Should().ContainSingle(request => request.Id == "powershell-7");
        var call = runner.Requests.Should().ContainSingle(request => request.FileName == "powershell.exe").Subject;
        call.Arguments.Should().Contain("-NoProfile");
        call.Arguments.Should().Contain("-NonInteractive");
        call.Arguments.Should().Contain(argument => argument.Contains("Add-AppxPackage", StringComparison.Ordinal)
            && argument.Contains("powershell-7.msixbundle", StringComparison.OrdinalIgnoreCase)
            && argument.Contains("-ForceApplicationShutdown", StringComparison.Ordinal));
        result.Steps.Single().Message.Should().Contain("PowerShell 补全");
        File.ReadAllText(Path.Combine(pwshProfile, "Profile.ps1")).Should().Contain("Set-PSReadLineOption -PredictionSource History");
    }

    [Fact]
    public async Task InstallService_PowerShellBundle_Runs_Scripts_In_Order()
    {
        using var workspace = new TestWorkspace();
        var desktop = workspace.CreateDirectory("desktop");
        var inbox = workspace.CreateDirectory("inbox");
        var enspInstaller = workspace.CreateFile(Path.Combine("inbox", "eNSP Setup.exe"), "installer");
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            inboxDirectory: inbox,
            desktopDirectories: [desktop]);
        var request = new SoftwareSelectionRequest(["ensp"], DryRun: false)
        {
            UserProvidedFiles = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ensp"] = enspInstaller
            }
        };

        var result = await service.InstallSelectionAsync(request);

        result.Succeeded.Should().BeTrue();
        var scriptCalls = runner.Requests
            .Where(call => call.FileName == "powershell.exe" && call.Arguments.Contains("-File"))
            .Select(call => call.Arguments.ToList()[call.Arguments.ToList().IndexOf("-File") + 1])
            .ToList();
        scriptCalls.Should().HaveCount(3);
        scriptCalls[0].EndsWith("install.ps1", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
        scriptCalls[1].EndsWith("register_vms.ps1", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
        scriptCalls[2].EndsWith("diag.ps1", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
        var diagCall = runner.Requests.Last(call => call.FileName == "powershell.exe" && call.Arguments.Any(arg => arg.EndsWith("diag.ps1", StringComparison.OrdinalIgnoreCase)));
        diagCall.Arguments.Should().ContainInOrder("-Fix", "all", "-Yes");
    }

    [Fact]
    public async Task InstallService_Scoop_Installs_With_Rated_Mirror_And_Configures_Source()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        byte[]? bootstrapBytes = null;
        string? bootstrapPathCaptured = null;
        var runner = new FakeProcessRunner(request =>
        {
            if (request.FileName == "powershell.exe")
            {
                var requestArgs = request.Arguments.ToList();
                var fileIndex = requestArgs.IndexOf("-File");
                if (fileIndex >= 0 && fileIndex + 1 < requestArgs.Count)
                {
                    bootstrapPathCaptured = requestArgs[fileIndex + 1];
                    bootstrapBytes = File.ReadAllBytes(bootstrapPathCaptured);
                }
            }

            return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
        });
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            routeSelector: new FixedSelector(preferMirror: true),
            scoopShimProbePath: Path.Combine(workspace.Root, "not-installed", "scoop.cmd"),
            scoopRootDirectory: Path.Combine(workspace.Root, "scoop-root"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["scoop"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        downloader.Requests.Should().ContainSingle(request => request.Id == "scoop");
        var bootstrap = runner.Requests.Should().ContainSingle(request => request.FileName == "powershell.exe").Subject;
        bootstrap.Arguments.Should().Contain("-File");
        bootstrap.Arguments.Should().ContainInOrder("-PackageGitRepo", "https://gh-proxy.com/https://github.com/ScoopInstaller/Scoop.git");
        bootstrap.Arguments.Should().ContainInOrder("-MainBucketGitRepo", "https://gh-proxy.com/https://github.com/ScoopInstaller/Main.git");
        bootstrap.Arguments.Should().ContainInOrder("-PackageZipUrl", "https://gh-proxy.com/https://github.com/ScoopInstaller/Scoop/archive/master.zip");
        bootstrapPathCaptured.Should().NotBeNullOrWhiteSpace();
        bootstrapBytes.Should().NotBeNull();
        bootstrapBytes!.Should().HaveCountGreaterThanOrEqualTo(3, "Windows PowerShell 5.1 需要 UTF-8 BOM 才能正确解析含中文注释的脚本");
        bootstrapBytes.Take(3).Should().Equal([0xEF, 0xBB, 0xBF]);
        File.Exists(bootstrapPathCaptured).Should().BeFalse("一次性引导脚本执行后应清理");
        var scoopConfigArgs = new[] { "config", "SCOOP_REPO", "https://gh-proxy.com/https://github.com/ScoopInstaller/Scoop.git" };
        var scoopBucketAddArgs = new[] { "bucket", "add", "main", "https://gh-proxy.com/https://github.com/ScoopInstaller/Main.git" };
        runner.Requests.Should().Contain(request => request.FileName == "scoop" && request.Arguments.SequenceEqual(scoopConfigArgs));
        runner.Requests.Should().Contain(request => request.FileName == "scoop" && request.Arguments.SequenceEqual(scoopBucketAddArgs));
        result.Steps.Should().ContainSingle().Which.Message.Should().Contain("软件源镜像");
    }

    [Fact]
    public async Task InstallService_Scoop_Uses_Zip_Mirror_When_Git_Is_Missing()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(request =>
        {
            if (request.FileName == "git")
            {
                throw new System.ComponentModel.Win32Exception("The system cannot find the file specified");
            }

            return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
        });
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            routeSelector: new FixedSelector(preferMirror: true),
            scoopShimProbePath: Path.Combine(workspace.Root, "not-installed", "scoop.cmd"),
            scoopRootDirectory: Path.Combine(workspace.Root, "scoop-root"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["scoop"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        var bootstrap = runner.Requests.Should().ContainSingle(request => request.FileName == "powershell.exe").Subject;
        bootstrap.Arguments.Should().ContainInOrder("-PackageZipUrl", "https://gh-proxy.com/https://github.com/ScoopInstaller/Scoop/archive/master.zip");
        bootstrap.Arguments.Should().ContainInOrder("-MainBucketZipUrl", "https://gh-proxy.com/https://github.com/ScoopInstaller/Main/archive/master.zip");
        bootstrap.Arguments.Should().ContainInOrder("-PackageGitRepo", "https://gh-proxy.com/https://github.com/ScoopInstaller/Scoop.git");
        bootstrap.Arguments.Should().ContainInOrder("-MainBucketGitRepo", "https://gh-proxy.com/https://github.com/ScoopInstaller/Main.git");
    }

    [Fact]
    public async Task InstallService_Scoop_Picks_Healthy_Official_Zip_When_Best_Mirror_Has_No_Zip_And_Git_Is_Missing()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(request =>
        {
            if (request.FileName == "git")
            {
                throw new System.ComponentModel.Win32Exception("The system cannot find the file specified");
            }

            return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1));
        });
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            routeSelector: new HealthyProbeSelector(),
            scoopShimProbePath: Path.Combine(workspace.Root, "not-installed", "scoop.cmd"),
            scoopRootDirectory: Path.Combine(workspace.Root, "scoop-root"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["scoop"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        var bootstrap = runner.Requests.Should().ContainSingle(request => request.FileName == "powershell.exe").Subject;
        bootstrap.Arguments.Should().ContainInOrder("-PackageGitRepo", "https://github.com/ScoopInstaller/Scoop.git");
        bootstrap.Arguments.Should().ContainInOrder("-PackageZipUrl", "https://github.com/ScoopInstaller/Scoop/archive/master.zip");
        bootstrap.Arguments.Should().ContainInOrder("-MainBucketGitRepo", "https://github.com/ScoopInstaller/Main.git");
        bootstrap.Arguments.Should().ContainInOrder("-MainBucketZipUrl", "https://github.com/ScoopInstaller/Main/archive/master.zip");
        bootstrap.Arguments.Should().NotContain(argument => argument.Contains("gh-proxy.com", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task InstallService_Scoop_Skips_Install_When_Already_Installed_But_Still_Configures_Source()
    {
        using var workspace = new TestWorkspace();
        var shim = workspace.CreateFile(Path.Combine("scoop-root", "shims", "scoop.cmd"), "shim");
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(),
            downloader,
            runner,
            Path.Combine(workspace.Root, "tools"),
            routeSelector: new FixedSelector(preferMirror: true),
            scoopShimProbePath: shim,
            scoopRootDirectory: Path.Combine(workspace.Root, "scoop-root"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["scoop"], DryRun: false));

        result.Succeeded.Should().BeTrue();
        downloader.Requests.Should().BeEmpty("已安装时不应重新下载 install.ps1");
        runner.Requests.Should().NotContain(request => request.FileName == "powershell.exe");
        runner.Requests.Should().Contain(request => request.FileName.EndsWith("scoop.cmd", StringComparison.OrdinalIgnoreCase)
            && request.Arguments.Contains("SCOOP_REPO"));
    }

    [Fact]
    public void UvToolList_Requires_Exact_Package_Token()
    {
        SoftwareInstallService.UvToolListContains("ww-manager v0.1.0\r\n- ww\r\n", "ww-manager")
            .Should().BeTrue();
        SoftwareInstallService.UvToolListContains("ww-manager-extra v0.1.0\r\n- ww-extra\r\n", "ww-manager")
            .Should().BeFalse();
        SoftwareInstallService.UvToolListContains("other-tool v1.0.0\r\n", "ww-manager")
            .Should().BeFalse();
    }

    [Fact]
    public async Task Downloader_Api_Get_Decodes_Html_And_Downloads_Resolved_Candidate()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("api-installer-bytes");
        var handler = new StubHttpHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == "https://entry.example.test/api/download")
            {
                request.Method.Should().Be(HttpMethod.Get);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "<a href=\"https://cdn.example.test/ApiDemo%20Setup.exe?x=1&amp;y=2\">download</a>",
                        Encoding.UTF8,
                        "text/html")
                };
            }

            request.RequestUri.AbsoluteUri.Should().Be("https://cdn.example.test/ApiDemo%20Setup.exe?x=1&y=2");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        });
        using var client = new HttpClient(handler);
        var selector = new FixedSelector();
        var downloader = new SoftwarePackageDownloader(client, selector, workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "demo-api",
            Name = "Demo Api",
            Download = new DownloadDefinition
            {
                Type = "api",
                Url = "https://entry.example.test/api/download",
                ExtractRegex = "(https://cdn\\.example\\.test/[^\"'\\s<>]+\\.exe[^\"'\\s<>]*)",
                FileName = "ApiDemo-Setup.exe"
            },
            Install = new InstallDefinition { Kind = "manualDownload", SuccessExitCodes = [0] }
        };

        var outcome = await downloader.DownloadAsync(item, null, null);

        outcome.FromCache.Should().BeFalse();
        outcome.FilePath.Should().EndWith("ApiDemo-Setup.exe");
        File.ReadAllBytes(outcome.FilePath).Should().Equal(payload);
        selector.Candidates.Should().ContainSingle(candidate =>
            candidate.Id == "official-cdn.example.test" && !candidate.IsMirror);
    }

    [Fact]
    public async Task Downloader_Api_Post_Sends_Json_Body_And_Headers()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("qiyou-installer");
        var handler = new StubHttpHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == "https://www.qiyou.example/api/front/get_last_client")
            {
                request.Method.Should().Be(HttpMethod.Post);
                request.Content.Should().NotBeNull();
                request.Content!.Headers.ContentType!.MediaType.Should().Be("application/json");
                request.Headers.GetValues("Origin").Should().Equal("https://www.qiyou.example");
                request.Headers.GetValues("Referer").Should().Equal("https://www.qiyou.example/");
                request.Content.ReadAsStringAsync().GetAwaiter().GetResult().Should().Be("{\"channel_id\":\"1\"}");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"client_url":"https://static.qiyou.example/QiYouInstaller.exe"}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            request.RequestUri.AbsoluteUri.Should().Be("https://static.qiyou.example/QiYouInstaller.exe");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        });
        using var client = new HttpClient(handler);
        var selector = new FixedSelector();
        var downloader = new SoftwarePackageDownloader(client, selector, workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "demo-post",
            Name = "Demo Post",
            Download = new DownloadDefinition
            {
                Type = "api",
                Url = "https://www.qiyou.example/api/front/get_last_client",
                Method = "POST",
                Body = "{\"channel_id\":\"1\"}",
                Headers = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["Origin"] = "https://www.qiyou.example",
                    ["Referer"] = "https://www.qiyou.example/"
                },
                ExtractRegex = "\"client_url\"\\s*:\\s*\"(https://[^\"]+\\.exe)\"",
                FileName = "QiYouInstaller.exe"
            },
            Install = new InstallDefinition { Kind = "manualDownload", SuccessExitCodes = [0] }
        };

        var outcome = await downloader.DownloadAsync(item, null, null);

        outcome.FilePath.Should().EndWith("QiYouInstaller.exe");
        File.ReadAllBytes(outcome.FilePath).Should().Equal(payload);
        selector.Candidates.Should().ContainSingle(candidate => candidate.Id == "official-static.qiyou.example");
    }

    [Fact]
    public async Task Downloader_Api_Expands_Signed_Template_For_Entry_Request()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("gf2-launcher");
        Uri? captured = null;
        var handler = new StubHttpHandler(request =>
        {
            if (request.RequestUri!.Host == "entry.example.test")
            {
                captured = request.RequestUri;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"data":[{"type":5,"Url":"https://mica.example.test/GF2_Launcher.exe"}]}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            request.RequestUri.AbsoluteUri.Should().Be("https://mica.example.test/GF2_Launcher.exe");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        });
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "demo-signed",
            Name = "Demo Signed",
            Download = new DownloadDefinition
            {
                Type = "api",
                Url = "https://entry.example.test/url_manage?channel=gw&timestamp={timestamp}&nonce={nonce}&sign={md5(nonce={nonce}&timestamp={timestamp})}",
                ExtractRegex = "\"type\"\\s*:\\s*5\\b[^{}]*?\"Url\"\\s*:\\s*\"(https://[^\"]+)\"",
                FileName = "GF2_Launcher.exe"
            },
            Install = new InstallDefinition { Kind = "manualDownload", SuccessExitCodes = [0] }
        };

        var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var outcome = await downloader.DownloadAsync(item, null, null);
        var after = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        outcome.FilePath.Should().EndWith("GF2_Launcher.exe");
        captured.Should().NotBeNull();
        var query = captured!.Query.TrimStart('?').Split('&')
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
        query["channel"].Should().Be("gw");
        var timestamp = long.Parse(query["timestamp"], CultureInfo.InvariantCulture);
        timestamp.Should().BeInRange(before, after);
        var nonce = query["nonce"];
        nonce.Should().MatchRegex("^[0-9a-f]{16}$");
#pragma warning disable CA5351 // 官方签名算法即 MD5（非加密用途）
        var expectedSign = Convert.ToHexStringLower(
            MD5.HashData(Encoding.UTF8.GetBytes($"nonce={nonce}&timestamp={query["timestamp"]}")));
#pragma warning restore CA5351
        query["sign"].Should().Be(expectedSign);
    }

    [Fact]
    public async Task Downloader_Api_Expands_Header_Templates_With_Millisecond_Timestamp()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("manjuu-launcher");
        long capturedTimestamp = 0;
        string? capturedSign = null;
        var handler = new StubHttpHandler(request =>
        {
            if (request.RequestUri!.Host == "api.entry.example.test")
            {
                request.RequestUri.Query.Should().Be("?gameId=35");
                request.Headers.GetValues("grp-app-id").Should().Equal("350010");
                var timestampText = request.Headers.GetValues("timestamp").Single();
                timestampText.Should().MatchRegex("^[0-9]{13}$");
                capturedTimestamp = long.Parse(timestampText, CultureInfo.InvariantCulture);
                capturedSign = request.Headers.GetValues("sign").Single();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"code":0,"data":{"nativeLauncherDownloadUrl":"https://cdn.entry.example.test/AzurPromilia_Launcher.exe"}}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            request.RequestUri.AbsoluteUri.Should().Be("https://cdn.entry.example.test/AzurPromilia_Launcher.exe");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        });
        using var client = new HttpClient(handler);
        var selector = new FixedSelector();
        var downloader = new SoftwarePackageDownloader(client, selector, workspace.Root);
        var item = new SoftwareItemDefinition
        {
            Id = "demo-manjuu",
            Name = "Demo Manjuu",
            Download = new DownloadDefinition
            {
                Type = "api",
                Url = "https://api.entry.example.test/activity/web/download/info?gameId=35",
                Headers = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["grp-app-id"] = "350010",
                    ["timestamp"] = "{timestamp_ms}",
                    ["sign"] = "{md5({timestamp_ms}gameId=35)}"
                },
                ExtractRegex = "\"nativeLauncherDownloadUrl\"\\s*:\\s*\"(https://[^\"]+\\.exe)\"",
                FileName = "AzurPromilia_Launcher.exe"
            },
            Install = new InstallDefinition { Kind = "manualDownload", SuccessExitCodes = [0] }
        };

        var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var outcome = await downloader.DownloadAsync(item, null, null);
        var after = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        outcome.FilePath.Should().EndWith("AzurPromilia_Launcher.exe");
        File.ReadAllBytes(outcome.FilePath).Should().Equal(payload);
        selector.Candidates.Should().ContainSingle(candidate => candidate.Id == "official-cdn.entry.example.test");
        capturedTimestamp.Should().BeInRange(before, after);
#pragma warning disable CA5351 // 官方签名算法即 MD5（非加密用途）
        var expectedSign = Convert.ToHexStringLower(
            MD5.HashData(Encoding.UTF8.GetBytes($"{capturedTimestamp}gameId=35")));
#pragma warning restore CA5351
        capturedSign.Should().Be(expectedSign);
    }

    [Theory]
    [InlineData("""{"other":"value"}""")]
    [InlineData("""{"url":"http://insecure.example.test/Setup.exe"}""")]
    public async Task Downloader_Api_Throws_When_Entry_Has_No_Valid_Https_Link(string body)
    {
        using var workspace = new TestWorkspace();
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        });
        using var client = new HttpClient(handler);
        var selector = new FixedSelector();
        var downloader = new SoftwarePackageDownloader(client, selector, workspace.Root);
        var item = CreateApiItem("demo-nomatch");

        var act = () => downloader.DownloadAsync(item, null, null);

        await act.Should().ThrowAsync<SoftwareDownloadException>()
            .WithMessage("*未能从官方下载入口解析到有效地址*");
        selector.Candidates.Should().BeEmpty();
    }

    [Fact]
    public async Task Downloader_Api_Throws_When_Entry_Request_Times_Out()
    {
        using var workspace = new TestWorkspace();
        var handler = new StubHttpHandler(_ => throw new TaskCanceledException("simulated timeout"));
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), workspace.Root);
        var item = CreateApiItem("demo-timeout");

        var act = () => downloader.DownloadAsync(item, null, null);

        await act.Should().ThrowAsync<SoftwareDownloadException>()
            .WithMessage("*官方下载入口请求超时*20 秒*");
    }

    [Fact]
    public async Task Downloader_Api_ReResolves_And_Retries_When_First_Attempt_Fails()
    {
        using var workspace = new TestWorkspace();
        var payload = Encoding.UTF8.GetBytes("second-attempt-payload");
        var resolveCount = 0;
        var handler = new StubHttpHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == "https://entry.example.test/entry")
            {
                resolveCount++;
                var url = resolveCount == 1
                    ? "https://stale.example.test/Setup.exe?auth_key=expired"
                    : "https://fresh.example.test/Setup.exe?auth_key=valid";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"url":"{{url}}"}""", Encoding.UTF8, "application/json")
                };
            }

            if (request.RequestUri.Host == "stale.example.test")
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }

            request.RequestUri.Host.Should().Be("fresh.example.test");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        });
        using var client = new HttpClient(handler);
        var selector = new FixedSelector();
        var downloader = new SoftwarePackageDownloader(client, selector, workspace.Root);
        var item = CreateApiItem("demo-retry");

        var outcome = await downloader.DownloadAsync(item, null, null);

        resolveCount.Should().Be(2, "首轮候选全部失败后应重新解析一次");
        outcome.FromCache.Should().BeFalse();
        File.ReadAllBytes(outcome.FilePath).Should().Equal(payload);
        selector.Candidates.Should().ContainSingle(candidate =>
            candidate.Id == "official-fresh.example.test" && candidate.Uri.Host == "fresh.example.test");
    }

    [Fact]
    public async Task InstallService_Api_ManualDownload_Downloads_And_Launches_Installer()
    {
        using var workspace = new TestWorkspace();
        var manifest = workspace.CreateFile("catalog.yaml", ApiManualDownloadCatalogYaml);
        var payload = Encoding.UTF8.GetBytes("api-manual-installer");
        var handler = new StubHttpHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == "https://entry.example.test/official")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"url":"https://cdndl.example.test/ApiDemo-Setup.exe"}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            request.RequestUri.AbsoluteUri.Should().Be("https://cdndl.example.test/ApiDemo-Setup.exe");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        });
        using var client = new HttpClient(handler);
        var downloader = new SoftwarePackageDownloader(client, new FixedSelector(), Path.Combine(workspace.Root, "cache"));
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(manifest, downloader, runner, Path.Combine(workspace.Root, "tools"));

        var download = await service.DownloadPackageAsync("apidemo");

        download.Succeeded.Should().BeTrue(download.Message);
        download.FilePath.Should().NotBeNullOrWhiteSpace();
        File.ReadAllBytes(download.FilePath!).Should().Equal(payload);

        var install = await service.InstallPackageAsync("apidemo", download.FilePath);

        install.Succeeded.Should().BeTrue(install.Message);
        install.Message.Should().Contain("等待手动完成安装");
        runner.Requests.Should().ContainSingle(request =>
            request.FileName.EndsWith("ApiDemo-Setup.exe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task InstallService_Api_Exe_Silent_Installs_TraeCn_Into_Global_ProgramFiles()
    {
        using var workspace = new TestWorkspace();
        var downloader = new FakeDownloader(workspace.Root);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, "ok", string.Empty, TimeSpan.FromSeconds(1)));
        var service = new SoftwareInstallService(
            SoftwareCatalogTests.FindCatalogPath(), downloader, runner, Path.Combine(workspace.Root, "tools"));

        var result = await service.InstallSelectionAsync(new SoftwareSelectionRequest(["trae-cn"], DryRun: false));

        result.Succeeded.Should().BeTrue(result.Message);
        downloader.Requests.Should().ContainSingle(request => request.Id == "trae-cn");
        var call = runner.Requests.Should().ContainSingle().Subject;
        call.FileName.Should().EndWith("trae-cn.exe");
        call.Arguments.Should().ContainInOrder(
            "/VERYSILENT",
            "/SUPPRESSMSGBOXES",
            "/NORESTART",
            "/SP-",
            "/MERGETASKS=!runcode",
            "/DIR=expand:{commonpf}\\Trae CN");
    }

    private static SoftwareItemDefinition CreateApiItem(string id) => new()
    {
        Id = id,
        Name = "Demo " + id,
        Download = new DownloadDefinition
        {
            Type = "api",
            Url = "https://entry.example.test/entry",
            ExtractRegex = "\"url\"\\s*:\\s*\"(https://[^\"]+\\.exe[^\"]*)\"",
            FileName = "Setup.exe"
        },
        Install = new InstallDefinition { Kind = "manualDownload", SuccessExitCodes = [0] }
    };

    private const string ApiManualDownloadCatalogYaml = """
        schemaVersion: 1
        kind: desktopops.software-catalog
        metadata:
          id: test
          requiresApproval: true
        items:
          - id: apidemo
            name: Api Demo
            publisher: Test
            version: latest
            category: 办公与 AI
            phase: 2
            download:
              type: api
              url: 'https://entry.example.test/official'
              extractRegex: '"url"\s*:\s*"(https://[^"]+\.exe)"'
              fileName: 'ApiDemo-Setup.exe'
            install:
              kind: manualDownload
              args: ''
              successExitCodes: [0, 3010, 1641]
              timeoutMinutes: 20
        """;

    private sealed class FakeProbe : IDownloadRouteProbe
    {
        private readonly Func<DownloadCandidate, DownloadRouteProbeResult> _func;

        public FakeProbe(Func<DownloadCandidate, DownloadRouteProbeResult> func) => _func = func;

        public int CallCount { get; private set; }

        public Task<DownloadRouteProbeResult> ProbeAsync(
            DownloadCandidate candidate,
            RoutePolicySection policy,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(_func(candidate));
        }
    }

    private sealed class FixedSelector : IDownloadRouteSelector
    {
        private readonly bool _preferMirror;

        public FixedSelector(bool preferMirror = false) => _preferMirror = preferMirror;

        public List<DownloadCandidate> Candidates { get; } = [];

        public Task<DownloadRouteChoice> SelectAsync(
            IReadOnlyList<DownloadCandidate> candidates,
            RoutePolicySection? policy,
            CancellationToken cancellationToken = default)
        {
            Candidates.Clear();
            Candidates.AddRange(candidates);
            var ranked = candidates.ToList();
            if (_preferMirror)
            {
                ranked = ranked.OrderByDescending(candidate => candidate.IsMirror).ToList();
            }

            return Task.FromResult(new DownloadRouteChoice(ranked, [], "test"));
        }
    }

    private sealed class HealthyProbeSelector : IDownloadRouteSelector
    {
        public Task<DownloadRouteChoice> SelectAsync(
            IReadOnlyList<DownloadCandidate> candidates,
            RoutePolicySection? policy,
            CancellationToken cancellationToken = default)
        {
            var ranked = candidates.ToList();
            var probes = candidates
                .Select(candidate => new DownloadRouteProbeResult(
                    candidate.Id,
                    candidate.Uri,
                    candidate.Id is "official" or "cernet",
                    TimeSpan.FromMilliseconds(50),
                    1_000_000,
                    candidate.Id is "official" or "cernet" ? null : "timeout"))
                .ToList();
            return Task.FromResult(new DownloadRouteChoice(ranked, probes, "test healthy probes"));
        }
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _func;

        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> func) => _func = func;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
            => Task.FromResult(_func(request));
    }

    private sealed class FakeDownloader : ISoftwarePackageDownloader
    {
        private readonly string _root;
        private readonly IReadOnlyList<string>? _userBinZipEntries;

        public FakeDownloader(string root, IReadOnlyList<string>? userBinZipEntries = null)
        {
            _root = root;
            _userBinZipEntries = userBinZipEntries;
        }

        public List<SoftwareItemDefinition> Requests { get; } = [];

        public Task<SoftwareDownloadOutcome> DownloadAsync(
            SoftwareItemDefinition item,
            RoutePolicySection? policy,
            IProgress<SoftwareInstallProgress>? progress,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(item);
            var directory = Path.Combine(_root, "downloads");
            Directory.CreateDirectory(directory);
            if (string.Equals(item.Install?.Kind, "userBinZip", StringComparison.OrdinalIgnoreCase))
            {
                var userBinZipPath = Path.Combine(directory, item.Id + ".zip");
                if (File.Exists(userBinZipPath))
                {
                    File.Delete(userBinZipPath);
                }

                using (var archive = ZipFile.Open(userBinZipPath, ZipArchiveMode.Create))
                {
                    foreach (var name in _userBinZipEntries ?? ["uv.exe", "uvx.exe"])
                    {
                        var entry = archive.CreateEntry(name);
                        using var entryStream = entry.Open();
                        entryStream.Write([0x4D, 0x5A]);
                    }
                }

                return Task.FromResult(new SoftwareDownloadOutcome(item.Id!, userBinZipPath, "fake", "test", false));
            }

            if (string.Equals(item.Install?.Kind, "powershellBundle", StringComparison.OrdinalIgnoreCase))
            {
                var zipPath = Path.Combine(directory, item.Id + ".zip");
                using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    foreach (var name in new[] { "install.ps1", "register_vms.ps1", "diag.ps1" })
                    {
                        var entry = archive.CreateEntry(name);
                        using var writer = new StreamWriter(entry.Open());
                        writer.Write("Write-Output 'ok'");
                    }
                }

                return Task.FromResult(new SoftwareDownloadOutcome(item.Id!, zipPath, "fake", "test", false));
            }

            var extension = string.Equals(item.Install?.Kind, "msix", StringComparison.OrdinalIgnoreCase)
                ? ".msixbundle"
                : ".exe";
            var path = Path.Combine(directory, item.Id + extension);
            File.WriteAllText(path, "fake");
            return Task.FromResult(new SoftwareDownloadOutcome(item.Id!, path, "fake", "test", false));
        }
    }

    private sealed class FakeProcessRunner : IProcessRunner
    {
        private readonly Func<ProcessRequest, ProcessResult> _func;

        public FakeProcessRunner(Func<ProcessRequest, ProcessResult> func) => _func = func;

        public List<ProcessRequest> Requests { get; } = [];

        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(_func(request));
        }
    }
}
