namespace DesktopOps.Infrastructure.Software;

/// <summary>镜像组选优结果状态（唯一真源，UI 与日志据此区分实测/降级/官方回退）。</summary>
public enum MirrorSelectionStatus
{
    /// <summary>已通过实测探测选出健康最优镜像。</summary>
    MeasuredBest,

    /// <summary>未执行实测探测，按选路器降级排序选出非官方候选。</summary>
    ProbelessDegraded,

    /// <summary>实测全部失败或未配置选路器，回退官方源。</summary>
    OfficialFallback
}

/// <summary>镜像组选优结果。</summary>
public sealed record MirrorGroupChoice
{
    private MirrorGroupChoice(
        string groupId,
        SourceMirrorCandidateDefinition best,
        IReadOnlyList<SourceMirrorCandidateDefinition> ranked,
        MirrorSelectionStatus status,
        string reason,
        IReadOnlySet<string> healthyCandidateIds)
    {
        GroupId = groupId;
        Best = best;
        Ranked = ranked;
        Status = status;
        Reason = reason;
        HealthyCandidateIds = healthyCandidateIds;
    }

    /// <summary>镜像组 ID。</summary>
    public string GroupId { get; }

    /// <summary>选出的最优候选。</summary>
    public SourceMirrorCandidateDefinition Best { get; }

    /// <summary>排序后的候选列表。</summary>
    public IReadOnlyList<SourceMirrorCandidateDefinition> Ranked { get; }

    /// <summary>选优状态唯一真源。</summary>
    public MirrorSelectionStatus Status { get; }

    /// <summary>选优说明。</summary>
    public string Reason { get; }

    /// <summary>探测健康的候选 ID 集合。</summary>
    public IReadOnlySet<string> HealthyCandidateIds { get; }

    /// <summary>是否回退官方源（由 <see cref="Status"/> 派生，只读兼容属性）。</summary>
    public bool FellBackToOfficial => Status == MirrorSelectionStatus.OfficialFallback;

    /// <summary>是否未实测降级排序（由 <see cref="Status"/> 派生，只读兼容属性）。</summary>
    public bool DegradedFallback => Status == MirrorSelectionStatus.ProbelessDegraded;

    /// <summary>创建“实测胜出”结果。</summary>
    public static MirrorGroupChoice MeasuredBest(
        string groupId,
        SourceMirrorCandidateDefinition best,
        IReadOnlyList<SourceMirrorCandidateDefinition> ranked,
        string reason,
        IReadOnlySet<string> healthyCandidateIds)
        => new(groupId, best, ranked, MirrorSelectionStatus.MeasuredBest, reason, healthyCandidateIds);

    /// <summary>创建“未实测降级排序”结果。</summary>
    public static MirrorGroupChoice ProbelessDegraded(
        string groupId,
        SourceMirrorCandidateDefinition best,
        IReadOnlyList<SourceMirrorCandidateDefinition> ranked,
        string reason)
        => new(
            groupId,
            best,
            ranked,
            MirrorSelectionStatus.ProbelessDegraded,
            reason,
            new HashSet<string>(StringComparer.Ordinal));

    /// <summary>创建“实测失败回退官方源”结果。</summary>
    public static MirrorGroupChoice OfficialFallback(
        string groupId,
        SourceMirrorCandidateDefinition official,
        IReadOnlyList<SourceMirrorCandidateDefinition> ranked,
        string reason,
        IReadOnlySet<string> healthyCandidateIds)
        => new(groupId, official, ranked, MirrorSelectionStatus.OfficialFallback, reason, healthyCandidateIds);
}

/// <summary>软件源镜像组选优接口（rate-mirrors 思路：实测延迟/吞吐排序）。</summary>
public interface ISourceMirrorSelector
{
    /// <summary>对指定镜像组的候选做实测选优；全部失败时回退 official 候选。</summary>
    Task<MirrorGroupChoice> SelectAsync(string groupId, CancellationToken cancellationToken = default);
}

/// <summary>软件源镜像测速选优：复用下载选路器的延迟/吞吐加权评分，全部不健康时回退官方源。</summary>
public sealed class SourceMirrorSelector : ISourceMirrorSelector
{
    private readonly Dictionary<string, SourceMirrorGroupDefinition> _groups;
    private readonly IDownloadRouteSelector _routeSelector;
    private readonly RoutePolicySection _policy;

