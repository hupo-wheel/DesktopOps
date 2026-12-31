using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Software;
using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Images.P2P;

namespace DesktopOps.Infrastructure.Software;

/// <summary>软件包下载失败。</summary>
public sealed class SoftwareDownloadException : Exception
{
    public SoftwareDownloadException(string message)
        : base(message)
    {
    }

    public SoftwareDownloadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>下载结果。</summary>
public sealed record SoftwareDownloadOutcome(
    string PackageId,
    string FilePath,
    string Message,
    string RouteReason,
    bool FromCache);

/// <summary>软件包下载接口（仅 githubRelease / direct 需要下载文件）。</summary>
public interface ISoftwarePackageDownloader
{
    Task<SoftwareDownloadOutcome> DownloadAsync(
        SoftwareItemDefinition item,
        RoutePolicySection? policy,
        IProgress<SoftwareInstallProgress>? progress,
        CancellationToken cancellationToken = default);
}

/// <summary>清单驱动的软件下载器：解析 GitHub Release 或直链，经加权选路后复用内嵌分段下载器下载并校验。</summary>
public sealed class SoftwarePackageDownloader : ISoftwarePackageDownloader
{
    private readonly HttpClient _httpClient;
    private readonly IDownloadRouteSelector _routeSelector;
    private readonly string _cacheRoot;
    private readonly IStructuredLogger? _logger;
    private readonly HttpSegmentedDownloader _segmented;

    // 瞬时网络/DNS 抖动（如 VMware NAT DNS 一时不应答）时同一线路的重试次数与退避基数。
    private const int TransientDownloadAttempts = 3;
    private const int TransientDownloadDelayMs = 1500;

    /// <summary>创建下载器。</summary>
    public SoftwarePackageDownloader(
        HttpClient httpClient,
        IDownloadRouteSelector routeSelector,
        string cacheRoot,
        IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(routeSelector);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRoot);
        _httpClient = httpClient;
        _routeSelector = routeSelector;
        _cacheRoot = Path.GetFullPath(cacheRoot);
        _logger = logger;
        _segmented = new HttpSegmentedDownloader(httpClient);
    }

