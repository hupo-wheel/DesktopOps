using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DesktopOps.Core.Images;

/// <summary>参与选路的单个候选镜像源。</summary>
/// <param name="Id">稳定标识（协议与地址哈希，用于断点与历史指标）。</param>
/// <param name="Kind">源类型。</param>
/// <param name="Location">原始地址/链接。</param>
/// <param name="FileName">已知文件名（可选）。</param>
/// <param name="SizeBytes">已知文件大小（可选）。</param>
/// <param name="ProtocolHash">协议哈希（ED2K 文件哈希或 BT infoHash，可选）。</param>
/// <param name="InputOrder">用户输入的原始顺序。</param>
public sealed record ImageSourceCandidate(
    string Id,
    ImageSourceKind Kind,
    string Location,
    string? FileName,
    long? SizeBytes,
    string? ProtocolHash,
    int InputOrder);

/// <summary>一次多源获取请求：同一镜像的候选源集合。</summary>
/// <param name="Candidates">候选源。</param>
/// <param name="ExpectedSha256">期望 SHA256（可选）。</param>
public sealed record ImageSourceBatch(
    IReadOnlyList<ImageSourceCandidate> Candidates,
    string? ExpectedSha256 = null);

/// <summary>多源链接解析结果。</summary>
/// <param name="Candidates">候选源（错误为空时有效）。</param>
/// <param name="Errors">错误说明。</param>
public sealed record ImageSourceBatchParseResult(
    IReadOnlyList<ImageSourceCandidate> Candidates,
    IReadOnlyList<string> Errors)
{
    /// <summary>是否解析成功。</summary>
    public bool Succeeded => Errors.Count == 0 && Candidates.Count > 0;
}

/// <summary>多行镜像链接解析与镜像身份合并。</summary>
public static class ImageSourceBatchParser
{
    /// <summary>解析一个或多个换行分隔的源地址。</summary>
    /// <param name="text">多行文本。</param>
    /// <param name="fallbackKind">未识别出协议时使用的源类型。</param>
    /// <param name="expectedSha256">期望 SHA256（可选）。</param>
    /// <returns>解析结果。</returns>
    public static ImageSourceBatchParseResult Parse(
        string? text,
        ImageSourceKind fallbackKind,
        string? expectedSha256 = null)
    {
        var errors = new List<string>();
        var normalizedSha = string.Empty;
        if (ImageHash.TryNormalize(expectedSha256, out var sha))
        {
            normalizedSha = sha;
        }
        else
        {
            errors.Add("期望 SHA256 必须是 64 位十六进制字符串。");
        }

        var lines = (text ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToList();
        if (lines.Count == 0)
        {
            errors.Add("源地址不能为空。");
            return new ImageSourceBatchParseResult([], errors);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new List<ImageSourceCandidate>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var kind = ResolveKind(line, fallbackKind);
            var descriptor = new ImageSourceDescriptor(kind, line, normalizedSha);
            var lineErrors = ImageSourceValidator.Validate(descriptor);
            if (lineErrors.Count > 0)
            {
                errors.Add($"第 {i + 1} 行：{string.Join(" ", lineErrors)}");
                continue;
            }

            var id = ComputeCandidateId(kind, line);
            if (!seen.Add(id))
            {
                continue;
            }

            var (fileName, sizeBytes, protocolHash) = ExtractMetadata(kind, line);
            candidates.Add(new ImageSourceCandidate(
                id,
                kind,
                line,
                fileName,
                sizeBytes,
                protocolHash,
                candidates.Count));
        }

        if (errors.Count == 0)
        {
            ValidateIdentity(candidates, errors);
        }

        return new ImageSourceBatchParseResult(candidates, errors);
    }

    /// <summary>文本中是否包含可自动识别的 P2P 链接（单行或多行）。</summary>
    /// <param name="text">输入文本。</param>
    /// <returns>包含返回 true。</returns>
    public static bool ContainsP2PLink(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n')
            .Any(line => P2PLinkParser.DetectKind(line.Trim()) is not null);
    }

    private static ImageSourceKind ResolveKind(string line, ImageSourceKind fallbackKind)
    {
        var detected = P2PLinkParser.DetectKind(line);
        if (detected is not null)
        {
            return detected.Value;
        }

        if (line.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return ImageSourceKind.Http;
        }

        if (line.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return ImageSourceKind.SmbShare;
        }

        return fallbackKind;
    }

    private static (string? FileName, long? SizeBytes, string? ProtocolHash) ExtractMetadata(
        ImageSourceKind kind,
        string line)
    {
        switch (kind)
        {
            case ImageSourceKind.Ed2k when P2PLinkParser.TryParseEd2k(line, out var ed2k) && ed2k is not null:
                return (ed2k.FileName, ed2k.SizeBytes, ed2k.FileHashHex);
            case ImageSourceKind.BitTorrent when P2PLinkParser.TryParseMagnet(line, out var magnet) && magnet is not null:
                return (magnet.DisplayName, magnet.SizeBytes, magnet.InfoHashHex);
            case ImageSourceKind.BitTorrent:
                var torrentSource = P2PLinkParser.GetTorrentFileSource(line);
                return (GetFileName(torrentSource), null, null);
            case ImageSourceKind.Http:
                return (GetFileName(line), null, null);
            case ImageSourceKind.LocalFile:
            case ImageSourceKind.SmbShare:
                return (Path.GetFileName(line.TrimEnd('\\', '/')), null, null);
            default:
                return (null, null, null);
        }
    }

    private static string? GetFileName(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return null;
        }

        if (Uri.TryCreate(source, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
        }

        return Path.GetFileName(source);
    }

    private static void ValidateIdentity(IReadOnlyList<ImageSourceCandidate> candidates, List<string> errors)
    {
        var sizes = candidates
            .Where(candidate => candidate.SizeBytes is > 0)
            .Select(candidate => candidate.SizeBytes!.Value)
            .Distinct()
            .ToList();
        if (sizes.Count > 1)
        {
            errors.Add("候选源指向的文件大小不一致，请确认它们属于同一个镜像。");
            return;
        }

        var names = candidates
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate.FileName))
            .Select(candidate => candidate.FileName!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (names.Count <= 1)
        {
            return;
        }

        // BT 磁力链接的显示名可能与文件名不同，但文件大小已知且一致时允许共存。
        var hasKnownSize = sizes.Count == 1;
        var nonBtNames = candidates
            .Where(candidate => candidate.Kind != ImageSourceKind.BitTorrent)
            .Select(candidate => candidate.FileName?.Trim())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (!hasKnownSize || nonBtNames.Count > 1)
        {
            errors.Add("候选源指向的文件名不一致，请确认它们属于同一个镜像。");
        }
    }

