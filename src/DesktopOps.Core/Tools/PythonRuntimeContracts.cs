namespace DesktopOps.Core.Tools;

/// <summary>内置 Python 运行时状态。</summary>
/// <param name="Available">运行时是否可用。</param>
/// <param name="Version">解释器版本（可用时）。</param>
/// <param name="ExecutablePath">python.exe 路径（可用时）。</param>
/// <param name="Message">状态说明。</param>
public sealed record PythonRuntimeStatus(
    bool Available,
    string Version,
    string ExecutablePath,
    string Message);

/// <summary>一次 Python 执行请求；<see cref="ScriptPath"/> 与 <see cref="Code"/> 二选一。</summary>
public sealed record PythonExecutionRequest
{
    /// <summary>要执行的脚本路径。</summary>
    public string? ScriptPath { get; init; }

    /// <summary>要执行的内联代码（-c）。</summary>
    public string? Code { get; init; }

    /// <summary>传给脚本或代码的参数。</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>工作目录（默认脚本所在目录；内联代码默认运行时目录）。</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>超时时间。</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);
}

/// <summary>Python 执行结果。</summary>
/// <param name="Succeeded">是否成功（退出码 0 且未超时）。</param>
/// <param name="ExitCode">进程退出码。</param>
/// <param name="StandardOutput">标准输出。</param>
/// <param name="StandardError">标准错误。</param>
/// <param name="Duration">执行耗时。</param>
/// <param name="Message">结果说明。</param>
/// <param name="TimedOut">是否因超时被终止。</param>
public sealed record PythonExecutionResult(
    bool Succeeded,
    int ExitCode,
    string StandardOutput,
    string StandardError,
    TimeSpan Duration,
    string Message,
    bool TimedOut = false);

/// <summary>内置 Python 运行时接口：按需解压随程序分发的解释器，并通过 IProcessRunner 隔离执行。</summary>
public interface IPythonRuntime
{
    /// <summary>确保运行时已就绪并探测解释器版本。</summary>
    Task<PythonRuntimeStatus> GetStatusAsync(CancellationToken cancellationToken = default);

    /// <summary>执行脚本或内联代码。</summary>
    Task<PythonExecutionResult> ExecuteAsync(
        PythonExecutionRequest request,
        CancellationToken cancellationToken = default);
}
