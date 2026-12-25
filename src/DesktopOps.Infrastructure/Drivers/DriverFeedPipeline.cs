using DesktopOps.Core.Drivers;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>驱动官方比对与下载编排请求。</summary>
public sealed record DriverFeedPipelineRequest(
    DriverBackupResult Backup,
    string UpdatesRoot,
    DriverFeedOptions Options,
    GpuProtectionPlan? GpuProtection);

/// <summary>驱动官方比对与下载编排结果（备份目录永不清除，任何失败回退备份目录）。</summary>
public sealed record DriverFeedPipelineResult(
    DriverDecisionReport Report,
    IReadOnlyList<string> OfflineBackupDirectories,
    IReadOnlyList<string> DownloadedDriverDirectories,
    IReadOnlyList<DeferredDriverDirectory> DeferredDriverDirectories);

/// <summary>驱动闭环编排：音频分类 → 来源优先级查询 → 归一化版本比对 → 下载/SHA256 → 回退备份。</summary>
public sealed class DriverFeedPipeline
{
    private readonly AudioComponentClassifier _classifier;
    private readonly IReadOnlyList<IDriverFeedProvider> _providers;
    private readonly IDriverDownloader? _downloader;
    private readonly IReadOnlyList<string> _manifestAllowedHosts;

    public DriverFeedPipeline(
        AudioComponentClassifier classifier,
        IReadOnlyList<IDriverFeedProvider> providers,
        IDriverDownloader? downloader,
        IReadOnlyList<string>? manifestAllowedHosts = null)
    {
        _classifier = classifier ?? throw new ArgumentNullException(nameof(classifier));
        _providers = providers ?? [];
        _downloader = downloader;
        _manifestAllowedHosts = manifestAllowedHosts ?? [];
    }

