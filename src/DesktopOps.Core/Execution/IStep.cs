namespace DesktopOps.Core.Execution;

/// <summary>可被编排器顺序执行的步骤。</summary>
public interface IStep
{
    /// <summary>步骤唯一标识。</summary>
    string Id { get; }

    /// <summary>面向操作员的步骤名称。</summary>
    string DisplayName { get; }

    /// <summary>步骤说明（可选）。</summary>
    string? Description { get; }

    /// <summary>执行步骤。</summary>
    /// <param name="context">运行上下文。</param>
    /// <param name="progress">步骤进度上报入口（可选）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>步骤结果。</returns>
    Task<StepResult> ExecuteAsync(
        StepContext context,
        IProgress<StepProgress>? progress,
        CancellationToken cancellationToken);
}
