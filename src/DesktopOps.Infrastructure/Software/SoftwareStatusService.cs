using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Software;
using DesktopOps.Infrastructure.Processes;
using Microsoft.Win32;
using Win32Registry = Microsoft.Win32.Registry;

namespace DesktopOps.Infrastructure.Software;

/// <summary>本机已安装软件条目（来自注册表卸载项或 Appx/MSIX 包）。</summary>
/// <param name="DisplayName">显示名称。</param>
/// <param name="Version">已安装版本。</param>
/// <param name="Publisher">发行者。</param>
/// <param name="UninstallString">程序和功能注册的卸载命令。</param>
/// <param name="PackageFullName">Appx/MSIX 完整包名。</param>
/// <param name="Source">来源（registry / appx）。</param>
public sealed record InstalledSoftwareEntry(
    string DisplayName,
    string? Version,
    string? Publisher,
    string? UninstallString,
    string? PackageFullName,
    string Source,
    bool IsSystemComponent = false);

/// <summary>读取本机已安装软件条目。</summary>
public interface IInstalledSoftwareSource
{
    /// <summary>读取全部已安装条目。</summary>
    Task<IReadOnlyList<InstalledSoftwareEntry>> ReadAsync(CancellationToken cancellationToken = default);
}

/// <summary>解析单个软件的最新可用版本。</summary>
public interface ISoftwareLatestVersionResolver
{
    /// <summary>解析最新版本；无法确定时返回 null。</summary>
    Task<string?> ResolveAsync(
        SoftwareCatalogItem item,
        IReadOnlyList<string> githubMirrorPrefixes,
        CancellationToken cancellationToken = default);
}

/// <summary>基于 Windows 注册表卸载项与 Appx/MSIX 包列表的已安装软件读取器。</summary>
public sealed class WindowsInstalledSoftwareSource : IInstalledSoftwareSource
{
    private readonly IProcessRunner _processRunner;

    /// <summary>创建读取器。</summary>
    public WindowsInstalledSoftwareSource(IProcessRunner processRunner)
    {
        _processRunner = processRunner;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<InstalledSoftwareEntry>> ReadAsync(CancellationToken cancellationToken = default)
    {
        var entries = new List<InstalledSoftwareEntry>();
        ReadUninstallKey(Win32Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", entries);
        ReadUninstallKey(Win32Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", entries);
        ReadUninstallKey(Win32Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", entries);
        entries.AddRange(await ReadAppxPackagesAsync(cancellationToken).ConfigureAwait(false));
        return entries;
    }

    private static void ReadUninstallKey(RegistryKey root, string path, List<InstalledSoftwareEntry> entries)
    {
        try
        {
            using var key = root.OpenSubKey(path);
            if (key is null)
            {
                return;
            }

            foreach (var name in key.GetSubKeyNames())
            {
                try
                {
                    using var sub = key.OpenSubKey(name);
                    if (sub is null)
                    {
                        continue;
                    }

                    var isSystemComponent = false;
                    if (sub.GetValue("SystemComponent") is { } systemComponentValue)
                    {
                        try
                        {
                            isSystemComponent = Convert.ToInt32(systemComponentValue, CultureInfo.InvariantCulture) == 1;
                        }
                        catch (Exception exception) when (exception is FormatException or InvalidCastException)
                        {
                        }
                    }

                    var displayName = (sub.GetValue("DisplayName") as string)?.Trim();
                    if (string.IsNullOrWhiteSpace(displayName))
                    {
                        continue;
                    }

                    var uninstall = (sub.GetValue("UninstallString") as string)?.Trim();
                    if (string.IsNullOrWhiteSpace(uninstall))
                    {
                        uninstall = (sub.GetValue("QuietUninstallString") as string)?.Trim();
                    }

                    entries.Add(new InstalledSoftwareEntry(
                        displayName,
                        (sub.GetValue("DisplayVersion") as string)?.Trim(),
                        (sub.GetValue("Publisher") as string)?.Trim(),
                        string.IsNullOrWhiteSpace(uninstall) ? null : uninstall,
                        null,
                        "registry",
                        isSystemComponent));
                }
                catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or FormatException or InvalidCastException)
                {
                }
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
        }
    }

    private async Task<IEnumerable<InstalledSoftwareEntry>> ReadAppxPackagesAsync(CancellationToken cancellationToken)
    {
        var entries = new List<InstalledSoftwareEntry>();
        try
        {
            var result = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "powershell.exe",
                    Arguments =
                    [
                        "-NoProfile",
                        "-NonInteractive",
                        "-Command",
                        "Get-AppxPackage | ForEach-Object { $_.Name + '|' + $_.Version + '|' + $_.PackageFullName }"
                    ],
                    Timeout = TimeSpan.FromSeconds(25)
                },
                cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                return entries;
            }

            foreach (var rawLine in result.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = rawLine.Split('|');
                if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[0]))
                {
                    continue;
                }

                entries.Add(new InstalledSoftwareEntry(
                    parts[0].Trim(),
                    parts[1].Trim(),
                    null,
                    null,
                    parts.Length > 2 ? parts[2].Trim() : null,
                    "appx"));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
        }

        return entries;
    }
}

/// <summary>软件安装状态与版本匹配规则。</summary>
public static class SoftwareInstallationMatcher
{
    private static readonly string[] SkipDetectionInstallKinds = ["command", "manualimport", "powershellbundle", "zip", "uvtool"];

