namespace DesktopOps.Core.Remote;

/// <summary>远程目标主机；必须显式指定，禁止隐式本地目标。</summary>
/// <param name="Host">目标主机名或 IP。</param>
/// <param name="Port">WinRM 端口，默认 5985（HTTP）。</param>
public sealed record RemoteTarget(string Host, int Port = 5985);

/// <summary>一次远程脚本执行请求。</summary>
/// <param name="Name">脚本名称（用于审计与证据）。</param>
/// <param name="ScriptText">在目标机 PowerShell 会话中执行的脚本。</param>
/// <param name="Timeout">超时（可选，覆盖默认值）。</param>
/// <param name="MaxRetries">重试次数（可选，覆盖默认值）。</param>
public sealed record RemoteRequest(
    string Name,
    string ScriptText,
    TimeSpan? Timeout = null,
    int? MaxRetries = null);

/// <summary>远程脚本执行结果。</summary>
/// <param name="Succeeded">是否成功取得结构化结果。</param>
/// <param name="ExitCode">本地 PowerShell 包装进程退出码。</param>
/// <param name="Json">目标机返回的 JSON 文本（可能为 "null"）。</param>
/// <param name="StandardOutput">包装进程标准输出（截断后）。</param>
/// <param name="StandardError">包装进程标准错误（截断后）。</param>
/// <param name="Duration">总耗时。</param>
/// <param name="Attempts">尝试次数。</param>
/// <param name="Message">失败说明（成功时为 null）。</param>
public sealed record RemoteResult(
    bool Succeeded,
    int ExitCode,
    string? Json,
    string StandardOutput,
    string StandardError,
    TimeSpan Duration,
    int Attempts,
    string? Message = null);

/// <summary>远程执行入口；所有远程命令必须经由该接口，便于审计与 mock。</summary>
public interface IRemoteExecutor
{
    /// <summary>目标主机。</summary>
    RemoteTarget Target { get; }

    /// <summary>在目标机上执行脚本并返回结构化结果。</summary>
    /// <param name="request">执行请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行结果。</returns>
    Task<RemoteResult> RunAsync(RemoteRequest request, CancellationToken cancellationToken = default);
}
