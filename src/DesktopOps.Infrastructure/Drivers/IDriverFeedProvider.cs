using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopOps.Core.Drivers;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>驱动官方来源提供者（只读检索元数据；不直接静默下载安装）。</summary>
public interface IDriverFeedProvider
{
    DriverFeedSource Source { get; }

    string Id { get; }

    bool Enabled { get; }

    Task<DriverFeedResult> QueryAsync(
        DriverFeedQuery query,
        DriverFeedOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>解析候选的最终下载直链（默认原样返回 DownloadUrl；目录源按需请求 DownloadDialog）。</summary>
    Task<string?> ResolveDownloadUrlAsync(DriverFeedEntry entry, CancellationToken cancellationToken = default)
        => Task.FromResult(entry.DownloadUrl);
}

/// <summary>Windows Update 只读搜索提供者（复用 WindowsUpdateDriverService，不下载）。</summary>
public sealed class WindowsUpdateFeedProvider : IDriverFeedProvider
{
    private readonly WindowsUpdateDriverService _service;

    public WindowsUpdateFeedProvider(WindowsUpdateDriverService service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
    }

    public DriverFeedSource Source => DriverFeedSource.WindowsUpdate;

    public string Id => "windows-update";

    public bool Enabled => true;

    public async Task<DriverFeedResult> QueryAsync(
        DriverFeedQuery query,
        DriverFeedOptions options,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var candidates = await _service.SearchAsync(cancellationToken).ConfigureAwait(false);
            var entries = candidates
                .Where(c => c.HardwareIds.Count == 0 || c.HardwareIds.Any(id =>
                    string.Equals(id, query.HardwareId, StringComparison.OrdinalIgnoreCase)))
                .Select(c => new DriverFeedEntry(
                    DriverFeedSource.WindowsUpdate,
                    Id,
                    c.InfName,
                    c.Version,
                    c.DriverDate,
                    c.HardwareIds,
                    c.IsSigned,
                    null,
                    null,
                    null,
                    "windows-update:" + c.InfName,
                    null,
                    c.DriverClass))
                .ToList();
            return DriverFeedResult.Ok(Source, Id, entries);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or HttpRequestException)
        {
            return DriverFeedResult.Fail(Source, Id, "FeedQueryFailed", exception.Message);
        }
    }
}

/// <summary>微软更新目录提供者（Search.aspx 检索 + DownloadDialog.aspx 解析 cab 直链；端点与参数均已实测验证）。</summary>
public sealed partial class UpdateCatalogFeedProvider : IDriverFeedProvider
{
    public const string VerifiedBrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";

    private readonly HttpClient _httpClient;
    private readonly DriverFeedSourceConfig _config;
    private readonly IReadOnlyList<string> _allowedHosts;

