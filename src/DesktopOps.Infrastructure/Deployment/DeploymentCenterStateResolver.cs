namespace DesktopOps.Infrastructure.Deployment;

/// <summary>执行中心四态（新手视角：准备 → 设引导 → 重启 → 结果）。</summary>
public enum DeploymentCenterState
{
    /// <summary>① 未准备。</summary>
    Draft,

    /// <summary>② 已就绪未注册（计划与介质已在暂存目录）。</summary>
    Prepared,

    /// <summary>③ 已注册待重启（一次性开机启动项已写入）。</summary>
    BootRegistered,

    /// <summary>④ 有结果·成功。</summary>
    Completed,

    /// <summary>④ 有结果·失败。</summary>
    Failed
}

/// <summary>执行中心状态解析输入（来自作业状态机、引导状态与结果回读）。</summary>
/// <param name="LatestJob">最近的部署作业（可为 null）。</param>
/// <param name="BootPending">本机是否存在待执行的一次性 PE 启动项。</param>
/// <param name="StagedResultExists">暂存目录是否存在 deploy-result.json。</param>
/// <param name="StagedResultSucceeded">暂存目录结果是否成功（不存在时为 false）。</param>
public sealed record DeploymentCenterFacts(
    DeploymentJob? LatestJob,
    bool BootPending,
    bool StagedResultExists,
    bool StagedResultSucceeded);

/// <summary>执行中心四态解析器（纯函数，供单测）。</summary>
public static class DeploymentCenterStateResolver
{
    /// <summary>按作业状态与结果回读解析四态。</summary>
    /// <param name="facts">输入。</param>
    /// <returns>四态之一。</returns>
    public static DeploymentCenterState Resolve(DeploymentCenterFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var state = facts.LatestJob?.State;
        if (state is DeploymentJobState.Succeeded or DeploymentJobState.Cleaned)
        {
            return DeploymentCenterState.Completed;
        }

        if (state == DeploymentJobState.Failed)
        {
            return DeploymentCenterState.Failed;
        }

        if (facts.StagedResultExists)
        {
            return facts.StagedResultSucceeded
                ? DeploymentCenterState.Completed
                : DeploymentCenterState.Failed;
        }

        if (state is DeploymentJobState.BootRegistered or DeploymentJobState.Installing || facts.BootPending)
        {
            return DeploymentCenterState.BootRegistered;
        }

        if (state is DeploymentJobState.Staged or DeploymentJobState.CarrierReady)
        {
            return DeploymentCenterState.Prepared;
        }

        return DeploymentCenterState.Draft;
    }
}
