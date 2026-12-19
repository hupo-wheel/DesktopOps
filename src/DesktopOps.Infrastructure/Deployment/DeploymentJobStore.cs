using System.Text;
using System.Text.Json;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>部署作业持久化：jobs\{jobId}\ 下写 job.json 与 deploy-plan.json，支撑断点续做与回读。</summary>
public sealed class DeploymentJobStore
{
    /// <summary>作业状态文件名。</summary>
    public const string JobFileName = "job.json";

    private readonly string _rootDirectory;

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>创建作业存储。</summary>
    /// <param name="rootDirectory">jobs 根目录（测试可注入临时目录）。</param>
    public DeploymentJobStore(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        _rootDirectory = Path.GetFullPath(rootDirectory);
    }

    /// <summary>作业目录。</summary>
    public string GetJobDirectory(string jobId) => Path.Combine(_rootDirectory, jobId);

    /// <summary>job.json 路径。</summary>
    public string GetJobPath(string jobId) => Path.Combine(GetJobDirectory(jobId), JobFileName);

    /// <summary>deploy-plan.json 路径。</summary>
    public string GetPlanPath(string jobId) => Path.Combine(GetJobDirectory(jobId), DeploymentPlanStore.PlanFileName);

    /// <summary>保存作业状态。</summary>
    /// <param name="job">作业。</param>
    /// <returns>job.json 完整路径。</returns>
    public string SaveJob(DeploymentJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentException.ThrowIfNullOrWhiteSpace(job.JobId);
        var directory = GetJobDirectory(job.JobId);
        Directory.CreateDirectory(directory);
        var path = GetJobPath(job.JobId);
        File.WriteAllText(path, JsonSerializer.Serialize(job, DeploymentPlanStore.JsonOptions), Utf8NoBom);
        return path;
    }

    /// <summary>读取作业状态。</summary>
    /// <param name="jobId">作业标识。</param>
    /// <param name="error">失败说明。</param>
    /// <returns>作业；不存在或失败时为 null。</returns>
    public DeploymentJob? TryLoadJob(string jobId, out string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        var path = GetJobPath(jobId);
        if (!File.Exists(path))
        {
            error = "作业不存在：" + jobId;
            return null;
        }

        try
        {
            var job = JsonSerializer.Deserialize<DeploymentJob>(File.ReadAllText(path), DeploymentPlanStore.JsonOptions);
            if (job is null)
            {
                error = "作业文件内容为空：" + path;
                return null;
            }

            error = null;
            return job;
        }
        catch (JsonException exception)
        {
            error = "作业 JSON 解析失败：" + exception.Message;
            return null;
        }
        catch (IOException exception)
        {
            error = "作业文件读取失败：" + exception.Message;
            return null;
        }
        catch (UnauthorizedAccessException exception)
        {
            error = "作业文件读取被拒绝：" + exception.Message;
            return null;
        }
    }

    /// <summary>把计划写入作业目录下的 deploy-plan.json。</summary>
    /// <param name="jobId">作业标识。</param>
    /// <param name="plan">计划。</param>
    /// <returns>计划文件完整路径。</returns>
    public string SavePlan(string jobId, DeploymentPlan plan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentNullException.ThrowIfNull(plan);
        return DeploymentPlanStore.Save(plan, GetJobDirectory(jobId));
    }

    /// <summary>读取作业目录下的计划。</summary>
    /// <param name="jobId">作业标识。</param>
    /// <param name="error">失败说明。</param>
    /// <returns>计划；不存在或失败时为 null。</returns>
    public DeploymentPlan? TryLoadPlan(string jobId, out string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        var path = GetPlanPath(jobId);
        if (!File.Exists(path))
        {
            error = "计划不存在：" + path;
            return null;
        }

        return DeploymentPlanStore.TryLoad(path, out error);
    }
}