    public async Task<DriverFeedPipelineResult> RunAsync(
        DriverFeedPipelineRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var options = request.Options;
        var effectiveOptions = options with
        {
            AllowedHosts = options.AllowedHosts
                .Concat(_manifestAllowedHosts)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList()
        };

        var providers = _providers
            .Where(p => p.Enabled && (p.Source != DriverFeedSource.WindowsUpdate || options.AllowWindowsUpdateDrivers))
            .OrderBy(p => (int)p.Source)
            .ToList();

        var offlineDirs = new List<string>();
        var downloadedDirs = new List<string>();
        var deferredDirs = new List<DeferredDriverDirectory>();
        var items = new List<DriverDecisionItem>();

        foreach (var package in request.Backup.Packages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var files = SafeListFiles(package.ExportDirectory);
            var classification = _classifier.ClassifyPackage(
                package.InfName, package.Provider, package.ClassName, package.HardwareIds, files);

            if (classification.Kind == AudioComponentKind.AudioCompanion)
            {
                var deferReason = classification.MatchedRuleIds.Count > 0
                    || classification.Reason.Contains("命中音效伴侣", StringComparison.Ordinal)
                    || classification.Reason.Contains("伴侣文件", StringComparison.Ordinal)
                    ? DriverDeferReason.AudioCompanion
                    : DriverDeferReason.AudioMixedOrUnknown;
                deferredDirs.Add(new DeferredDriverDirectory(
                    package.ExportDirectory,
                    DriverFirstLogonKind.AudioCompanion,
                    [package.InfName],
                    classification.Reason));
                items.Add(new DriverDecisionItem(
                    package.InfName, FirstHwid(package), package.Provider, package.DriverVersion, package.DriverDate,
                    null, null, null, null, null, null,
                    DriverDecisionAction.DeferredFirstLogon, deferReason, null, "FirstLogon",
                    classification.Reason));
                continue;
            }

            var primaryHwid = FirstHwid(package);
            if (options.OfflineMode || !options.AllowVendorDriverDownload || providers.Count == 0)
            {
                items.Add(new DriverDecisionItem(
                    package.InfName, primaryHwid, package.Provider, package.DriverVersion, package.DriverDate,
                    null, null, null, null, null, null,
                    DriverDecisionAction.UseBackup, null, null, "Offline",
                    options.OfflineMode ? "OfflineMode 已开启：仅使用备份驱动" : "未开启官方驱动下载：使用备份驱动"));
                offlineDirs.Add(package.ExportDirectory);
                continue;
            }

            var query = new DriverFeedQuery(
                primaryHwid, package.InfName, package.Provider, package.ClassName, "x64",
                package.DriverVersion, package.DriverDate);
            var entries = new List<DriverFeedEntry>();
            string? firstFeedError = null;
            foreach (var provider in providers)
            {
                DriverFeedResult result;
                try
                {
                    result = await provider.QueryAsync(query, effectiveOptions, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
                {
                    result = DriverFeedResult.Fail(provider.Source, provider.Id, "SourceUnreachable", exception.Message);
                }

                if (result.Succeeded)
                {
                    entries.AddRange(result.Entries);
                }
                else
                {
                    firstFeedError ??= result.ErrorCode ?? "FeedQueryFailed";
                }
            }

            var baseline = new DriverVersionInfo(package.DriverVersion, package.DriverDate);
            var bestOverall = entries
                .Where(e => !string.IsNullOrWhiteSpace(e.Version))
                .OrderByDescending(e => e, EntryComparer.Instance)
                .ThenBy(e => (int)e.Source)
                .FirstOrDefault();
            var bestNewer = entries
                .Where(e => !string.IsNullOrWhiteSpace(e.Version)
                    && DriverVersionComparer.IsNewerNormalized(new DriverVersionInfo(e.Version, e.ReleaseDate), baseline))
                .OrderByDescending(e => e, EntryComparer.Instance)
                .ThenBy(e => (int)e.Source)
                .FirstOrDefault();

            var remoteVersion = (bestNewer ?? bestOverall)?.Version;
            var remoteSource = (bestNewer ?? bestOverall)?.Source.ToString();
            var remoteDate = (bestNewer ?? bestOverall)?.ReleaseDate;

            if (bestNewer is null)
            {
                items.Add(new DriverDecisionItem(
                    package.InfName, primaryHwid, package.Provider, package.DriverVersion, package.DriverDate,
                    remoteVersion, remoteSource, remoteDate, null, null, null,
                    DriverDecisionAction.UseBackup, null, entries.Count == 0 ? firstFeedError : null, "Offline",
                    entries.Count == 0 && firstFeedError is not null
                        ? "来源比对失败（" + firstFeedError + "），安全回退备份驱动"
                        : "无高于备份的官方新版驱动：使用备份"));
                offlineDirs.Add(package.ExportDirectory);
                continue;
            }

            var providerForEntry = providers.FirstOrDefault(p =>
                p.Source == bestNewer.Source && string.Equals(p.Id, bestNewer.ProviderId, StringComparison.Ordinal))
                ?? providers.FirstOrDefault(p => p.Source == bestNewer.Source);
            string? downloadUrl = bestNewer.DownloadUrl;
            if (downloadUrl is null && providerForEntry is not null)
            {
                try
                {
                    downloadUrl = await providerForEntry.ResolveDownloadUrlAsync(bestNewer, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException)
                {
                    downloadUrl = null;
                    firstFeedError ??= "DownloadUrlResolveFailed:" + exception.Message;
                }
            }

            var entryWithUrl = bestNewer with
            {
                DownloadUrl = downloadUrl,
                HardwareIds = bestNewer.HardwareIds.Count > 0 ? bestNewer.HardwareIds : package.HardwareIds
            };
            var urlHash = downloadUrl is null ? null : DriverDownloader.Sha256Text(downloadUrl);
            if (downloadUrl is null || _downloader is null)
            {
                items.Add(new DriverDecisionItem(
                    package.InfName, primaryHwid, package.Provider, package.DriverVersion, package.DriverDate,
                    bestNewer.Version, bestNewer.Source.ToString(), bestNewer.ReleaseDate, urlHash, null, null,
                    DriverDecisionAction.UseBackup, null, firstFeedError ?? "NoDownloadUrl", "Offline",
                    "候选无可用直链或下载器未装配，回退备份驱动"));
                offlineDirs.Add(package.ExportDirectory);
                continue;
            }

            var packageDir = Path.Combine(
                request.UpdatesRoot, "updates", Sanitize(VendorSegment(entryWithUrl)), SanitizeInfKey(package));
            var download = await _downloader.DownloadAsync(
                entryWithUrl, packageDir, effectiveOptions, primaryHwid, cancellationToken).ConfigureAwait(false);

            if (download.Succeeded && !string.IsNullOrWhiteSpace(download.CleanDirectory))
            {
                downloadedDirs.Add(download.CleanDirectory);
                items.Add(new DriverDecisionItem(
                    package.InfName, primaryHwid, package.Provider, package.DriverVersion, package.DriverDate,
                    bestNewer.Version, bestNewer.Source.ToString(), bestNewer.ReleaseDate, urlHash,
                    download.Sha256, download.SizeBytes,
                    DriverDecisionAction.UseDownloaded, null, null, "Offline",
                    "官方新版已下载并通过 SHA256 校验：加入 D09b 离线注入"));
            }
            else
            {
                offlineDirs.Add(package.ExportDirectory);
                items.Add(new DriverDecisionItem(
                    package.InfName, primaryHwid, package.Provider, package.DriverVersion, package.DriverDate,
                    bestNewer.Version, bestNewer.Source.ToString(), bestNewer.ReleaseDate, urlHash,
                    download.Sha256, download.SizeBytes,
                    DriverDecisionAction.UseBackup, null, download.ErrorCode ?? "DownloadFailed", "Offline",
                    "下载/校验失败（" + (download.ErrorCode ?? "Unknown") + "）：安全回退备份驱动。备份目录保持完整未被修改。"));
            }
        }

        var report = new DriverDecisionReport(
            DriverDecisionReport.CurrentSchemaVersion,
            DateTimeOffset.UtcNow,
            false,
            options.OfflineMode,
            options.AllowVendorDriverDownload,
            items,
            request.GpuProtection);
        return new DriverFeedPipelineResult(report, Distinct(offlineDirs), Distinct(downloadedDirs), deferredDirs);
    }

    private static string FirstHwid(DriverPackageRecord package)
        => package.HardwareIds.FirstOrDefault(id => !string.IsNullOrWhiteSpace(id)) ?? string.Empty;

    private static string[] SafeListFiles(string directory)
    {
        try
        {
            return Directory.Exists(directory)
                ? Directory.GetFiles(directory, "*", SearchOption.TopDirectoryOnly)
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string Sanitize(string value)
    {
        var chars = value.Trim().ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '-').ToArray();
        var text = new string(chars).Trim('-');
        return text.Length > 48 ? text[..48] : text.Length > 0 ? text : "vendor";
    }

    private static string SanitizeInfKey(DriverPackageRecord package)
        => Sanitize(Path.GetFileNameWithoutExtension(package.InfName) + "-" + package.DriverVersion);

    private static List<string> Distinct(IEnumerable<string> values)
        => values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private sealed class EntryComparer : IComparer<DriverFeedEntry>
    {
        public static readonly EntryComparer Instance = new();

        public int Compare(DriverFeedEntry? x, DriverFeedEntry? y)
            => DriverVersionComparer.CompareNormalized(
                new DriverVersionInfo(x?.Version, x?.ReleaseDate),
                new DriverVersionInfo(y?.Version, y?.ReleaseDate));
    }

    private static string VendorSegment(DriverFeedEntry entry)
        => string.IsNullOrWhiteSpace(entry.ProviderId) ? entry.Source.ToString().ToLowerInvariant() : entry.ProviderId.Split('-')[0];
}
