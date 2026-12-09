namespace DesktopOps.Infrastructure.Processes;

/// <summary>外部进程执行结果。</summary>
/// <param name="ExitCode">退出码。</param>
/// <param name="StandardOutput">标准输出。</param>
/// <param name="StandardError">标准错误。</param>
/// <param name="Duration">执行耗时。</param>
/// <param name="TimedOut">是否因超时被终止。</param>
public sealed record ProcessResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    TimeSpan Duration,
    bool TimedOut = false)
{
    /// <summary>是否成功完成（退出码为 0 且未超时）。</summary>
    public bool Succeeded => ExitCode == 0 && !TimedOut;
}
