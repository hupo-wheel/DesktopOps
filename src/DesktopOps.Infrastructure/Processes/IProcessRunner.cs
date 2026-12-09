namespace DesktopOps.Infrastructure.Processes;

/// <summary>外部进程调用入口；所有外部进程必须经由该接口执行。</summary>
public interface IProcessRunner
{
    /// <summary>异步运行外部进程。</summary>
    /// <param name="request">进程请求。</param>
    /// <param name="cancellationToken">取消令牌；取消时终止进程树。</param>
    /// <returns>进程执行结果；超时返回 <see cref="ProcessResult.TimedOut"/> 为 true 的结果。</returns>
    Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default);
}
