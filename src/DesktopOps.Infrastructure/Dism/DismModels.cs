namespace DesktopOps.Infrastructure.Dism;

/// <summary>WIM 中的单个镜像信息。</summary>
/// <param name="Index">镜像索引。</param>
/// <param name="Name">镜像名称。</param>
/// <param name="Description">描述（可选）。</param>
/// <param name="SizeBytes">展开大小（字节，可选）。</param>
/// <param name="Architecture">体系结构（可选）。</param>
/// <param name="Version">版本（可选）。</param>
/// <param name="Edition">版本类别（可选）。</param>
/// <param name="IsBootable">是否可启动（可选）。</param>
/// <param name="Languages">语言列表。</param>
public sealed record WimImageInfo(
    int Index,
    string Name,
    string? Description = null,
    long? SizeBytes = null,
    string? Architecture = null,
    string? Version = null,
    string? Edition = null,
    bool? IsBootable = null,
    IReadOnlyList<string>? Languages = null);

/// <summary>WIM 文件信息。</summary>
/// <param name="WimPath">WIM 文件绝对路径。</param>
/// <param name="Images">镜像列表。</param>
public sealed record WimInfo(string WimPath, IReadOnlyList<WimImageInfo> Images);

/// <summary>DISM 变更操作结果。</summary>
/// <param name="Operation">操作名称。</param>
/// <param name="CommandLine">用于审计的命令行文本。</param>
/// <param name="Executed">是否实际执行。</param>
/// <param name="Succeeded">操作或 dry-run 计划是否成功。</param>
/// <param name="Blocked">是否因未授权变更而被阻断。</param>
/// <param name="DryRun">是否为 dry-run。</param>
/// <param name="ExitCode">进程退出码（未执行时为 null）。</param>
/// <param name="StandardOutput">标准输出。</param>
/// <param name="StandardError">标准错误。</param>
/// <param name="Message">结果说明。</param>
/// <param name="Duration">进程耗时（未执行时为 null）。</param>
public sealed record DismOperationResult(
    string Operation,
    string CommandLine,
    bool Executed,
    bool Succeeded,
    bool Blocked,
    bool DryRun,
    int? ExitCode,
    string StandardOutput,
    string StandardError,
    string Message,
    TimeSpan? Duration = null);

/// <summary>DISM 调用或输出解析失败。</summary>
public sealed class DismException : Exception
{
    /// <summary>创建 DISM 异常。</summary>
    /// <param name="message">异常说明。</param>
    /// <param name="exitCode">DISM 退出码（可选）。</param>
    /// <param name="standardOutput">标准输出（可选）。</param>
    /// <param name="standardError">标准错误（可选）。</param>
    /// <param name="innerException">内部异常（可选）。</param>
    public DismException(
        string message,
        int? exitCode = null,
        string? standardOutput = null,
        string? standardError = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ExitCode = exitCode;
        StandardOutput = standardOutput;
        StandardError = standardError;
    }

    /// <summary>DISM 退出码（可选）。</summary>
    public int? ExitCode { get; }

    /// <summary>DISM 标准输出（可选）。</summary>
    public string? StandardOutput { get; }

    /// <summary>DISM 标准错误（可选）。</summary>
    public string? StandardError { get; }
}