    public UpdateCatalogFeedProvider(
        HttpClient httpClient,
        DriverFeedSourceConfig config,
        IReadOnlyList<string> allowedHosts)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _allowedHosts = allowedHosts ?? [];
    }

    public DriverFeedSource Source => DriverFeedSource.UpdateCatalog;

    public string Id => _config.Id;

    public bool Enabled => _config.Enabled;

    public async Task<DriverFeedResult> QueryAsync(
        DriverFeedQuery query,
        DriverFeedOptions options,
        CancellationToken cancellationToken = default)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(_config.Endpoint))
        {
            return DriverFeedResult.Fail(Source, Id, "ProviderDisabled", "更新目录来源未启用或缺少已验证端点。");
        }

        if (!IsAllowedHttps(_config.Endpoint, _allowedHosts))
        {
            return DriverFeedResult.Fail(Source, Id, "EndpointNotAllowed", "更新目录端点不在 HTTPS 白名单内。");
        }

        var searchUrl = _config.Endpoint
            + (_config.Endpoint.Contains('?', StringComparison.Ordinal) ? "&" : "?")
            + "q=" + Uri.EscapeDataString(query.HardwareId);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, searchUrl);
            request.Headers.TryAddWithoutValidation(
                "User-Agent",
                string.IsNullOrWhiteSpace(_config.BrowserUserAgent) ? VerifiedBrowserUserAgent : _config.BrowserUserAgent);
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return DriverFeedResult.Fail(Source, Id, "FeedHttp" + (int)response.StatusCode, "更新目录返回 HTTP " + (int)response.StatusCode);
            }

            var html = await ReadLimitedAsync(response, Math.Min(options.MaxDownloadBytes, 32L * 1024 * 1024), cancellationToken)
                .ConfigureAwait(false);
            var items = ParseSearchHtml(html)
                .Where(i => i.Classification.Contains("Driver", StringComparison.OrdinalIgnoreCase))
                .Where(i => !string.IsNullOrWhiteSpace(i.Version))
                .ToList();

            var entries = new List<DriverFeedEntry>();
            foreach (var item in items)
            {
                _config.Sha256Overrides.TryGetValue(item.UpdateId, out var shaById);
                if (shaById is null)
                {
                    _config.Sha256Overrides.TryGetValue(item.Version, out shaById);
                }

                entries.Add(new DriverFeedEntry(
                    Source,
                    Id,
                    item.Title,
                    item.Version,
                    item.LastUpdated,
                    [query.HardwareId],
                    IsSigned: true,
                    DownloadUrl: null,
                    ExpectedSha256: shaById,
                    ExpectedSizeBytes: item.SizeBytes,
                    ManifestEntryId: Id + ":" + item.UpdateId,
                    item.UpdateId,
                    item.Classification));
            }

            return DriverFeedResult.Ok(Source, Id, entries);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return DriverFeedResult.Fail(Source, Id, "SourceTimeout", "微软更新目录请求超时。");
        }
        catch (HttpRequestException exception)
        {
            return DriverFeedResult.Fail(Source, Id, "SourceUnreachable", exception.Message);
        }
        catch (IOException exception)
        {
            return DriverFeedResult.Fail(Source, Id, "SourceReadFailed", exception.Message);
        }
    }

    /// <summary>实测验证的 DownloadDialog POST 解析 cab 直链。</summary>
    public async Task<string?> ResolveDownloadUrlAsync(DriverFeedEntry entry, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(entry.DownloadUrl))
        {
            return entry.DownloadUrl;
        }

        if (!Enabled || string.IsNullOrWhiteSpace(_config.DownloadDialogEndpoint) || string.IsNullOrWhiteSpace(entry.UpdateId))
        {
            return null;
        }

        if (!IsAllowedHttps(_config.DownloadDialogEndpoint, _allowedHosts))
        {
            return null;
        }

        var size = entry.ExpectedSizeBytes ?? 0L;
        var payload = JsonSerializer.Serialize(new[]
        {
            new { size, languages = "", uidInfo = entry.UpdateId, updateID = entry.UpdateId }
        });
        using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("updateIDs", payload)]);
        using var request = new HttpRequestMessage(HttpMethod.Post, _config.DownloadDialogEndpoint) { Content = content };
        request.Headers.TryAddWithoutValidation(
            "User-Agent",
            string.IsNullOrWhiteSpace(_config.BrowserUserAgent) ? VerifiedBrowserUserAgent : _config.BrowserUserAgent);

        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var urls = ParseCabUrls(html);
        return urls.FirstOrDefault(url => IsAllowedHttps(url, _allowedHosts));
    }

    /// <summary>解析 Search.aspx HTML 行（结构已于 2026-12-25 实测核对：id="{guid}_R{n}"，C1 标题/C3 分类/C4 日期/C5 版本）。</summary>
    public static IReadOnlyList<CatalogSearchRow> ParseSearchHtml(string html)
    {
        var rows = new List<CatalogSearchRow>();
        if (string.IsNullOrWhiteSpace(html))
        {
            return rows;
        }

        foreach (Match row in RowRegex().Matches(html))
        {
            var guid = row.Groups["id"].Value;
            var body = row.Groups["body"].Value;
            var cells = CellRegex().Matches(body)
                .Select(m => CleanHtml(m.Groups["text"].Value))
                .ToList();
            if (cells.Count < 6)
            {
                continue;
            }

            long? size = null;
            var sizeMatch = SizeRegex().Match(body);
            if (sizeMatch.Success && long.TryParse(sizeMatch.Groups["size"].Value, out var parsedSize))
            {
                size = parsedSize;
            }

            rows.Add(new CatalogSearchRow(
                guid,
                cells[1],
                cells.Count > 3 ? cells[3] : string.Empty,
                cells.Count > 4 ? cells[4] : string.Empty,
                cells.Count > 5 ? cells[5] : string.Empty,
                size));
        }

        return rows;
    }

    /// <summary>解析 DownloadDialog.aspx 返回脚本中的 downloadInformation.files[].url。</summary>
    public static IReadOnlyList<string> ParseCabUrls(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return [];
        }

        return CabUrlRegex().Matches(html)
            .Select(m => m.Groups["url"].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static bool IsAllowedHttps(string url, IReadOnlyList<string> allowedHosts)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return allowedHosts.Any(h => DriverFeedConfigurationLoader.IsHostMatch(uri.Host, h));
    }

    internal static async Task<string> ReadLimitedAsync(
        HttpResponseMessage response,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[64 * 1024];
        long total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new IOException("响应大小超过上限。");
            }

            memory.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(memory.ToArray());
    }

    private static string CleanHtml(string fragment)
    {
        var noTags = TagRegex().Replace(fragment, " ");
        return WebUtility.HtmlDecode(noTags).Trim();
    }

    [GeneratedRegex("<tr\\s+id=\"(?<id>[0-9a-fA-F-]{36})_R\\d+\"[^>]*>(?<body>[\\s\\S]*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RowRegex();

    [GeneratedRegex("<td[^>]*>(?<text>[\\s\\S]*?)</td>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CellRegex();

    [GeneratedRegex("id=\"[^\"]+_originalSize\">(?<size>\\d+)<", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SizeRegex();

    [GeneratedRegex("files\\[\\d+\\]\\.url\\s*=\\s*'(?<url>[^']+)'", RegexOptions.CultureInvariant)]
    private static partial Regex CabUrlRegex();

    [GeneratedRegex("<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex TagRegex();
}

/// <summary>解析出的更新目录一行。</summary>
public sealed record CatalogSearchRow(
    string UpdateId,
    string Title,
    string Classification,
    string LastUpdated,
    string Version,
    long? SizeBytes);

/// <summary>
/// 通用厂商官方来源提供者（JSON feed 契约：[{ version, releaseDate, url, sha256, title, hardwareIds } ]）。
/// 厂商官方接口形态各异且多数未实测：清单默认 enabled:false + TODO(verify)，未启用时不发任何网络请求。
/// </summary>
public sealed class VendorFeedProvider : IDriverFeedProvider
{
    private readonly HttpClient _httpClient;
    private readonly DriverFeedSourceConfig _config;
    private readonly IReadOnlyList<string> _allowedHosts;

    public VendorFeedProvider(
        HttpClient httpClient,
        DriverFeedSourceConfig config,
        IReadOnlyList<string> allowedHosts)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _allowedHosts = allowedHosts ?? [];
    }

    public DriverFeedSource Source => DriverFeedSource.Vendor;

    public string Id => _config.Id;

    public bool Enabled => _config.Enabled;

    public async Task<DriverFeedResult> QueryAsync(
        DriverFeedQuery query,
        DriverFeedOptions options,
        CancellationToken cancellationToken = default)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(_config.Endpoint))
        {
            return DriverFeedResult.Fail(Source, Id, "ProviderDisabled", "厂商来源未启用（未实测验证的端点禁止启用）。");
        }

        if (!UpdateCatalogFeedProvider.IsAllowedHttps(_config.Endpoint, _allowedHosts))
        {
            return DriverFeedResult.Fail(Source, Id, "EndpointNotAllowed", "厂商来源端点不在 HTTPS 白名单内。");
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _config.Endpoint);
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return DriverFeedResult.Fail(Source, Id, "FeedHttp" + (int)response.StatusCode, "厂商来源返回 HTTP " + (int)response.StatusCode);
            }

            var json = await UpdateCatalogFeedProvider.ReadLimitedAsync(response, options.MaxDownloadBytes, cancellationToken)
                .ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return DriverFeedResult.Fail(Source, Id, "FeedFormatError", "厂商来源 JSON 非数组。");
            }

            var entries = new List<DriverFeedEntry>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                string Get(string name) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                var hwids = new List<string> { query.HardwareId };
                if (item.TryGetProperty("hardwareIds", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    hwids = arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
                if (hwids.Count == 0) hwids = [query.HardwareId];
                }

                var sha = Get("sha256");
                entries.Add(new DriverFeedEntry(
                    Source,
                    Id,
                    Get("title") is { Length: > 0 } title ? title : Get("inf"),
                    Get("version"),
                    Get("releaseDate"),
                    hwids,
                    IsSigned: true,
                    Get("url"),
                    sha.Length == 64 ? sha : null,
                    null,
                    _config.Id + ":" + query.HardwareId,
                    null,
                    Get("driverClass")));
            }

            return DriverFeedResult.Ok(Source, Id, entries);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or TaskCanceledException or JsonException)
        {
            return DriverFeedResult.Fail(Source, Id, "SourceUnreachable", exception.Message);
        }
    }
}
