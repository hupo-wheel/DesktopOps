using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>离线 feature 请求（部署段）。</summary>
/// <param name="FeatureName">功能名。</param>
/// <param name="MediaRoot">介质根（如 D:；未定位时为占位符）。</param>
/// <param name="ImageDir">已应用映像目录（如 W:\）。</param>
/// <param name="Format">映像格式。</param>
/// <param name="SourceAvailable">sources\sxs 是否存在。</param>
public sealed record FeatureRequest(
    string FeatureName,
    string MediaRoot,
    string ImageDir,
    ImageFileFormat Format,
    bool SourceAvailable);

/// <summary>feature 执行器：esd 跳过离线挂载、缺源跳过、严禁联网。</summary>
public static class FeatureExecutor
{
    /// <summary>步骤编号。</summary>
    public const string StepId = "D11.feature";

    /// <summary>构造 DISM 参数。</summary>
    /// <param name="request">请求。</param>
    /// <returns>参数列表。</returns>
    public static IReadOnlyList<string> BuildArguments(FeatureRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FeatureName);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.MediaRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ImageDir);
        return
        [
            "/Image:" + request.ImageDir,
            "/Enable-Feature",
            "/FeatureName:" + request.FeatureName,
            "/All",
            "/LimitAccess",
            "/Source:" + ApplyImageExecutor.CombineMedia(request.MediaRoot, "sources\\sxs")
        ];
    }

    /// <summary>执行（dry-run 只渲染计划；esd 与缺源为跳过，不阻断）。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="request">请求。</param>
    /// <param name="options">模式。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>步骤结果。</returns>
    public static Task<StageStepResult> RunAsync(
        IProcessRunner runner,
        FeatureRequest request,
        StageExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Format == ImageFileFormat.Esd)
        {
            return Task.FromResult(new StageStepResult(
                StepId,
                "离线启用 " + request.FeatureName,
                "（跳过）",
                StageStepOutcome.Skipped,
                null,
                "跳过-映像格式不支持离线挂载：esd 不转换、不联网；进入人工待办，不阻断部署。"));
        }

        if (!request.SourceAvailable)
        {
            return Task.FromResult(new StageStepResult(
                StepId,
                "离线启用 " + request.FeatureName,
                "（跳过）",
                StageStepOutcome.Skipped,
                null,
                "跳过-缺源：sources\\sxs 不存在；进入人工待办（严禁联网下载），不阻断部署。"));
        }

        return StageRunner.RunAsync(
            runner,
            options,
            StepId,
            "离线启用 " + request.FeatureName + "（/LimitAccess）",
            "dism.exe",
            BuildArguments(request),
            TimeSpan.FromMinutes(30),
            null,
            cancellationToken);
    }
}