    private static string ComputeCandidateId(ImageSourceKind kind, string location)
    {
        var key = kind.ToString() + ":" + location.Trim();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

/// <summary>协议探测结果。</summary>
/// <param name="Reachable">是否可达。</param>
/// <param name="SourceCount">可用源数量；-1 表示该协议无需或无法计数。</param>
/// <param name="LatencyMs">探测延迟（毫秒）。</param>
/// <param name="Detail">简短诊断说明。</param>
public sealed record SourceRouteProbe(
    bool Reachable,
    int SourceCount,
    long LatencyMs,
    string? Detail = null)
{
    /// <summary>未探测或未知状态。</summary>
    public static SourceRouteProbe Unknown { get; } = new(true, -1, 0, "未探测");
}

/// <summary>单个候选源的历史选路指标。</summary>
/// <param name="CandidateId">候选源标识。</param>
/// <param name="Kind">源类型。</param>
/// <param name="ThroughputBytesPerSecond">历史平均吞吐（字节/秒）。</param>
/// <param name="SuccessCount">成功次数。</param>
/// <param name="FailureCount">失败次数。</param>
/// <param name="LastFailureUtc">最近失败时间。</param>
/// <param name="CooldownUntilUtc">冷却截止时间。</param>
/// <param name="UpdatedUtc">最近更新时间。</param>
public sealed record SourceRouteMetrics(
    string CandidateId,
    ImageSourceKind Kind,
    double ThroughputBytesPerSecond,
    int SuccessCount,
    int FailureCount,
    DateTimeOffset? LastFailureUtc,
    DateTimeOffset? CooldownUntilUtc,
    DateTimeOffset UpdatedUtc);

/// <summary>镜像源选路策略（由 manifests/sources/routing.yaml 加载）。</summary>
/// <param name="ProtocolPriority">各协议本地优先级（越大越优先）。</param>
/// <param name="ProbeTimeout">单个候选源探测超时。</param>
/// <param name="NoProgressSwitchTimeout">多候选源时单个候选无进度切换超时。</param>
/// <param name="Cooldown">候选失败后的冷却时长。</param>
public sealed record SourceRoutingPolicy(
    IReadOnlyDictionary<ImageSourceKind, int> ProtocolPriority,
    TimeSpan ProbeTimeout,
    TimeSpan NoProgressSwitchTimeout,
    TimeSpan Cooldown)
{
    /// <summary>默认策略（清单缺失时兜底）。</summary>
    public static SourceRoutingPolicy Default { get; } = new(
        new Dictionary<ImageSourceKind, int>
        {
            [ImageSourceKind.LocalFile] = 100,
            [ImageSourceKind.SmbShare] = 95,
            [ImageSourceKind.Http] = 80,
            [ImageSourceKind.BitTorrent] = 60,
            [ImageSourceKind.Ed2k] = 50
        },
        TimeSpan.FromSeconds(8),
        TimeSpan.FromSeconds(45),
        TimeSpan.FromMinutes(10));
}

/// <summary>排序后的候选源。</summary>
/// <param name="Candidate">候选源。</param>
/// <param name="Probe">探测结果。</param>
/// <param name="Priority">协议优先级。</param>
/// <param name="Reason">排序理由。</param>
public sealed record RankedImageSource(
    ImageSourceCandidate Candidate,
    SourceRouteProbe Probe,
    int Priority,
    string Reason);

/// <summary>按"可用性 → 本地偏好 → 源数/延迟 → 历史吞吐 → 输入顺序"对候选源排序。</summary>
public static class SourceRouter
{
    /// <summary>对候选源排序。</summary>
    /// <param name="candidates">候选源。</param>
    /// <param name="probes">探测结果（按候选 Id）。</param>
    /// <param name="history">历史指标（按候选 Id）。</param>
    /// <param name="policy">选路策略。</param>
    /// <param name="now">当前时间（用于冷却判断）。</param>
    /// <returns>排序后的候选源。</returns>
    public static IReadOnlyList<RankedImageSource> Rank(
        IReadOnlyList<ImageSourceCandidate> candidates,
        IReadOnlyDictionary<string, SourceRouteProbe> probes,
        IReadOnlyDictionary<string, SourceRouteMetrics> history,
        SourceRoutingPolicy policy,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(probes);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(policy);

        var scored = candidates.Select(candidate =>
        {
            var probe = probes.TryGetValue(candidate.Id, out var found)
                ? found
                : SourceRouteProbe.Unknown;
            history.TryGetValue(candidate.Id, out var metrics);
            var priority = policy.ProtocolPriority.TryGetValue(candidate.Kind, out var configured)
                ? configured
                : 0;
            var tier = ComputeTier(candidate, probe);
            var cooling = metrics?.CooldownUntilUtc is { } until && until > now;
            var throughput = metrics?.ThroughputBytesPerSecond ?? 0;
            var reason = BuildReason(candidate.Kind, probe, priority, cooling, throughput);
            return (Candidate: candidate, Probe: probe, Priority: priority, Tier: tier, Cooling: cooling, Throughput: throughput, Reason: reason);
        }).ToList();

        return scored
            .OrderByDescending(item => item.Tier)
            .ThenBy(item => item.Cooling)
            .ThenByDescending(item => item.Priority)
            .ThenByDescending(item => item.Probe.SourceCount)
            .ThenBy(item => item.Probe.LatencyMs)
            .ThenByDescending(item => item.Throughput)
            .ThenBy(item => item.Candidate.InputOrder)
            .Select(item => new RankedImageSource(item.Candidate, item.Probe, item.Priority, item.Reason))
            .ToList();
    }

    private static int ComputeTier(ImageSourceCandidate candidate, SourceRouteProbe probe)
    {
        if (!probe.Reachable)
        {
            return 0;
        }

        if (candidate.Kind is ImageSourceKind.LocalFile or ImageSourceKind.SmbShare)
        {
            return 5;
        }

        if (candidate.Kind == ImageSourceKind.Http)
        {
            return 4;
        }

        if (probe.SourceCount > 0)
        {
            return 4;
        }

        if (probe.SourceCount < 0)
        {
            return 3;
        }

        return 2;
    }

    private static string BuildReason(
        ImageSourceKind kind,
        SourceRouteProbe probe,
        int priority,
        bool cooling,
        double throughput)
    {
        var sourceText = probe.SourceCount switch
        {
            > 0 => "发现 " + probe.SourceCount.ToString(CultureInfo.InvariantCulture) + " 个源",
            < 0 => "可用",
            _ => "暂未发现源"
        };
        var coolingText = cooling ? "，冷却中" : string.Empty;
        var throughputText = throughput > 0
            ? "，历史 " + FormatRate(throughput)
            : string.Empty;
        return $"{kind}（优先级 {priority}，{sourceText}，延迟 {probe.LatencyMs} ms{coolingText}{throughputText}）";
    }

    private static string FormatRate(double bytesPerSecond)
    {
        return bytesPerSecond >= 1024 * 1024
            ? string.Format(CultureInfo.InvariantCulture, "{0:F1} MB/s", bytesPerSecond / (1024d * 1024d))
            : string.Format(CultureInfo.InvariantCulture, "{0:F0} KB/s", bytesPerSecond / 1024d);
    }
}

/// <summary>多源选路获取入口。</summary>
public interface IRoutedImageAcquisitionService
{
    /// <summary>按选路结果依次尝试候选源，成功后返回缓存镜像。</summary>
    /// <param name="batch">同一镜像的候选源集合。</param>
    /// <param name="progress">进度接收器（可选）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>缓存镜像。</returns>
    Task<CachedImage> AcquireAsync(
        ImageSourceBatch batch,
        IProgress<ImageTransferProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
