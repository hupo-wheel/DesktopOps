namespace DesktopOps.Infrastructure.Dism;

/// <summary>DISM 调用选项。</summary>
public sealed class DismOptions
{
    /// <summary>DISM 可执行文件路径或名称，默认使用 PATH 中的 dism.exe。</summary>
    public string ExecutablePath { get; init; } = "dism.exe";

    /// <summary>单次 DISM 调用超时，默认 30 分钟。</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(30);
}

/// <summary>DISM 变更操作的执行策略。</summary>
/// <param name="DryRun">是否只生成命令和计划，不执行变更；默认 true。</param>
/// <param name="AllowMutatingOperations">是否允许真正执行变更；默认 false。</param>
/// <remarks>变更操作只有在 <paramref name="DryRun"/> 为 false 且 <paramref name="AllowMutatingOperations"/> 为 true 时才会执行。</remarks>
public sealed record DismExecutionOptions(
    bool DryRun = true,
    bool AllowMutatingOperations = false);
