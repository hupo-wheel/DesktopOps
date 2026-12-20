namespace DesktopOps.Infrastructure.Deployment;

/// <summary>部署作业状态机协调器：在 DeploymentJobStore 之上执行合法迁移并持久化 job.json。</summary>
public sealed class DeploymentJobCoordinator
{
    private readonly DeploymentJobStore _store;
    private readonly string _rootDirectory;

    /// <summary>创建协调器。</summary>
    /// <param name="jobsDirectory">jobs 根目录。</param>
    public DeploymentJobCoordinator(string jobsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobsDirectory);
        _rootDirectory = Path.GetFullPath(jobsDirectory);
        _store = new DeploymentJobStore(_rootDirectory);
    }

    /// <summary>创建作业并推进到 Staged（Draft → Staged）。</summary>
    /// <param name="jobId">作业标识。</param>
    /// <param name="planPath">计划文件路径（可选）。</param>
    /// <returns>已持久化的 Staged 作业。</returns>
    public DeploymentJob BeginStaged(string jobId, string? planPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        var job = new DeploymentJob
        {
            JobId = jobId,
            State = DeploymentJobState.Draft,
            PlanPath = planPath,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        _store.SaveJob(job);
        var staged = job with { State = DeploymentJobState.Staged, UpdatedAtUtc = DateTimeOffset.UtcNow };
        _store.SaveJob(staged);
        return staged;
    }

    /// <summary>按状态机推进作业状态；非法迁移返回 null 并给出错误。</summary>
    /// <param name="jobId">作业标识。</param>
    /// <param name="target">目标状态。</param>
    /// <param name="error">失败说明。</param>
    /// <param name="resultPath">结果文件路径（可选；为空则保留原值）。</param>
    /// <returns>更新后的作业；失败为 null。</returns>
    public DeploymentJob? TryAdvance(
        string jobId,
        DeploymentJobState target,
        out string? error,
        string? resultPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        var job = _store.TryLoadJob(jobId, out var loadError);
        if (job is null)
        {
            error = loadError ?? "作业不存在：" + jobId;
            return null;
        }

        if (!DeploymentJobStateMachine.CanTransition(job.State, target))
        {
            error = "非法状态迁移：" + job.State + " → " + target + "（作业 " + jobId + "）。";
            return null;
        }

        var updated = job with
        {
            State = target,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            ResultPath = resultPath ?? job.ResultPath
        };
        _store.SaveJob(updated);
        error = null;
        return updated;
    }

    /// <summary>读取作业。</summary>
    /// <param name="jobId">作业标识。</param>
    /// <param name="error">失败说明。</param>
    /// <returns>作业；不存在或失败时为 null。</returns>
    public DeploymentJob? TryLoad(string jobId, out string? error) => _store.TryLoadJob(jobId, out error);

    /// <summary>查找最近更新的作业；无作业时返回 null。</summary>
    /// <param name="error">失败说明（无作业时为 null）。</param>
    /// <returns>最近更新的作业。</returns>
    public DeploymentJob? FindLatest(out string? error)
    {
        error = null;
        if (!Directory.Exists(_rootDirectory))
        {
            return null;
        }

        DeploymentJob? latest = null;
        foreach (var directory in Directory.EnumerateDirectories(_rootDirectory))
        {
            var jobId = Path.GetFileName(directory);
            var job = _store.TryLoadJob(jobId, out _);
            if (job is not null && (latest is null || job.UpdatedAtUtc > latest.UpdatedAtUtc))
            {
                latest = job;
            }
        }

        return latest;
    }
}
