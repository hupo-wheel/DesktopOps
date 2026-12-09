namespace DesktopOps.Core.Execution;

/// <summary>步骤执行状态。</summary>
public enum StepStatus
{
    /// <summary>成功。</summary>
    Succeeded,

    /// <summary>失败。</summary>
    Failed,

    /// <summary>按条件跳过。</summary>
    Skipped,

    /// <summary>已取消。</summary>
    Cancelled
}

/// <summary>步骤执行结果。</summary>
/// <param name="StepId">产生结果的步骤标识。</param>
/// <param name="Status">执行状态。</param>
/// <param name="Message">结果说明。</param>
/// <param name="Exception">失败异常（可选）。</param>
/// <param name="Data">步骤产出的结构化数据（可选）。</param>
public sealed record StepResult(
    string StepId,
    StepStatus Status,
    string Message,
    Exception? Exception = null,
    IReadOnlyDictionary<string, object?>? Data = null)
{
    /// <summary>是否成功。</summary>
    public bool IsSuccess => Status == StepStatus.Succeeded;

    /// <summary>创建成功结果。</summary>
    /// <param name="stepId">步骤标识。</param>
    /// <param name="message">结果说明。</param>
    /// <param name="data">结构化数据（可选）。</param>
    /// <returns>成功结果。</returns>
    public static StepResult Success(
        string stepId,
        string message = "",
        IReadOnlyDictionary<string, object?>? data = null)
        => new(stepId, StepStatus.Succeeded, message, null, data);

    /// <summary>创建失败结果。</summary>
    /// <param name="stepId">步骤标识。</param>
    /// <param name="message">失败说明。</param>
    /// <param name="exception">失败异常（可选）。</param>
    /// <param name="data">结构化数据（可选）。</param>
    /// <returns>失败结果。</returns>
    public static StepResult Failure(
        string stepId,
        string message,
        Exception? exception = null,
        IReadOnlyDictionary<string, object?>? data = null)
        => new(stepId, StepStatus.Failed, message, exception, data);

    /// <summary>创建跳过结果。</summary>
    /// <param name="stepId">步骤标识。</param>
    /// <param name="message">跳过原因。</param>
    /// <returns>跳过结果。</returns>
    public static StepResult Skip(string stepId, string message)
        => new(stepId, StepStatus.Skipped, message);

    /// <summary>创建取消结果。</summary>
    /// <param name="stepId">步骤标识。</param>
    /// <param name="message">取消说明。</param>
    /// <returns>取消结果。</returns>
    public static StepResult Cancel(string stepId, string message)
        => new(stepId, StepStatus.Cancelled, message);
}
