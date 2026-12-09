using DesktopOps.Core.Logging;

namespace DesktopOps.Core.Execution;

/// <summary>一次运行中传给步骤的上下文。</summary>
public sealed class StepContext
{
    private static readonly IReadOnlyDictionary<string, object?> EmptyData =
        new Dictionary<string, object?>();

    /// <summary>创建步骤上下文。</summary>
    /// <param name="runId">运行标识。</param>
    /// <param name="runName">运行名称。</param>
    /// <param name="dryRun">是否演练模式。</param>
    /// <param name="logger">结构化日志器。</param>
    /// <param name="data">共享数据（可选）。</param>
    public StepContext(
        Guid runId,
        string runName,
        bool dryRun,
        IStructuredLogger logger,
        IReadOnlyDictionary<string, object?>? data = null)
    {
        if (string.IsNullOrWhiteSpace(runName))
        {
            throw new ArgumentException("运行名称不能为空。", nameof(runName));
        }

        ArgumentNullException.ThrowIfNull(logger);

        RunId = runId;
        RunName = runName;
        DryRun = dryRun;
        Logger = logger;
        Data = data ?? EmptyData;
    }

    /// <summary>运行标识。</summary>
    public Guid RunId { get; }

    /// <summary>运行名称。</summary>
    public string RunName { get; }

    /// <summary>是否演练模式；为 true 时步骤必须只生成计划，不执行变更。</summary>
    public bool DryRun { get; }

    /// <summary>结构化日志器。</summary>
    public IStructuredLogger Logger { get; }

    /// <summary>运行级共享只读数据。</summary>
    public IReadOnlyDictionary<string, object?> Data { get; }
}
