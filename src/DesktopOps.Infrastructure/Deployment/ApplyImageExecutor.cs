using System.Globalization;
using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>Apply-Image 请求。</summary>
/// <param name="MediaRoot">介质根（如 D:）。</param>
/// <param name="InstallIndex">install 索引。</param>
/// <param name="ApplyDir">应用目标目录（如 W:\）。</param>
/// <param name="Format">映像格式；/Apply-Image 对 wim/esd 一视同仁。</param>
public sealed record ApplyImageRequest(
    string MediaRoot,
    int InstallIndex,
    string ApplyDir,
    ImageFileFormat Format = ImageFileFormat.Wim)
{
    /// <summary>映像相对路径。</summary>
    public string ImageRelativePath => Format == ImageFileFormat.Esd
        ? MediaLocator.EsdRelativePath
        : MediaLocator.WimRelativePath;
}

/// <summary>DISM /Apply-Image 执行器：单命令，dry-run 只渲染。</summary>
public static class ApplyImageExecutor
{
    /// <summary>步骤编号。</summary>
    public const string StepId = "D09.apply-image";

    /// <summary>构造 DISM 参数。</summary>
    /// <param name="request">请求。</param>
    /// <returns>参数列表。</returns>
    /// <exception cref="ArgumentOutOfRangeException">索引小于 1。</exception>
    public static IReadOnlyList<string> BuildArguments(ApplyImageRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.MediaRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ApplyDir);
        if (request.InstallIndex < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "install 索引必须大于等于 1。");
        }

        return
        [
            "/Apply-Image",
            "/ImageFile:" + CombineMedia(request.MediaRoot, request.ImageRelativePath),
            "/Index:" + request.InstallIndex.ToString(CultureInfo.InvariantCulture),
            "/ApplyDir:" + request.ApplyDir
        ];
    }

    /// <summary>拼接介质根与相对路径（盘符根如 D: 需补分隔符）。</summary>
    /// <param name="mediaRoot">介质根。</param>
    /// <param name="relativePath">相对路径。</param>
    /// <returns>完整路径。</returns>
    public static string CombineMedia(string mediaRoot, string relativePath)
        => mediaRoot.TrimEnd('\\') + "\\" + relativePath;

    /// <summary>执行（dry-run 只渲染计划）。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="request">请求。</param>
    /// <param name="options">模式。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>步骤结果。</returns>
    public static Task<StageStepResult> RunAsync(
        IProcessRunner runner,
        ApplyImageRequest request,
        StageExecutionOptions options,
        CancellationToken cancellationToken = default)
        => StageRunner.RunAsync(
            runner,
            options,
            StepId,
            "应用 install 映像（DISM /Apply-Image）",
            "dism.exe",
            BuildArguments(request),
            TimeSpan.FromMinutes(120),
            null,
            cancellationToken);
}
