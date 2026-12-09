namespace DesktopOps.Core.Execution;

/// <summary>按顺序执行步骤并维护运行状态的编排器。</summary>
public interface IExecutionOrchestrator
{
    /// <summary>执行一次运行。</summary>
    /// <param name="request">执行请求。</param>
    /// <param name="progress">运行进度上报入口（可选）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>运行结果。</returns>
    Task<RunResult> RunAsync(
        ExecutionRequest request,
        IProgress<RunProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