    /// <summary>创建选优器。</summary>
    public SourceMirrorSelector(RoutePolicySection? policy, IDownloadRouteSelector routeSelector)
    {
        _routeSelector = routeSelector ?? throw new ArgumentNullException(nameof(routeSelector));
        _policy = policy ?? new RoutePolicySection();
        _groups = new Dictionary<string, SourceMirrorGroupDefinition>(StringComparer.Ordinal);
        foreach (var group in _policy.SourceMirrorGroups)
        {
            if (string.IsNullOrWhiteSpace(group.Id))
            {
                continue;
            }

            if (!_groups.TryAdd(group.Id!, group))
            {
                throw new SoftwareCatalogException("sourceMirrorGroups.id 重复：" + group.Id);
            }

            var candidateIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var candidate in group.Candidates)
            {
                if (!candidateIds.Add(candidate.Id ?? string.Empty))
                {
                    throw new SoftwareCatalogException("sourceMirrorGroups.candidates.id 重复：" + group.Id + "/" + candidate.Id);
                }

                ValidateCandidateUrls(candidate, group.Id!);
            }
        }
    }

    /// <summary>取镜像组的官方兜底候选（无选路器时的降级路径）。</summary>
    public static SourceMirrorCandidateDefinition GetOfficialCandidate(SourceMirrorGroupDefinition group)
        => group.Candidates.FirstOrDefault(candidate => candidate.Official == true)
            ?? throw new InvalidOperationException("镜像组缺少 official 兜底候选：" + group.Id);

    /// <inheritdoc />
    public async Task<MirrorGroupChoice> SelectAsync(string groupId, CancellationToken cancellationToken = default)
    {
        if (!_groups.TryGetValue(groupId ?? string.Empty, out var group) || group.Candidates.Count == 0)
        {
            throw new InvalidOperationException("未找到软件源镜像组：" + groupId);
        }

        var official = GetOfficialCandidate(group);
        var byId = group.Candidates.ToDictionary(candidate => candidate.Id!, candidate => candidate, StringComparer.Ordinal);
        // 探测地址优先级：probeUrl（如 PyPI /simple/uv/）> zipUrl（无 git 时的实际安装产物）> url。
        // 代理对 git 智能 HTTP 的 HEAD 请求常返回 405/跨域跳转，直接测实际下载产物才反映真实可用性。
        var candidates = group.Candidates
            .Select(candidate => new DownloadCandidate(
                candidate.Id!,
                new Uri(
                    !string.IsNullOrWhiteSpace(candidate.ProbeUrl)
                        ? candidate.ProbeUrl!
                        : string.IsNullOrWhiteSpace(candidate.ZipUrl) ? candidate.Url! : candidate.ZipUrl!,
                    UriKind.Absolute),
                IsMirror: candidate.Official != true))
            .ToList();
        var choice = await _routeSelector.SelectAsync(candidates, _policy, cancellationToken).ConfigureAwait(false);
        var ranked = choice.RankedCandidates
            .Where(candidate => byId.ContainsKey(candidate.Id))
            .Select(candidate => byId[candidate.Id])
            .ToList();
        if (ranked.Count == 0)
        {
            ranked = [.. group.Candidates];
        }

        if (choice.Probes.Count == 0)
        {
            // 无探测结果（降级选路）：信任选路器排序，仅把非官方候选排在前面。
            var orderedFallback = ranked.Where(candidate => candidate.Official != true)
                .Concat(ranked.Where(candidate => candidate.Official == true))
                .ToList();
            return MirrorGroupChoice.ProbelessDegraded(
                groupId!,
                orderedFallback[0],
                orderedFallback,
                choice.Reason + "（未执行实测探测，降级排序）");
        }

        var healthyIds = choice.Probes
            .Where(probe => probe.Healthy)
            .Select(probe => probe.Id)
            .ToHashSet(StringComparer.Ordinal);
        var healthyNonOfficial = ranked
            .Where(candidate => candidate.Official != true && healthyIds.Contains(candidate.Id!))
            .ToList();
        if (healthyNonOfficial.Count == 0)
        {
            var fallbackRanked = new List<SourceMirrorCandidateDefinition> { official };
            fallbackRanked.AddRange(ranked.Where(candidate => !ReferenceEquals(candidate, official)));
            return MirrorGroupChoice.OfficialFallback(
                groupId!,
                official,
                fallbackRanked,
                "全部镜像探测失败，回退官方源。",
                healthyIds);
        }

        // CN 优先：只要存在健康的非官方镜像，official 不参与 Best 选取并排在非官方之后。
        var best = healthyNonOfficial[0];
        var ordered = new List<SourceMirrorCandidateDefinition> { best };
        ordered.AddRange(ranked.Where(candidate => !ReferenceEquals(candidate, best) && candidate.Official != true));
        ordered.AddRange(ranked.Where(candidate => candidate.Official == true));
        return MirrorGroupChoice.MeasuredBest(groupId!, best, ordered, choice.Reason, healthyIds);
    }

    private static void ValidateCandidateUrls(SourceMirrorCandidateDefinition candidate, string groupId)
    {
        if (!IsHttps(candidate.Url)
            || (!string.IsNullOrWhiteSpace(candidate.ZipUrl) && !IsHttps(candidate.ZipUrl))
            || (!string.IsNullOrWhiteSpace(candidate.ProbeUrl) && !IsHttps(candidate.ProbeUrl)))
        {
            throw new SoftwareCatalogException($"sourceMirrorGroups 候选 url/zipUrl/probeUrl 必须为 HTTPS 绝对地址：{groupId}/{candidate.Id}");
        }
    }

    private static bool IsHttps(string? value)
        => Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && string.IsNullOrEmpty(uri.UserInfo);
}