    private static readonly Regex ParentheticalRegex = new(@"（[^）]*）|\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex VersionTokenRegex = new(
        @"\b[Vv]?\d+(?:\.\d+)+(?:\.x)?\b|\b[Vv]\d+R\d+(?:C\d+)*[A-Za-z0-9]*\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex SuffixRegex = new(
        "(最新版|官方客户端|官方启动器|官方版|中文版|社区版|客户端|启动器|浏览器|设备镜像|防火墙镜像)$",
        RegexOptions.Compiled);
    private static readonly Regex NormalizeNoiseRegex = new(@"[\s\(\)（）\[\]【】\-_/\\:：·.,，。+]+", RegexOptions.Compiled);

    /// <summary>在已安装条目中查找与清单条目匹配的项。</summary>
    public static InstalledSoftwareEntry? FindMatch(SoftwareCatalogItem item, IReadOnlyList<InstalledSoftwareEntry> entries)
    {
        InstalledSoftwareEntry? best = null;
        var bestRank = -1;
        foreach (var entry in entries)
        {
            if (!IsMatch(item, entry))
            {
                continue;
            }

            var hasVersion = !string.IsNullOrWhiteSpace(entry.Version);
            var rank = (hasVersion ? 2 : 0) + (entry.IsSystemComponent ? 0 : 1);
            if (rank > bestRank)
            {
                best = entry;
                bestRank = rank;
            }

            if (bestRank == 3)
            {
                break;
            }
        }

        return best;
    }

