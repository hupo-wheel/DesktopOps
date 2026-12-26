using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>引导固件模式：决定分区方案（GPT+ESP / MBR+活动分区）与 bcdboot 固件参数。</summary>
public enum DeployBootMode
{
    /// <summary>自动：在 PE 内按 PEFirmwareType 探测；探测失败时真实执行拒绝（fail-closed）。</summary>
    Auto,

    /// <summary>UEFI：GPT + ESP，bcdboot /f UEFI。</summary>
    Uefi,

    /// <summary>Legacy BIOS：MBR + 活动分区，bcdboot /f BIOS。</summary>
    Legacy
}

/// <summary>执行链模式控制：dry-run 与显式授权互斥，真实执行必须双要素。</summary>
public sealed record StageExecutionOptions
{
    /// <summary>dry-run（默认）：只渲染计划，不执行任何变更。</summary>
    public bool DryRun { get; init; } = true;

    /// <summary>已获显式授权的变更执行。</summary>
    public bool AllowMutatingOperations { get; init; }

    /// <summary>步骤开始回调（可选；在耗时动作前触发，界面异常不得影响部署）。</summary>
    public Action<string, string>? StepStarted { get; init; }

    /// <summary>步骤内细粒度进度回调（可选，如 DISM 应用映像百分比）。</summary>
    public Action<StageStepProgress>? StepProgress { get; init; }

    /// <summary>步骤完成回调（可选；PE 侧用于进度心跳与可见控制台输出，不参与计划与校验）。</summary>
    public Action<StageStepResult>? StepCompleted { get; init; }

    /// <summary>校验模式组合；非法组合直接拒绝。</summary>
    /// <exception cref="InvalidOperationException">真实执行未授权，或 dry-run 与授权同时出现。</exception>
    public void EnsureConsistent()
    {
        if (!DryRun && !AllowMutatingOperations)
        {
            throw new InvalidOperationException("真实执行必须显式授权（--allow-mutations）。");
        }

        if (DryRun && AllowMutatingOperations)
        {
            throw new InvalidOperationException("dry-run 与 allow-mutations 互斥，禁止同时指定。");
        }
    }
}

/// <summary>步骤内细粒度进度（0-100）。</summary>
/// <param name="StepId">步骤编号。</param>
/// <param name="Percent">当前步骤完成百分比。</param>
/// <param name="Message">进度明细（可选）。</param>
public sealed record StageStepProgress(string StepId, double Percent, string? Message = null);

/// <summary>执行链单步状态。</summary>
public enum StageStepOutcome
{
    /// <summary>规划态（dry-run，未执行）。</summary>
    Planned,

    /// <summary>已执行且成功（含只读校验通过）。</summary>
    Executed,

    /// <summary>跳过（缺源/格式不支持/无需执行）。</summary>
    Skipped,

    /// <summary>待执行前复核（dry-run 不提前承诺）。</summary>
    NotEvaluated,

    /// <summary>守门阻断（未执行后续步骤）。</summary>
    Blocked,

    /// <summary>执行失败。</summary>
    Failed
}

/// <summary>执行链单步结果。</summary>
/// <param name="StepId">步骤编号。</param>
/// <param name="Title">步骤标题。</param>
/// <param name="CommandLine">命令或动作的审计文本。</param>
/// <param name="Outcome">状态。</param>
/// <param name="ProcessExitCode">进程退出码（如有）。</param>
/// <param name="Message">说明。</param>
/// <param name="Detail">脚本/XML 全文（供审阅）。</param>
public sealed record StageStepResult(
    string StepId,
    string Title,
    string CommandLine,
    StageStepOutcome Outcome,
    int? ProcessExitCode = null,
    string? Message = null,
    string? Detail = null)
{
    /// <summary>是否阻断性结果。</summary>
    public bool IsBlocking => Outcome is StageStepOutcome.Blocked or StageStepOutcome.Failed;
}

