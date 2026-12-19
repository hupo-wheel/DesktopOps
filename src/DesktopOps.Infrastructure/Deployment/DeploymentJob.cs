namespace DesktopOps.Infrastructure.Deployment;

/// <summary>部署作业状态（贯穿向导/注入/引导/清理的重装任务生命周期）。</summary>
public enum DeploymentJobState
{
    /// <summary>草稿：向导已填，计划未生成或未闭环就绪。</summary>
    Draft,

    /// <summary>载体已注入（FirPE 成品就绪）。</summary>
    CarrierReady,

    /// <summary>计划 + 介质 + unattend 已落位暂存目录。</summary>
    Staged,

    /// <summary>一次性引导已注册，等待重启进入 PE。</summary>
    BootRegistered,

    /// <summary>PE 内安装进行中（尚未回读到结果）。</summary>
    Installing,

    /// <summary>部署成功（已回写结果，待首登自清理）。</summary>
    Succeeded,

    /// <summary>部署失败（已回写结果）。</summary>
    Failed,

    /// <summary>首登自清理完成（终态）。</summary>
    Cleaned
}

/// <summary>部署作业（持久化到 jobs\{jobId}\，支撑断点续做与回读）。</summary>
public sealed record DeploymentJob
{
    /// <summary>作业标识。</summary>
    public string JobId { get; init; } = string.Empty;

    /// <summary>当前状态。</summary>
    public DeploymentJobState State { get; init; } = DeploymentJobState.Draft;

    /// <summary>更新时间（UTC）。</summary>
    public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>计划文件路径（deploy-plan.json）。</summary>
    public string? PlanPath { get; init; }

    /// <summary>结果文件路径（deploy-result.json）。</summary>
    public string? ResultPath { get; init; }
}

/// <summary>部署作业状态机：约束合法迁移，非法迁移返回 false（调用方据此拒绝或降级）。</summary>
public static class DeploymentJobStateMachine
{
    private static readonly Dictionary<DeploymentJobState, IReadOnlySet<DeploymentJobState>> Transitions =
        new()
        {
            [DeploymentJobState.Draft] = new HashSet<DeploymentJobState>
            {
                DeploymentJobState.CarrierReady,
                DeploymentJobState.Staged
            },
            [DeploymentJobState.CarrierReady] = new HashSet<DeploymentJobState>
            {
                DeploymentJobState.Staged,
                DeploymentJobState.Draft
            },
            [DeploymentJobState.Staged] = new HashSet<DeploymentJobState>
            {
                DeploymentJobState.BootRegistered,
                DeploymentJobState.CarrierReady,
                DeploymentJobState.Draft
            },
            [DeploymentJobState.BootRegistered] = new HashSet<DeploymentJobState>
            {
                DeploymentJobState.Installing,
                DeploymentJobState.Staged,
                DeploymentJobState.Draft
            },
            [DeploymentJobState.Installing] = new HashSet<DeploymentJobState>
            {
                DeploymentJobState.Succeeded,
                DeploymentJobState.Failed,
                DeploymentJobState.BootRegistered
            },
            [DeploymentJobState.Succeeded] = new HashSet<DeploymentJobState>
            {
                DeploymentJobState.Cleaned
            },
            [DeploymentJobState.Failed] = new HashSet<DeploymentJobState>
            {
                DeploymentJobState.Staged,
                DeploymentJobState.Draft
            },
            [DeploymentJobState.Cleaned] = new HashSet<DeploymentJobState>()
        };

    /// <summary>判断从 <paramref name="from"/> 迁移到 <paramref name="to"/> 是否合法。</summary>
    public static bool CanTransition(DeploymentJobState from, DeploymentJobState to)
        => Transitions.TryGetValue(from, out var targets) && targets.Contains(to);
}