    /// <inheritdoc />
    public async Task<SoftwareDownloadOutcome> DownloadAsync(
        SoftwareItemDefinition item,
        RoutePolicySection? policy,
        IProgress<SoftwareInstallProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var download = item.Download ?? throw new SoftwareDownloadException($"“{item.Name}”未配置下载来源。");
        var type = download.Type?.ToLowerInvariant();
        if (type is not ("githubrelease" or "direct" or "api"))
        {
            throw new SoftwareDownloadException($"“{item.Name}”的下载类型 {download.Type} 不需要文件下载器处理。");
        }

        var maxAttempts = type == "api" ? 2 : 1;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            if (attempt > 1)
            {
                progress?.Report(new SoftwareInstallProgress(item.Id!, item.Name!, "解析下载线路", null, "官方直链已失效，正在重新解析…"));
                await LogAsync(LogLevel.Warning, "software.download.apiRetry", new Dictionary<string, object?>
                {
                    ["packageId"] = item.Id,
                    ["attempt"] = attempt
                }).ConfigureAwait(false);
            }

            try
            {
                return await DownloadOnceAsync(item, download, type!, policy, progress, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (type == "api"
                && attempt < maxAttempts
                && exception is SoftwareDownloadException or HttpRequestException or IOException or UnauthorizedAccessException)
            {
                await LogAsync(LogLevel.Warning, "software.download.apiAttemptFailed", new Dictionary<string, object?>
                {
                    ["packageId"] = item.Id,
                    ["attempt"] = attempt,
                    ["error"] = exception.Message
                }).ConfigureAwait(false);
            }
        }

        throw new SoftwareDownloadException($"“{item.Name}”下载失败。");
    }

    private async Task<SoftwareDownloadOutcome> DownloadOnceAsync(
        SoftwareItemDefinition item,
        DownloadDefinition download,
        string type,
        RoutePolicySection? policy,
        IProgress<SoftwareInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new SoftwareInstallProgress(item.Id!, item.Name!, "解析下载线路", null, "正在解析官方/镜像下载地址…"));
        var resolved = type switch
        {
            "githubrelease" => await ResolveGitHubReleaseAsync(item, download, policy, cancellationToken).ConfigureAwait(false),
            "api" => await ResolveApiAsync(item, download, cancellationToken).ConfigureAwait(false),
            _ => ResolveDirect(item, download, policy)
        };
        var candidates = resolved.Candidates;
        var choice = await _routeSelector.SelectAsync(candidates, policy, cancellationToken).ConfigureAwait(false);
        await LogAsync(LogLevel.Information, "software.download.route", new Dictionary<string, object?>
        {
            ["packageId"] = item.Id,
            ["reason"] = choice.Reason,
            ["winner"] = choice.RankedCandidates[0].Id,
            ["candidateCount"] = choice.RankedCandidates.Count
        }).ConfigureAwait(false);

        var fileName = ResolveFileName(item, resolved.FileName, download, choice.RankedCandidates[0].Uri);
        var directory = Path.Combine(_cacheRoot, item.Id!);
        Directory.CreateDirectory(directory);
        var finalPath = Path.Combine(directory, fileName);
        var existing = new FileInfo(finalPath);
        if (existing.Exists && existing.Length > 0)
        {
            if (string.IsNullOrWhiteSpace(resolved.Sha256)
                || string.Equals(
                    await ComputeSha256Async(finalPath, cancellationToken).ConfigureAwait(false),
                    resolved.Sha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report(new SoftwareInstallProgress(item.Id!, item.Name!, "下载", 100, "复用已校验的本地缓存。"));
                return new SoftwareDownloadOutcome(item.Id!, finalPath, "复用本地缓存。", choice.Reason, true);
            }

            TryDelete(finalPath);
        }

        Exception? lastError = null;
        foreach (var candidate in choice.RankedCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new SoftwareInstallProgress(
                item.Id!,
                item.Name!,
                "下载",
                0,
                $"准备从 {candidate.Id} 下载…"));
            try
            {
                var partPath = finalPath + ".part";
                TryDelete(partPath);
                await DownloadCandidateWithRetryAsync(
                    partPath,
                    fileName,
                    candidate.Uri,
                    item,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(resolved.Sha256))
                {
                    var actual = await ComputeSha256Async(partPath, cancellationToken).ConfigureAwait(false);
                    if (!string.Equals(actual, resolved.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        TryDelete(partPath);
                        throw new SoftwareDownloadException(
                            $"下载文件 SHA256 校验失败：期望 {resolved.Sha256}，实际 {actual}。");
                    }
                }

                File.Move(partPath, finalPath, overwrite: true);
                progress?.Report(new SoftwareInstallProgress(item.Id!, item.Name!, "下载", 100, "下载完成并通过校验。"));
                await LogAsync(LogLevel.Information, "software.download.completed", new Dictionary<string, object?>
                {
                    ["packageId"] = item.Id,
                    ["route"] = candidate.Id,
                    ["file"] = fileName
                }).ConfigureAwait(false);
                return new SoftwareDownloadOutcome(item.Id!, finalPath, $"已从 {candidate.Id} 下载。", choice.Reason, false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or SoftwareDownloadException or UnauthorizedAccessException)
            {
                lastError = exception;
                await LogAsync(LogLevel.Warning, "software.download.candidateFailed", new Dictionary<string, object?>
                {
                    ["packageId"] = item.Id,
                    ["route"] = candidate.Id,
                    ["error"] = exception.Message
                }).ConfigureAwait(false);
            }
        }

        throw new SoftwareDownloadException(
            $"“{item.Name}”全部下载线路失败：{lastError?.Message ?? "未知错误"}",
            lastError ?? new IOException("下载失败"));
    }

    private static ResolvedDownload ResolveDirect(
        SoftwareItemDefinition item,
        DownloadDefinition download,
        RoutePolicySection? policy)
    {
        var urls = new List<string>();
        if (!string.IsNullOrWhiteSpace(download.Url))
        {
            urls.Add(download.Url!);
        }

        urls.AddRange(download.Urls);
        var candidates = new List<DownloadCandidate>();
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        var mirrors = policy?.Mirrors ?? [];
        for (var index = 0; index < urls.Count; index++)
        {
            var uri = new Uri(urls[index], UriKind.Absolute);
            var host = uri.Host;
            var extraHeaders = download.Headers.Count > 0 ? download.Headers : null;
            candidates.Add(new DownloadCandidate(
                NextCandidateId(usedIds, "official-" + host),
                uri,
                IsMirror: false,
                Headers: extraHeaders));
            foreach (var mirror in mirrors)
            {
                if (string.IsNullOrWhiteSpace(mirror.Id) || string.IsNullOrWhiteSpace(mirror.Prefix))
                {
                    continue;
                }

                if (mirror.Hosts.Count > 0
                    && !mirror.Hosts.Any(allowed => string.Equals(allowed, host, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var prefix = mirror.Prefix!.EndsWith('/') ? mirror.Prefix : mirror.Prefix + "/";
                if (Uri.TryCreate(prefix + urls[index], UriKind.Absolute, out var mirrorUri))
                {
                    candidates.Add(new DownloadCandidate(
                        NextCandidateId(usedIds, "mirror-" + mirror.Id + "-" + host),
                        mirrorUri,
                        IsMirror: true,
                        Headers: extraHeaders));
                }
            }
        }

        return new ResolvedDownload(candidates, download.FileName, NormalizeSha256(download.Sha256));
    }

    private async Task<ResolvedDownload> ResolveApiAsync(
        SoftwareItemDefinition item,
        DownloadDefinition download,
        CancellationToken cancellationToken)
    {
        var entryUri = new Uri(download.Url!, UriKind.Absolute);
        var now = DateTimeOffset.UtcNow;
        var nonce = SoftwareApiDownloadTemplate.CreateNonce();
        string expandedUrl;
        try
        {
            expandedUrl = SoftwareApiDownloadTemplate.Expand(download.Url!, now, nonce);
        }
        catch (FormatException exception)
        {
            throw new SoftwareDownloadException($"“{item.Name}”的官方下载入口模板非法：{exception.Message}", exception);
        }

        var requestUri = new Uri(expandedUrl, UriKind.Absolute);
        var isPost = string.Equals(download.Method?.Trim(), "POST", StringComparison.OrdinalIgnoreCase);
        using var request = new HttpRequestMessage(isPost ? HttpMethod.Post : HttpMethod.Get, requestUri);
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/html;q=0.9, */*;q=0.5");
        string? explicitContentType = null;
        foreach (var pair in download.Headers)
        {
            string expandedValue;
            try
            {
                expandedValue = SoftwareApiDownloadTemplate.Expand(pair.Value ?? string.Empty, now, nonce);
            }
            catch (FormatException exception)
            {
                throw new SoftwareDownloadException(
                    $"“{item.Name}”的官方下载入口请求头模板非法（{pair.Key}）：{exception.Message}",
                    exception);
            }

            if (string.Equals(pair.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                explicitContentType = expandedValue;
                continue;
            }

            request.Headers.TryAddWithoutValidation(pair.Key, expandedValue);
        }

        if (isPost)
        {
            var bodyBytes = Encoding.UTF8.GetBytes(download.Body ?? string.Empty);
            if (explicitContentType is not null)
            {
                var byteContent = new ByteArrayContent(bodyBytes);
                byteContent.Headers.TryAddWithoutValidation("Content-Type", explicitContentType);
                request.Content = byteContent;
            }
            else
            {
                request.Content = new StringContent(download.Body ?? string.Empty, Encoding.UTF8, "application/json");
            }
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));
        string text;
        try
        {
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new SoftwareDownloadException($"官方下载入口返回 HTTP {(int)response.StatusCode}（{requestUri.Host}）。");
            }

            text = await ReadLimitedBodyAsync(response.Content, 4 * 1024 * 1024, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SoftwareDownloadException($"官方下载入口请求超时（{requestUri.Host}，20 秒）。");
        }
        catch (HttpRequestException exception)
        {
            throw new SoftwareDownloadException($"官方下载入口请求失败（{requestUri.Host}）：{exception.Message}", exception);
        }

        var regex = new Regex(download.ExtractRegex!, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var candidates = new List<DownloadCandidate>();
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        var seenUris = new HashSet<string>(StringComparer.Ordinal);
        var resolvedHosts = new List<string>();
        foreach (Match match in regex.Matches(text))
        {
            if (match.Groups.Count < 2)
            {
                continue;
            }

            var raw = match.Groups[1].Value;
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var decoded = WebUtility.HtmlDecode(raw).Trim().Replace("\\/", "/", StringComparison.Ordinal);
            if (!Uri.TryCreate(decoded, UriKind.Absolute, out var resolvedUri)
                || resolvedUri.Scheme != Uri.UriSchemeHttps
                || !string.IsNullOrEmpty(resolvedUri.UserInfo))
            {
                continue;
            }

            if (!seenUris.Add(resolvedUri.AbsoluteUri))
            {
                continue;
            }

            candidates.Add(new DownloadCandidate(
                NextCandidateId(usedIds, "official-" + resolvedUri.Host),
                resolvedUri,
                IsMirror: false));
            resolvedHosts.Add(resolvedUri.Host);
        }

        if (candidates.Count == 0)
        {
            throw new SoftwareDownloadException($"未能从官方下载入口解析到有效地址（{requestUri.Host}）。");
        }

        await LogAsync(LogLevel.Information, "software.download.apiResolved", new Dictionary<string, object?>
        {
            ["packageId"] = item.Id,
            ["entryHost"] = entryUri.Host,
            ["resolvedHosts"] = string.Join(",", resolvedHosts)
        }).ConfigureAwait(false);
        return new ResolvedDownload(candidates, download.FileName, NormalizeSha256(download.Sha256));
    }

    private static async Task<string> ReadLimitedBodyAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[16 * 1024];
        using var memory = new MemoryStream();
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (memory.Length + read > maxBytes)
            {
                throw new SoftwareDownloadException($"官方下载入口响应体超过 {maxBytes / 1024 / 1024}MB 上限。");
            }

            memory.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length);
    }

    private async Task<ResolvedDownload> ResolveGitHubReleaseAsync(
        SoftwareItemDefinition item,
        DownloadDefinition download,
        RoutePolicySection? policy,
        CancellationToken cancellationToken)
    {
        var repo = download.Repo!;
        var regex = new Regex(download.AssetRegex!, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var apiUrl = $"https://api.github.com/repos/{repo}/releases?per_page=30";
        var endpoints = new List<(string Id, string Url)> { ("api-direct", apiUrl) };
        foreach (var mirror in policy?.GithubMirrors ?? [])
        {
            if (string.IsNullOrWhiteSpace(mirror.Id) || string.IsNullOrWhiteSpace(mirror.Prefix))
            {
                continue;
            }

            var prefix = mirror.Prefix!.EndsWith('/') ? mirror.Prefix : mirror.Prefix + "/";
            endpoints.Add(("api-mirror-" + mirror.Id, prefix + apiUrl));
        }

        string? json = null;
        string? lastError = null;
        foreach (var endpoint in endpoints)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint.Url, UriKind.Absolute));
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            using var endpointCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            endpointCts.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                using var response = await _httpClient.SendAsync(request, endpointCts.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    lastError = $"{endpoint.Id}: HTTP {(int)response.StatusCode}";
                    continue;
                }

                json = await response.Content.ReadAsStringAsync(endpointCts.Token).ConfigureAwait(false);
                await LogAsync(LogLevel.Information, "software.download.releaseSource", new Dictionary<string, object?>
                {
                    ["packageId"] = item.Id,
                    ["repo"] = repo,
                    ["endpoint"] = endpoint.Id
                }).ConfigureAwait(false);
                break;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                lastError = $"{endpoint.Id}（{new Uri(endpoint.Url).Host}）请求超时（10 秒）";
                continue;
            }
            catch (HttpRequestException exception)
            {
                lastError = exception.Message;
            }
        }

        if (json is null)
        {
            try
            {
                return await ResolveGitHubReleaseViaHtmlAsync(item, download, policy, repo, regex, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException exception)
            {
                lastError = $"{lastError}；GitHub Release 页面查询超时（15 秒）：{exception.Message}";
            }
            catch (Exception exception) when (exception is SoftwareDownloadException or HttpRequestException or IOException)
            {
                lastError = lastError is null
                    ? exception.Message
                    : $"{lastError}；HTML 回退失败：{exception.Message}";
            }

            throw new SoftwareDownloadException($"GitHub Release 查询失败（{repo}）：{lastError ?? "未知错误"}");
        }

        using var document = ParseReleaseJson(json, repo);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new SoftwareDownloadException($"GitHub Release 返回格式异常（{repo}）。");
        }

        var includePrerelease = download.IncludePrerelease == true;
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (GetBool(release, "draft"))
            {
                continue;
            }

            if (!includePrerelease && GetBool(release, "prerelease"))
            {
                continue;
            }

            if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
                var url = asset.TryGetProperty("browser_download_url", out var urlElement) ? urlElement.GetString() : null;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url) || !regex.IsMatch(name!))
                {
                    continue;
                }

                string? sha256 = null;
                if (asset.TryGetProperty("digest", out var digestElement)
                    && digestElement.GetString() is { } digest
                    && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                {
                    sha256 = digest["sha256:".Length..];
                }

                var manifestSha = NormalizeSha256(download.Sha256);
                if (manifestSha is not null && sha256 is not null
                    && !string.Equals(manifestSha, sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new SoftwareDownloadException(
                        $"“{item.Name}”清单 sha256 与 GitHub Release digest 不一致：清单 {manifestSha}，API {sha256}。");
                }

                var effectiveSha = manifestSha ?? sha256;
                if (effectiveSha is null)
                {
                    throw new SoftwareDownloadException(
                        $"“{item.Name}”未获得可校验的 SHA256（GitHub 资产无 digest 且清单未配置 download.sha256），拒绝无校验下载。");
                }

                var original = new Uri(url!, UriKind.Absolute);
                var tagName = release.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
                var candidates = BuildGitHubCandidates(original, download, tagName, name, policy);

                await LogAsync(LogLevel.Information, "software.download.resolved", new Dictionary<string, object?>
                {
                    ["packageId"] = item.Id,
                    ["repo"] = repo,
                    ["asset"] = name,
                    ["candidates"] = candidates.Count
                }).ConfigureAwait(false);
                return new ResolvedDownload(candidates, name, effectiveSha);
            }
        }

        throw new SoftwareDownloadException(
            $"GitHub Release 未找到匹配资源（{repo}，assetRegex={download.AssetRegex}）。");
    }

    private static JsonDocument ParseReleaseJson(string json, string repo)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new SoftwareDownloadException($"GitHub Release API 返回非预期 JSON（{repo}）：{ex.Message}", ex);
        }
    }

    private async Task<ResolvedDownload> ResolveGitHubReleaseViaHtmlAsync(
        SoftwareItemDefinition item,
        DownloadDefinition download,
        RoutePolicySection? policy,
        string repo,
        Regex regex,
        CancellationToken cancellationToken)
    {
        using var latestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        latestCts.CancelAfter(TimeSpan.FromSeconds(15));
        using var latestRequest = new HttpRequestMessage(HttpMethod.Get, $"https://github.com/{repo}/releases/latest");
        latestRequest.Headers.TryAddWithoutValidation("User-Agent", "DesktopOps");
        using var latestResponse = await _httpClient.SendAsync(latestRequest, latestCts.Token).ConfigureAwait(false);
        if (!latestResponse.IsSuccessStatusCode)
        {
            throw new SoftwareDownloadException(
                $"GitHub Release 查询失败（{repo}）：HTTP {(int)latestResponse.StatusCode}。");
        }

        var finalUri = latestResponse.RequestMessage?.RequestUri;
        var segments = finalUri?.AbsolutePath.TrimEnd('/').Split('/') ?? [];
        if (segments.Length == 0 || !string.Equals(segments[^2], "tag", StringComparison.OrdinalIgnoreCase))
        {
            throw new SoftwareDownloadException($"GitHub Release 页面解析失败（{repo}）：无法确定最新版本标签。");
        }

        var tag = Uri.UnescapeDataString(segments[^1]);
        using var assetsCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        assetsCts.CancelAfter(TimeSpan.FromSeconds(15));
        using var assetsRequest = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://github.com/{repo}/releases/expanded_assets/{Uri.EscapeDataString(tag)}");
        assetsRequest.Headers.TryAddWithoutValidation("User-Agent", "DesktopOps");
        using var assetsResponse = await _httpClient.SendAsync(assetsRequest, assetsCts.Token).ConfigureAwait(false);
        if (!assetsResponse.IsSuccessStatusCode)
        {
            throw new SoftwareDownloadException(
                $"GitHub Release 资源列表查询失败（{repo}）：HTTP {(int)assetsResponse.StatusCode}。");
        }

        var html = await assetsResponse.Content.ReadAsStringAsync(assetsCts.Token).ConfigureAwait(false);
        foreach (Match match in Regex.Matches(html, "href=\"([^\"]*/releases/download/[^\"]+)\"", RegexOptions.IgnoreCase))
        {
            var href = WebUtility.HtmlDecode(match.Groups[1].Value);
            var assetName = Uri.UnescapeDataString(href[(href.LastIndexOf('/') + 1)..].Split('?')[0]);
            if (!regex.IsMatch(assetName))
            {
                continue;
            }

            var fullUrl = href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? href
                : "https://github.com" + (href.StartsWith('/') ? href : "/" + href);
            if (!Uri.TryCreate(fullUrl, UriKind.Absolute, out var original))
            {
                continue;
            }

            var manifestSha = NormalizeSha256(download.Sha256);
            if (manifestSha is null)
            {
                throw new SoftwareDownloadException(
                    $"“{item.Name}”GitHub API 不可用且清单未配置 download.sha256，拒绝在无法校验时回退 HTML 下载。");
            }

            var candidates = BuildGitHubCandidates(original, download, tag, assetName, policy);
            await LogAsync(LogLevel.Information, "software.download.resolvedViaHtml", new Dictionary<string, object?>
            {
                ["packageId"] = item.Id,
                ["repo"] = repo,
                ["tag"] = tag,
                ["asset"] = assetName,
                ["candidates"] = candidates.Count
            }).ConfigureAwait(false);
            return new ResolvedDownload(candidates, assetName, manifestSha);
        }

        throw new SoftwareDownloadException(
            $"GitHub Release 未找到匹配资源（{repo}，assetRegex={download.AssetRegex}）。");
    }

    private static List<DownloadCandidate> BuildGitHubCandidates(
        Uri original,
        DownloadDefinition download,
        string? tag,
        string? assetName,
        RoutePolicySection? policy)
    {
        var candidates = new List<DownloadCandidate>();
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var template in download.Urls)
        {
            if (string.IsNullOrWhiteSpace(template))
            {
                continue;
            }

            if (template.Contains("{tag}", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(tag))
            {
                continue;
            }

            if (template.Contains("{asset}", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(assetName))
            {
                continue;
            }

            var url = template
                .Replace("{tag}", Uri.EscapeDataString(tag ?? string.Empty), StringComparison.Ordinal)
                .Replace("{asset}", Uri.EscapeDataString(assetName ?? string.Empty), StringComparison.Ordinal);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var templateUri))
            {
                continue;
            }

            var baseId = "mirror-" + templateUri.Host;
            candidates.Add(new DownloadCandidate(NextCandidateId(usedIds, baseId), templateUri, IsMirror: true));
        }

        candidates.Add(new DownloadCandidate("github-direct", original, IsMirror: false));
        var mirrors = policy?.GithubMirrors ?? [];
        foreach (var mirror in mirrors)
        {
            if (string.IsNullOrWhiteSpace(mirror.Id) || string.IsNullOrWhiteSpace(mirror.Prefix))
            {
                continue;
            }

            var prefix = mirror.Prefix!.EndsWith('/') ? mirror.Prefix : mirror.Prefix + "/";
            if (Uri.TryCreate(prefix + original.AbsoluteUri, UriKind.Absolute, out var mirrorUri))
            {
                candidates.Add(new DownloadCandidate("mirror-" + mirror.Id, mirrorUri, IsMirror: true));
            }
        }

        return candidates;
    }

    private static string NextCandidateId(HashSet<string> usedIds, string baseId)
    {
        var id = baseId;
        var counter = 2;
        while (!usedIds.Add(id))
        {
            id = baseId + "-" + counter++;
        }

        return id;
    }

    private async Task DownloadCandidateWithRetryAsync(
        string partPath,
        string fileName,
        Uri uri,
        SoftwareItemDefinition item,
        IProgress<SoftwareInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await DownloadCandidateAsync(
                    partPath,
                    fileName,
                    uri,
                    item,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (attempt < TransientDownloadAttempts && IsTransientNetworkError(exception))
            {
                TryDelete(partPath);
                await LogAsync(LogLevel.Warning, "software.download.transientRetry", new Dictionary<string, object?>
                {
                    ["packageId"] = item.Id,
                    ["attempt"] = attempt,
                    ["error"] = exception.Message
                }).ConfigureAwait(false);
                progress?.Report(new SoftwareInstallProgress(
                    item.Id!,
                    item.Name!,
                    "下载",
                    null,
                    $"网络/DNS 暂时不可用，第 {attempt} 次重试…"));
                await Task.Delay(
                    TimeSpan.FromMilliseconds(TransientDownloadDelayMs * attempt),
                    cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool IsTransientNetworkError(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SocketException socket
                && socket.SocketErrorCode is SocketError.HostNotFound or SocketError.HostUnreachable
                    or SocketError.NetworkUnreachable or SocketError.NetworkDown or SocketError.TimedOut
                    or SocketError.ConnectionReset or SocketError.TryAgain or SocketError.NoData)
            {
                return true;
            }

            if (current is HttpRequestException)
            {
                var message = current.Message;
                if (message.Contains("不知道这样的主机", StringComparison.Ordinal)
                    || message.Contains("No such host", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("未能解析", StringComparison.Ordinal)
                    || message.Contains("Name or service", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private async Task DownloadCandidateAsync(
        string partPath,
        string fileName,
        Uri uri,
        SoftwareItemDefinition item,
        IProgress<SoftwareInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var imageProgress = new ActionProgress<ImageTransferProgress>(value => progress?.Report(new SoftwareInstallProgress(
            item.Id!,
            item.Name!,
            "下载",
            value.Percent,
            value.Message ?? $"已下载 {value.BytesTransferred / 1024d / 1024d:0.0} MB")));

        using var firstRequest = new HttpRequestMessage(HttpMethod.Get, uri);
        firstRequest.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        ApplyDownloadHeaders(firstRequest, item.Download?.Headers);
        HttpResponseMessage? firstResponse = null;
        try
        {
            firstResponse = await _httpClient.SendAsync(
                firstRequest,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            if (!firstResponse.IsSuccessStatusCode)
            {
                throw new SoftwareDownloadException($"下载失败：HTTP {(int)firstResponse.StatusCode}（{uri.Host}）。");
            }

            var totalBytes = firstResponse.Content.Headers.ContentLength;
            if (totalBytes is >= DownloadConcurrency.HttpSegmentThresholdBytes)
            {
                var etag = firstResponse.Headers.ETag?.ToString();
                var lastModified = firstResponse.Content.Headers.LastModified?.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                firstResponse.Dispose();
                firstResponse = null;
                var directory = Path.GetDirectoryName(partPath);
                if (await _segmented.TryDownloadAsync(
                        partPath,
                        directory,
                        uri,
                        totalBytes.Value,
                        etag,
                        lastModified,
                        imageProgress,
                        cancellationToken,
                        item.Download?.Headers).ConfigureAwait(false))
                {
                    return;
                }

                using var retryRequest = new HttpRequestMessage(HttpMethod.Get, uri);
                retryRequest.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
                ApplyDownloadHeaders(retryRequest, item.Download?.Headers);
                firstResponse = await _httpClient.SendAsync(
                    retryRequest,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);
                if (!firstResponse.IsSuccessStatusCode)
                {
                    throw new SoftwareDownloadException($"下载失败：HTTP {(int)firstResponse.StatusCode}（{uri.Host}）。");
                }
            }

            await using var source = await firstResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var length = firstResponse.Content.Headers.ContentLength;
            await CopyToFileAsync(source, partPath, length, item, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException exception)
        {
            throw new SoftwareDownloadException($"下载失败（{uri.Host}）：{exception.Message}", exception);
        }
        finally
        {
            firstResponse?.Dispose();
        }
    }

    private static void ApplyDownloadHeaders(HttpRequestMessage request, IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null)
        {
            return;
        }

        foreach (var pair in headers)
        {
            request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        }
    }

    private static async Task CopyToFileAsync(
        Stream source,
        string path,
        long? totalBytes,
        SoftwareItemDefinition item,
        IProgress<SoftwareInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(DownloadConcurrency.StreamBufferBytes);
        await using var destination = new FileStream(
            path,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            DownloadConcurrency.StreamBufferBytes,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var written = 0L;
        var lastReport = 0L;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (true)
            {
                var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                written += read;
                var now = stopwatch.ElapsedMilliseconds;
                if (progress is not null && (now - lastReport >= 250 || written == totalBytes))
                {
                    lastReport = now;
                    var percent = totalBytes is > 0
                        ? Math.Clamp(written / (double)totalBytes.Value * 100d, 0, 100)
                        : (double?)null;
                    progress.Report(new SoftwareInstallProgress(
                        item.Id!,
                        item.Name!,
                        "下载",
                        percent,
                        totalBytes is > 0
                            ? $"{written / 1024d / 1024d:0.0} / {totalBytes.Value / 1024d / 1024d:0.0} MB"
                            : $"{written / 1024d / 1024d:0.0} MB"));
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string ResolveFileName(
        SoftwareItemDefinition item,
        string? resolvedName,
        DownloadDefinition download,
        Uri winner)
    {
        var candidate = !string.IsNullOrWhiteSpace(resolvedName)
            ? resolvedName!
            : !string.IsNullOrWhiteSpace(download.FileName)
                ? download.FileName!
                : Path.GetFileName(winner.AbsolutePath);
        if (string.IsNullOrWhiteSpace(candidate) || candidate.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            var extension = item.Install?.Kind?.ToLowerInvariant() switch
            {
                "msi" => ".msi",
                "zip" => ".zip",
                "exe" => ".exe",
                _ => ".bin"
            };
            candidate = item.Id + extension;
        }

        return candidate;
    }

    private static string? NormalizeSha256(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    private static bool GetBool(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            1024 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 清理临时文件失败不阻断。
        }
    }

    private Task LogAsync(LogLevel level, string message, IReadOnlyDictionary<string, object?> properties)
        => _logger?.LogAsync(LogEntry.Create(level, message, null, properties), CancellationToken.None)
            ?? Task.CompletedTask;

    private sealed record ResolvedDownload(
        IReadOnlyList<DownloadCandidate> Candidates,
        string? FileName,
        string? Sha256);

    private sealed class ActionProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;

        public ActionProgress(Action<T> action) => _action = action;

        public void Report(T value) => _action(value);
    }
}