/// <summary>执行链报告。</summary>
/// <param name="Stage">阶段名（host/deploy）。</param>
/// <param name="PlanId">报告编号。</param>
/// <param name="DryRun">是否 dry-run。</param>
/// <param name="GeneratedAtUtc">生成时间（UTC）。</param>
/// <param name="Steps">步骤结果。</param>
/// <param name="Blocked">是否存在阻断。</param>
/// <param name="BlockedReasons">阻断原因。</param>
/// <param name="ExitCode">建议退出码。</param>
public sealed record StageReport(
    string Stage,
    string PlanId,
    bool DryRun,
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<StageStepResult> Steps,
    bool Blocked,
    IReadOnlyList<string> BlockedReasons,
    int ExitCode);

/// <summary>执行链退出码约定。</summary>
public static class StageExitCodes
{
    /// <summary>成功。</summary>
    public const int Ok = 0;

    /// <summary>执行失败。</summary>
    public const int Failure = 1;

    /// <summary>守门阻断（提权/确认串/布局复测）。</summary>
    public const int Guard = 2;

    /// <summary>非 PE 环境。</summary>
    public const int NotPe = 3;

    /// <summary>环境错误（介质/模板缺失等）。</summary>
    public const int Environment = 4;
}

/// <summary>执行链进程调用的公共封装：dry-run 只渲染，不启动进程。</summary>
internal static class StageRunner
{
    /// <summary>生成审计命令行文本。</summary>
    /// <param name="fileName">可执行文件。</param>
    /// <param name="arguments">参数列表。</param>
    /// <returns>命令行文本。</returns>
    public static string CommandLine(string fileName, IReadOnlyList<string> arguments)
        => new ProcessRequest { FileName = fileName, Arguments = arguments }.ToCommandLine();

    /// <summary>按模式执行单步：dry-run 返回 Planned；否则运行并映射结果。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="options">模式。</param>
    /// <param name="stepId">步骤编号。</param>
    /// <param name="title">步骤标题。</param>
    /// <param name="fileName">可执行文件。</param>
    /// <param name="arguments">参数。</param>
    /// <param name="timeout">超时。</param>
    /// <param name="detail">附件文本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>步骤结果。</returns>
    public static async Task<StageStepResult> RunAsync(
        IProcessRunner runner,
        StageExecutionOptions options,
        string stepId,
        string title,
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan? timeout,
        string? detail,
        CancellationToken cancellationToken,
        Action<string>? standardOutputReceived = null)
    {
        var commandLine = CommandLine(fileName, arguments);
        if (options.DryRun)
        {
            return new StageStepResult(stepId, title, commandLine, StageStepOutcome.Planned, null, null, detail);
        }

        var result = await runner.RunAsync(
            new ProcessRequest
            {
                FileName = fileName,
                Arguments = arguments,
                Timeout = timeout,
                StandardOutputReceived = standardOutputReceived
            },
            cancellationToken).ConfigureAwait(false);
        return new StageStepResult(
            stepId,
            title,
            commandLine,
            result.Succeeded ? StageStepOutcome.Executed : StageStepOutcome.Failed,
            result.ExitCode,
            result.Succeeded ? null : FailureMessage(result),
            detail);
    }

    /// <summary>失败消息：stderr 优先，同时附加 stdout（diskpart/DISM 的错误常只出现在 stdout）。</summary>
    /// <param name="result">进程结果。</param>
    /// <returns>可读的失败消息。</returns>
    public static string FailureMessage(ProcessResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var parts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(result.StandardError))
        {
            parts.Add("stderr：" + Excerpt(result.StandardError));
        }

        if (!string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            parts.Add("stdout：" + Excerpt(result.StandardOutput));
        }

        return parts.Count == 0 ? "（无输出）" : string.Join("｜", parts);
    }

    /// <summary>错误输出截断（报告可读性）。</summary>
    /// <param name="text">原始输出。</param>
    /// <returns>截断文本。</returns>
    public static string Excerpt(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "（无错误输出）";
        }

        var trimmed = text.Trim();
        return trimmed.Length <= 800 ? trimmed : trimmed[..800];
    }
}
