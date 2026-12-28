namespace DesktopOps.Infrastructure.Software;

/// <summary>镜像组选优结果。</summary>
public sealed record MirrorGroupChoice(
    string GroupId,
    SourceMirrorCandidateDefinition Best,
    IReadOnlyList<SourceMirrorCandidateDefinition> Ranked,
    bool FellBackToOfficial,
    string Reason);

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
            if (!string.IsNullOrWhiteSpace(group.Id))
            {
                _groups[group.Id!] = group;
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
        // 带 zipUrl 的候选（gh-proxy 等代理或官方 zip）按实际安装产物 zip 探测健康度：
        // 代理对 git 智能 HTTP 的 HEAD 请求常返回 405/跨域跳转，直接测 zip 才反映真实可用性。
        var candidates = group.Candidates
            .Select(candidate => new DownloadCandidate(
                candidate.Id!,
                new Uri(string.IsNullOrWhiteSpace(candidate.ZipUrl) ? candidate.Url! : candidate.ZipUrl!, UriKind.Absolute),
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

        var anyHealthy = choice.Probes.Count == 0 || choice.Probes.Any(probe => probe.Healthy);
        if (!anyHealthy)
        {
            return new MirrorGroupChoice(groupId!, official, ranked, FellBackToOfficial: true, "全部镜像探测失败，回退官方源。");
        }

        return new MirrorGroupChoice(groupId!, ranked[0], ranked, FellBackToOfficial: false, choice.Reason);
    }
}
