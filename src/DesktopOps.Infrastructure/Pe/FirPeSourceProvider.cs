using System.Text.RegularExpressions;

namespace DesktopOps.Infrastructure.Pe;

/// <summary>FirPE 源 provider：按清单校验 BOOT/11PEX64.WIM 结构并生成注入计划。</summary>
public sealed class FirPeSourceProvider : IPeSourceProvider
{
    /// <inheritdoc />
    public string Id => "firpe";

    /// <inheritdoc />
    public PeValidationResult Validate(PeSourceProbe probe, PeManifest manifest, bool skipVolumeLabel = false)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(manifest);
        var source = manifest.Source ?? throw new ArgumentException("清单缺少 source。", nameof(manifest));

        var errors = new List<string>();
        if (!skipVolumeLabel)
        {
            var pattern = new Regex(source.VolumeLabelPattern!, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            if (!pattern.IsMatch(probe.VolumeLabel))
            {
                errors.Add(
                    $"卷标不匹配：期望 /{source.VolumeLabelPattern}/，实际 \"{probe.VolumeLabel}\"。请确认选择了正确的 PE ISO。");
            }
        }

        var root = Path.GetFullPath(probe.RootPath);
        foreach (var relative in source.RequiredFiles)
        {
            var fullPath = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath))
            {
                errors.Add("缺少必备文件：" + relative);
            }
        }

        var wim = source.Wim!;
        var wimPath = Path.Combine(root, wim.Path!.Replace('/', Path.DirectorySeparatorChar));
        long wimBytes = 0;
        if (File.Exists(wimPath))
        {
            wimBytes = new FileInfo(wimPath).Length;
            if (wimBytes < wim.MinBytes)
            {
                errors.Add($"主 WIM 体积异常：{wimBytes} 字节 < 期望最小值 {wim.MinBytes} 字节。");
            }
        }

        var sdiRelative = source.Extract.FirstOrDefault(
            item => string.Equals(Path.GetFileName(item), "BOOT.SDI", StringComparison.OrdinalIgnoreCase));
        var sdiPath = sdiRelative is null
            ? null
            : Path.Combine(root, sdiRelative.Replace('/', Path.DirectorySeparatorChar));

        return new PeValidationResult(
            root,
            probe.VolumeLabel,
            wimBytes >= wim.MinBytes ? wimPath : null,
            sdiPath is not null && File.Exists(sdiPath) ? sdiPath : null,
            errors);
    }

    /// <inheritdoc />
    public PeBuildPlan CreateBuildPlan(
        PeBuildPlanContext context,
        PeManifest manifest,
        PeValidationResult validation)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(validation);
        if (!validation.Succeeded)
        {
            throw new InvalidOperationException("校验未通过，不能生成构建计划。");
        }

        var source = manifest.Source!;
        var wim = source.Wim!;
        var root = validation.SourceRoot;

        var extractions = new List<PeExtractRecord>();
        foreach (var relative in source.Extract)
        {
            var fullPath = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath))
            {
                throw new InvalidOperationException("提取源文件缺失：" + relative);
            }

            extractions.Add(new PeExtractRecord(relative, Path.GetFileName(fullPath), new FileInfo(fullPath).Length));
        }

        var wimRecord = extractions.FirstOrDefault(
            item => string.Equals(item.SourceRelativePath, wim.Path, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("source.extract 必须包含 source.wim.path。");
        var sdiRecord = extractions.FirstOrDefault(
            item => string.Equals(Path.GetFileName(item.FileName), "BOOT.SDI", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("source.extract 必须包含 BOOT.SDI。");

        var hookFileName = manifest.Injection!.HookStage + ".cmd";
        var hookTarget = "Windows\\hooks\\" + hookFileName;
        var payloadTarget = manifest.Injection.PayloadTargetDir!.Replace('/', '\\');
        var injections = new List<PeInjectionRecord>
        {
            new("hook", context.HookAssetFullPath, hookTarget)
        };
        if (!string.IsNullOrWhiteSpace(context.PayloadDirectory))
        {
            injections.Add(new("payload", context.PayloadDirectory!, payloadTarget));
        }

        return new PeBuildPlan
        {
            PlanId = context.PlanId,
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            ProviderId = Id,
            SourceIsoPath = context.SourceIsoPath,
            SourceVolumeLabel = validation.VolumeLabel,
            OutputDirectory = context.OutputDirectory,
            OutputWimPath = Path.Combine(context.OutputDirectory, "DesktopOps-PE-" + wimRecord.FileName),
            OutputSdiPath = Path.Combine(context.OutputDirectory, sdiRecord.FileName),
            WimIndex = wim.Index,
            SourceWimBytes = wimRecord.SizeBytes,
            Extractions = extractions,
            Injections = injections,
            DryRun = context.DryRun
        };
    }
}
