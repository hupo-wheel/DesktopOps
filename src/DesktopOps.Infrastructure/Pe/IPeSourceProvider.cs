namespace DesktopOps.Infrastructure.Pe;

/// <summary>PE 源 provider：校验已挂载介质结构并生成构建计划。</summary>
public interface IPeSourceProvider
{
    /// <summary>provider 标识，必须与清单 metadata.id 一致。</summary>
    string Id { get; }

    /// <summary>按清单校验介质结构（只读）。</summary>
    /// <param name="probe">已挂载介质的根目录与卷标。</param>
    /// <param name="manifest">清单。</param>
    /// <param name="skipVolumeLabel">目录源没有卷标时为 true，跳过卷标正则匹配，仅做结构指纹。</param>
    /// <returns>校验结果；Errors 为空且 WimPath 非空表示通过。</returns>
    PeValidationResult Validate(PeSourceProbe probe, PeManifest manifest, bool skipVolumeLabel = false);

    /// <summary>生成构建计划。</summary>
    /// <param name="context">计划上下文。</param>
    /// <param name="manifest">清单。</param>
    /// <param name="validation">校验结果（必须通过）。</param>
    /// <returns>构建计划。</returns>
    PeBuildPlan CreateBuildPlan(PeBuildPlanContext context, PeManifest manifest, PeValidationResult validation);
}
