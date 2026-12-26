using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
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
    {
        return StageRunner.RunAsync(
            runner,
            options,
            StepId,
            "应用 install 映像（DISM /Apply-Image）",
            "dism.exe",
            BuildArguments(request),
            TimeSpan.FromMinutes(120),
            null,
            cancellationToken,
            CreateDismObserver(options, StepId));
    }

    /// <summary>构造 DISM 标准输出进度观察器；可将单项 DISM 百分比映射到多项步骤的区间。</summary>
    internal static Action<string> CreateDismObserver(
        StageExecutionOptions options,
        string stepId,
        double rangeStart = 0,
        double rangeSpan = 100)
    {
        var parser = new DismProgressParser();
        return chunk =>
        {
            var reporter = options.StepProgress;
            if (reporter is null)
            {
                return;
            }

            foreach (var percent in parser.Feed(chunk))
            {
                var mapped = rangeStart + rangeSpan * percent / 100;
                try
                {
                    reporter(new StageStepProgress(stepId, mapped, "DISM"));
                }
                catch (Exception)
                {
                    return;
                }
            }
        };
    }
}

/// <summary>从 DISM 标准输出增量提取 0-100 百分比（跨文本块、单调递增）。</summary>
internal sealed class DismProgressParser
{
    private static readonly Regex PercentPattern = new(
        @"(?<!\d)(?<value>\d{1,3}(?:[.,]\d{1,2})?)\s*%",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly StringBuilder _buffer = new();
    private double _lastEmitted = -1;

    public IReadOnlyList<double> Feed(string chunk)
    {
        var values = new List<double>();
        if (string.IsNullOrEmpty(chunk))
        {
            return values;
        }

        _buffer.Append(chunk);
        if (_buffer.Length > 8192)
        {
            _buffer.Remove(0, _buffer.Length - 2048);
        }

        foreach (Match match in PercentPattern.Matches(_buffer.ToString()))
        {
            var text = match.Groups["value"].Value.Replace(',', '.');
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var percent)
                || double.IsNaN(percent)
                || percent < 0
                || percent > 100)
            {
                continue;
            }

            if (_lastEmitted >= 0 && percent <= _lastEmitted + 0.0001)
            {
                continue;
            }

            if (_lastEmitted >= 0 && percent < 100 && percent - _lastEmitted < 1)
            {
                continue;
            }

            _lastEmitted = percent;
            values.Add(percent);
        }

        return values;
    }
}