    /// <summary>判断单个已安装条目是否匹配清单条目。</summary>
    public static bool IsMatch(SoftwareCatalogItem item, InstalledSoftwareEntry entry)
    {
        if (string.Equals(entry.Source, "appx", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(item.DetectionAppxName)
                && string.Equals(entry.DisplayName, item.DetectionAppxName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return item.DetectionDisplayNamePatterns.Count > 0
                && item.DetectionDisplayNamePatterns.Any(pattern => Regex.IsMatch(
                    entry.DisplayName,
                    pattern,
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        }

        if (string.Equals(entry.Source, "registry", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(item.DetectionAppxName)
                && item.DetectionDisplayNamePatterns.Count == 0)
            {
                return false;
            }

            if (entry.IsSystemComponent && item.DetectionDisplayNamePatterns.Count == 0)
            {
                return false;
            }

            if (!MatchesPublisher(item, entry))
            {
                return false;
            }

            var patterns = item.DetectionDisplayNamePatterns.Count > 0
                ? item.DetectionDisplayNamePatterns
                : BuildDefaultDisplayPatterns(item, includeSkipped: false);
            if (patterns.Count == 0)
            {
                return false;
            }

            if (item.DetectionDisplayNamePatterns.Count > 0)
            {
                return patterns.Any(pattern => Regex.IsMatch(
                    entry.DisplayName,
                    pattern,
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
            }

            var displayNormalized = Normalize(entry.DisplayName);
            foreach (var pattern in patterns)
            {
                var candidate = Normalize(pattern);
                if (candidate.Length < 2)
                {
                    continue;
                }

                if (displayNormalized.Contains(candidate, StringComparison.Ordinal))
                {
                    return true;
                }

                if (displayNormalized.Length >= 3 && candidate.Contains(displayNormalized, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>按清单名称生成默认的 DisplayName 匹配候选。</summary>
    public static IReadOnlyList<string> BuildDefaultDisplayPatterns(SoftwareCatalogItem item)
        => BuildDefaultDisplayPatterns(item, includeSkipped: true);

    /// <summary>按清单 detect.filePaths 判定 CLI 工具是否已安装（支持环境变量展开）。</summary>
    public static bool MatchFilePaths(IReadOnlyList<string>? filePaths)
    {
        if (filePaths is null || filePaths.Count == 0)
        {
            return false;
        }

        foreach (var raw in filePaths)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string expanded;
            try
            {
                expanded = Environment.ExpandEnvironmentVariables(raw.Trim());
            }
            catch (Exception exception) when (exception is ArgumentException or PlatformNotSupportedException)
            {
                continue;
            }

            if (!Path.IsPathRooted(expanded))
            {
                continue;
            }

            if (File.Exists(expanded) || Directory.Exists(expanded))
            {
                return true;
            }
        }

        return false;
    }

    private static List<string> BuildDefaultDisplayPatterns(SoftwareCatalogItem item, bool includeSkipped)
    {
        if (!includeSkipped && SkipDetectionInstallKinds.Contains(item.InstallKind, StringComparer.OrdinalIgnoreCase))
        {
            return [];
        }

        var names = new List<string>();
        var cleaned = ParentheticalRegex.Replace(item.Name, " ");
        names.Add(cleaned);
        foreach (Match match in ParentheticalRegex.Matches(item.Name))
        {
            names.Add(match.Value.Trim('（', '）', '(', ')'));
        }

        var results = new List<string>();
        foreach (var raw in names)
        {
            var text = VersionTokenRegex.Replace(raw, " ").Trim();
            text = SuffixRegex.Replace(text, string.Empty).Trim();
            text = NormalizeNoiseRegex.Replace(text, string.Empty);
            if (text.Length >= 2 && !results.Contains(text, StringComparer.Ordinal))
            {
                results.Add(text);
            }
        }

        return results;
    }

    private static bool MatchesPublisher(SoftwareCatalogItem item, InstalledSoftwareEntry entry)
    {
        if (item.DetectionPublisherPatterns.Count == 0)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(entry.Publisher))
        {
            return false;
        }

        return item.DetectionPublisherPatterns.Any(pattern => Regex.IsMatch(
            entry.Publisher,
            pattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
    }

    private static string Normalize(string value)
        => NormalizeNoiseRegex.Replace(value, string.Empty).ToLowerInvariant();
}

/// <summary>最新版本解析器：GitHub Release / winget show / 直链与清单版本。</summary>
public sealed class SoftwareLatestVersionResolver : ISoftwareLatestVersionResolver
{
    private const int GitHubEndpointTimeoutSeconds = 8;
    private const int WingetTimeoutSeconds = 10;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(20);

    private readonly HttpClient _httpClient;
    private readonly IProcessRunner _processRunner;
    private readonly ConcurrentDictionary<string, (string Version, DateTimeOffset ExpiresAt)> _cache = new(StringComparer.Ordinal);

    private static readonly Regex UrlVersionRegex = new(@"(?<![0-9.])(\d+(?:\.\d+){1,3})(?![0-9.])", RegexOptions.Compiled);
    private static readonly Regex WingetVersionRegex = new(@"(?im)^\s*(?:Version|版本)\s*[:：]\s*(\S+)", RegexOptions.Compiled);

    /// <summary>创建解析器。</summary>
    public SoftwareLatestVersionResolver(HttpClient httpClient, IProcessRunner processRunner)
    {
        _httpClient = httpClient;
        _processRunner = processRunner;
    }

    /// <inheritdoc />
    public async Task<string?> ResolveAsync(
        SoftwareCatalogItem item,
        IReadOnlyList<string> githubMirrorPrefixes,
        CancellationToken cancellationToken = default)
    {
        var kind = item.DownloadKind.ToLowerInvariant();
        var cacheKey = kind switch
        {
            "githubrelease" when !string.IsNullOrWhiteSpace(item.GitHubRepo)
                => $"github:{item.GitHubRepo}|{item.GitHubAssetRegex}",
            "winget" when !string.IsNullOrWhiteSpace(item.WingetPackageId)
                => $"winget:{item.WingetPackageId}",
            _ => null
        };
        if (cacheKey is not null && TryGetCached(cacheKey, out var cached))
        {
            return cached;
        }

        var version = kind switch
        {
            "githubrelease" when !string.IsNullOrWhiteSpace(item.GitHubRepo)
                => await ResolveGitHubAsync(item, githubMirrorPrefixes, cancellationToken).ConfigureAwait(false) ?? ResolveStaticOrUrl(item),
            "winget" when !string.IsNullOrWhiteSpace(item.WingetPackageId)
                => await ResolveWingetAsync(item.WingetPackageId, cancellationToken).ConfigureAwait(false) ?? ResolveStaticOrUrl(item),
            "direct" => ResolveStaticOrUrl(item),
            _ => ResolveStaticVersion(item.Version)
        };
        if (cacheKey is not null && !string.IsNullOrWhiteSpace(version))
        {
            _cache[cacheKey] = (version, DateTimeOffset.UtcNow.Add(CacheTtl));
        }

        return version;
    }

    private bool TryGetCached(string key, out string? version)
    {
        if (_cache.TryGetValue(key, out var entry))
        {
            if (entry.ExpiresAt > DateTimeOffset.UtcNow)
            {
                version = entry.Version;
                return true;
            }

            _cache.TryRemove(key, out _);
        }

        version = null;
        return false;
    }

    /// <summary>从直链中提取版本号（取最后一个版本形态的片段）。</summary>
    public static string? TryExtractVersionFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var matches = UrlVersionRegex.Matches(url);
        return matches.Count == 0 ? null : matches[^1].Value;
    }

    /// <summary>解析 GitHub Release 列表 JSON，返回首个匹配资产（或无资产正则时首个稳定版）的标签。</summary>
    public static string? ParseGitHubReleaseVersion(string json, string? assetRegex)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        Regex? regex = null;
        if (!string.IsNullOrWhiteSpace(assetRegex))
        {
            regex = new Regex(assetRegex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            if (release.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            var tag = release.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag))
            {
                continue;
            }

            if (regex is null)
            {
                return NormalizeTagVersion(tag);
            }

            if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array
                && assets.EnumerateArray().Any(asset =>
                    asset.TryGetProperty("name", out var name)
                    && name.GetString() is { } assetName
                    && regex.IsMatch(assetName)))
            {
                return NormalizeTagVersion(tag);
            }
        }

        return null;
    }

    private static string NormalizeTagVersion(string tag)
        => tag.Trim().TrimStart('v', 'V');

    private static string? ResolveStaticVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        var trimmed = version.Trim();
        if (trimmed.Contains("latest", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("最新", StringComparison.Ordinal)
            || !trimmed.Any(char.IsDigit))
        {
            return null;
        }

        return trimmed;
    }

    private static string? ResolveStaticOrUrl(SoftwareCatalogItem item)
        => ResolveStaticVersion(item.Version) ?? TryExtractVersionFromUrl(item.DownloadUrl);

    private async Task<string?> ResolveGitHubAsync(
        SoftwareCatalogItem item,
        IReadOnlyList<string> githubMirrorPrefixes,
        CancellationToken cancellationToken)
    {
        var apiUrl = $"https://api.github.com/repos/{item.GitHubRepo}/releases?per_page=15";
        var endpoints = new List<string> { apiUrl };
        foreach (var prefix in githubMirrorPrefixes)
        {
            if (string.IsNullOrWhiteSpace(prefix))
            {
                continue;
            }

            var normalized = prefix.EndsWith('/') ? prefix : prefix + "/";
            endpoints.Add(normalized + apiUrl);
        }

        using var raceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = endpoints
            .Select(endpoint => FetchGitHubVersionAsync(endpoint, item.GitHubAssetRegex, raceCts.Token, cancellationToken))
            .ToList();
        while (pending.Count > 0)
        {
            var completed = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(completed);
            string? version;
            try
            {
                version = await completed.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(version))
            {
                raceCts.Cancel();
                return version;
            }
        }

        return null;
    }

    private async Task<string?> FetchGitHubVersionAsync(
        string endpoint,
        string? assetRegex,
        CancellationToken raceToken,
        CancellationToken outerToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(raceToken, outerToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(GitHubEndpointTimeoutSeconds));
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint));
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await _httpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return ParseGitHubReleaseVersion(json, assetRegex);
        }
        catch (OperationCanceledException) when (!outerToken.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (UriFormatException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<string?> ResolveWingetAsync(string packageId, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "winget",
                    Arguments = ["show", "--id", packageId, "--exact", "--source", "winget", "--disable-interactivity", "--accept-source-agreements"],
                    Timeout = TimeSpan.FromSeconds(WingetTimeoutSeconds)
                },
                cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                return null;
            }

            var match = WingetVersionRegex.Match(result.StandardOutput);
            return match.Success ? match.Groups[1].Value.Trim() : null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return null;
        }
    }
}

/// <summary>软件安装状态服务：检测已安装版本/最新版本，并通过 Windows 程序和功能通道卸载。</summary>
public sealed class SoftwareStatusService : ISoftwareStatusService
{
    private readonly string _manifestPath;
    private readonly IInstalledSoftwareSource _installedSource;
    private readonly ISoftwareLatestVersionResolver _latestResolver;
    private readonly IProcessRunner _processRunner;
    private readonly IStructuredLogger? _logger;
    private readonly string? _pythonExecutablePath;
    private readonly string? _uvExecutablePath;
    private readonly Func<IReadOnlyList<string>, bool> _filePathMatcher;

    /// <summary>创建使用 Windows 注册表/Appx 与在线版本探测的状态服务。</summary>
    public SoftwareStatusService(
        string manifestPath,
        HttpClient httpClient,
        IProcessRunner processRunner,
        IStructuredLogger? logger = null)
        : this(
            manifestPath,
            new WindowsInstalledSoftwareSource(processRunner),
            new SoftwareLatestVersionResolver(httpClient, processRunner),
            processRunner,
            logger)
    {
    }

    /// <summary>创建可注入检测源的测试构造函数。</summary>
    public SoftwareStatusService(
        string manifestPath,
        IInstalledSoftwareSource installedSource,
        ISoftwareLatestVersionResolver latestResolver,
        IProcessRunner processRunner,
        IStructuredLogger? logger = null,
        string? pythonExecutable = null,
        string? uvExecutable = null,
        Func<IReadOnlyList<string>, bool>? filePathMatcher = null)
    {
        _manifestPath = manifestPath;
        _installedSource = installedSource;
        _latestResolver = latestResolver;
        _processRunner = processRunner;
        _logger = logger;
        _pythonExecutablePath = pythonExecutable;
        _uvExecutablePath = uvExecutable;
        _filePathMatcher = filePathMatcher ?? SoftwareInstallationMatcher.MatchFilePaths;
    }

    /// <inheritdoc />
    public async Task<SoftwareInspectionResult> InspectAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var index = SoftwareCatalogIndex.Load(_manifestPath);
            var items = index.OrderedItems().Select(index.ToCatalogItem).ToArray();
            var installedTask = _installedSource.ReadAsync(cancellationToken);
            var mirrorPrefixes = (index.Document.RoutePolicy?.GithubMirrors ?? [])
                .Select(mirror => mirror.Prefix)
                .Where(prefix => !string.IsNullOrWhiteSpace(prefix))
                .Select(prefix => prefix!)
                .ToArray();

            using var githubGate = new SemaphoreSlim(8);
            using var wingetGate = new SemaphoreSlim(2);
            var latestTasks = items.Select(async item =>
            {
                var gate = string.Equals(item.DownloadKind, "githubRelease", StringComparison.OrdinalIgnoreCase)
                    ? githubGate
                    : string.Equals(item.DownloadKind, "winget", StringComparison.OrdinalIgnoreCase)
                        ? wingetGate
                        : null;
                if (gate is not null)
                {
                    await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                }

                try
                {
                    return (Id: item.Id!, Version: await _latestResolver.ResolveAsync(item, mirrorPrefixes, cancellationToken).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return (Id: item.Id!, Version: (string?)null);
                }
                catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException or InvalidOperationException)
                {
                    return (Id: item.Id!, Version: (string?)null);
                }
                finally
                {
                    gate?.Release();
                }
            }).ToArray();
            var entries = await installedTask.ConfigureAwait(false);
            var latestByItem = (await Task.WhenAll(latestTasks).ConfigureAwait(false))
                .ToDictionary(pair => pair.Id, pair => pair.Version, StringComparer.Ordinal);

            var statuses = new List<SoftwarePackageStatus>(items.Length);
            foreach (var item in items)
            {
                var match = SoftwareInstallationMatcher.FindMatch(item, entries);
                var fileHit = match is null && SoftwareInstallationMatcher.MatchFilePaths(item.DetectionFilePaths);
                statuses.Add(new SoftwarePackageStatus(
                    item.Id,
                    match is not null || fileHit,
                    match?.Version,
                    latestByItem.GetValueOrDefault(item.Id),
                    match?.DisplayName ?? (fileHit ? item.Name : null)));
            }

            var installedCount = statuses.Count(status => status.IsInstalled);
            var updateCount = statuses.Count(status => status.IsInstalled && SoftwareVersionComparer.IsUpgradeAvailable(status.InstalledVersion, status.LatestVersion));
            return new SoftwareInspectionResult(
                true,
                $"已检测 {installedCount} 项已安装，{updateCount} 项可更新。",
                statuses);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is SoftwareCatalogException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new SoftwareInspectionResult(false, "软件状态检测失败：" + exception.Message, []);
        }
    }

    /// <inheritdoc />
    public async Task<SoftwareUninstallResult> UninstallAsync(string packageId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        try
        {
            var index = SoftwareCatalogIndex.Load(_manifestPath);
            if (!index.ById.TryGetValue(packageId, out var definition))
            {
                return new SoftwareUninstallResult(false, false, "未知的软件标识：" + packageId);
            }

            var item = index.ToCatalogItem(definition);
            var entries = await _installedSource.ReadAsync(cancellationToken).ConfigureAwait(false);
            var match = SoftwareInstallationMatcher.FindMatch(item, entries);
            if (match is null && definition.Uninstall is { } packageUninstall)
            {
                return await UninstallWithPackageManagerAsync(item, packageUninstall, cancellationToken).ConfigureAwait(false);
            }

            if (match is null)
            {
                if (_filePathMatcher(item.DetectionFilePaths))
                {
                    return new SoftwareUninstallResult(
                        false,
                        false,
                        $"检测到安装文件，但该条目未提供包管理器自动卸载规则，仅支持手动卸载：请按软件卡片{definition.Name}的说明执行。");
                }

                return new SoftwareUninstallResult(false, false, "未在本机检测到该软件。");
            }

            if (string.Equals(match.Source, "appx", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(match.PackageFullName))
            {
                var escaped = match.PackageFullName.Replace("'", "''", StringComparison.Ordinal);
                await _processRunner.RunAsync(
                    new ProcessRequest
                    {
                        FileName = "powershell.exe",
                        Arguments =
                        [
                            "-NoProfile",
                            "-NonInteractive",
                            "-ExecutionPolicy",
                            "Bypass",
                            "-Command",
                            $"Remove-AppxPackage -Package '{escaped}'"
                        ],
                        Timeout = TimeSpan.FromMinutes(10)
                    },
                    cancellationToken).ConfigureAwait(false);
                var after = await _installedSource.ReadAsync(cancellationToken).ConfigureAwait(false);
                if (SoftwareInstallationMatcher.FindMatch(item, after) is null)
                {
                    return new SoftwareUninstallResult(true, true, "已通过 Windows 应用包通道卸载。");
                }

                return new SoftwareUninstallResult(false, false, "已调用系统应用包卸载，但尚未检测到卸载完成，请稍后刷新状态。");
            }

            if (!string.IsNullOrWhiteSpace(match.UninstallString))
            {
                var (executable, arguments) = SplitCommandLine(match.UninstallString);
                var result = await _processRunner.RunAsync(
                    new ProcessRequest
                    {
                        FileName = executable,
                        Arguments = arguments,
                        Timeout = TimeSpan.FromMinutes(30)
                    },
                    cancellationToken).ConfigureAwait(false);
                var after = await _installedSource.ReadAsync(cancellationToken).ConfigureAwait(false);
                if (SoftwareInstallationMatcher.FindMatch(item, after) is null)
                {
                    return new SoftwareUninstallResult(true, true, "已通过 Windows 程序和功能的卸载命令完成卸载。");
                }

                var success = result.ExitCode is 0 or 3010 or 1641;
                return new SoftwareUninstallResult(
                    success,
                    false,
                    success
                        ? "卸载程序已结束，但尚未检测到卸载完成，请按向导操作或稍后刷新状态。"
                        : $"卸载程序退出码 {result.ExitCode}，请按 Windows 向导处理。");
            }

            var fallback = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "control.exe",
                    Arguments = ["appwiz.cpl"],
                    Timeout = TimeSpan.FromSeconds(30)
                },
                cancellationToken).ConfigureAwait(false);
            return new SoftwareUninstallResult(
                fallback.ExitCode == 0,
                false,
                "未找到可调用的卸载命令，已打开 Windows「程序和功能」，请在列表中手动卸载。");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is SoftwareCatalogException or IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new SoftwareUninstallResult(false, false, "卸载失败：" + exception.Message);
        }
    }

    private async Task<SoftwareUninstallResult> UninstallWithPackageManagerAsync(
        SoftwareCatalogItem item,
        SoftwareUninstallDefinition uninstall,
        CancellationToken cancellationToken)
    {
        var kind = uninstall.Kind!.ToLowerInvariant();
        var packageName = uninstall.PackageName!;
        string fileName;
        List<string> uninstallArgs;
        List<string> verifyArgs;
        switch (kind)
        {
            case "pip":
                fileName = SoftwareExecutableResolver.ResolvePythonExecutable(_pythonExecutablePath);
                uninstallArgs = ["-m", "pip", "uninstall", "-y", packageName];
                verifyArgs = ["-m", "pip", "show", packageName];
                break;
            case "uvtool":
                fileName = !string.IsNullOrWhiteSpace(_uvExecutablePath)
                    ? _uvExecutablePath!
                    : SoftwareExecutableResolver.ResolveUvExecutable(_pythonExecutablePath);
                uninstallArgs = ["tool", "uninstall", packageName];
                verifyArgs = ["tool", "list"];
                break;
            default:
                return new SoftwareUninstallResult(false, false, $"不支持的包管理器卸载类型：{uninstall.Kind}");
        }

        var removed = await _processRunner.RunAsync(
            new ProcessRequest
            {
                FileName = fileName,
                Arguments = uninstallArgs,
                Timeout = TimeSpan.FromMinutes(10)
            },
            cancellationToken).ConfigureAwait(false);
        if (removed.ExitCode != 0)
        {
            return new SoftwareUninstallResult(false, false, $"包管理器卸载失败（退出码 {removed.ExitCode}），可尝试手动执行：{FormatCommand(kind, packageName)}");
        }

        var verify = await _processRunner.RunAsync(
            new ProcessRequest
            {
                FileName = fileName,
                Arguments = verifyArgs,
                Timeout = TimeSpan.FromMinutes(1)
            },
            cancellationToken).ConfigureAwait(false);

        // filePaths 同时复查其它安装渠道产物（如 uv 的 WinGet Links / .local\bin），防止 pip 未命中却误报已卸干净。
        var fileStillPresent = _filePathMatcher(item.DetectionFilePaths);
        var pipNotFound = kind == "pip" && IsPipPackageNotFound(verify);
        var gone = kind == "pip"
            ? pipNotFound && !fileStillPresent
            : verify.ExitCode == 0 && !ToolListContainsPackage(verify.StandardOutput, packageName) && !fileStillPresent;
        if (gone)
        {
            return new SoftwareUninstallResult(true, true, $"已通过 {FormatCommand(kind, packageName)} 卸载并确认包已移除。");
        }

        if (fileStillPresent)
        {
            return new SoftwareUninstallResult(
                true,
                false,
                $"已执行 {FormatCommand(kind, packageName)}，但仍检测到文件路径对应的工具（可能由 WinGet 等其它渠道安装），请用对应渠道卸载后点「刷新状态」。");
        }

        if (kind == "pip" && verify.ExitCode != 0 && !pipNotFound)
        {
            return new SoftwareUninstallResult(
                true,
                false,
                $"已执行 {FormatCommand(kind, packageName)}，但复核命令执行失败，无法确认包已移除，请点击「刷新状态」复查或手动执行 python -m pip show {packageName}。");
        }

        return new SoftwareUninstallResult(
            true,
            false,
            $"已执行 {FormatCommand(kind, packageName)}，但复核时仍检测到该包（或复核命令不可用），请点击「刷新状态」复查。");
    }

    private static bool IsPipPackageNotFound(ProcessResult result)
    {
        if (result.ExitCode == 0)
        {
            return false;
        }

        var combined = (result.StandardOutput ?? string.Empty) + "\n" + (result.StandardError ?? string.Empty);
        return combined.Contains("Package(s) not found", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatCommand(string kind, string packageName)
        => kind == "pip"
            ? $"python -m pip uninstall -y {packageName}"
            : $"uv tool uninstall {packageName}";

    private static bool ToolListContainsPackage(string output, string packageName)
    {
        foreach (var rawLine in (output ?? string.Empty).Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var separator = line.IndexOfAny([' ', '\t']);
            var token = separator < 0 ? line : line[..separator];
            if (string.Equals(token, packageName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>拆分 UninstallString 为可执行文件与参数列表。</summary>
    public static (string FileName, IReadOnlyList<string> Arguments) SplitCommandLine(string commandLine)
    {
        var trimmed = commandLine.Trim();
        if (trimmed.Length == 0)
        {
            return (string.Empty, []);
        }

        var executable = new System.Text.StringBuilder();
        var index = 0;
        if (trimmed[0] == '"')
        {
            index = 1;
            while (index < trimmed.Length && trimmed[index] != '"')
            {
                executable.Append(trimmed[index++]);
            }

            if (index < trimmed.Length)
            {
                index++;
            }
        }
        else
        {
            while (index < trimmed.Length && !char.IsWhiteSpace(trimmed[index]))
            {
                executable.Append(trimmed[index++]);
            }
        }

        var args = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;
        for (; index < trimmed.Length; index++)
        {
            var ch = trimmed[index];
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    args.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0)
        {
            args.Add(current.ToString());
        }

        return (executable.ToString(), args);
    }
}
