using DesktopOps.Infrastructure.Pe.Guided;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>主机端组装 v2 闭环部署计划的输入参数（v1 字段 + v2 特有节点）。</summary>
public sealed record DeploymentPlanInput
{
    /// <summary>v1 字段（目标/盘符/驱动/确认串等）。</summary>
    public required PeGuidedPlanInput Base { get; init; }

    /// <summary>作业标识。</summary>
    public required string JobId { get; init; }

    /// <summary>计划编号（可选）。</summary>
    public string? PlanId { get; init; }

    /// <summary>计划关键字段哈希（绑定授权用；可选）。</summary>
    public string? PlanSha256 { get; init; }

    /// <summary>Windows 安装镜像信息（可选）。</summary>
    public DeploymentImage? Image { get; init; }

    /// <summary>真实 unattend 引用（可选）。</summary>
    public DeploymentUnattend? Unattend { get; init; }

    /// <summary>FirPE 载体与注入产物身份（可选）。</summary>
    public DeploymentPeCarrier? PeCarrier { get; init; }

    /// <summary>暂存目录与期望文件清单（可选）。</summary>
    public DeploymentStaging? Staging { get; init; }

    /// <summary>人工授权记录（可选）。</summary>
    public DeploymentAuthorization? Authorization { get; init; }

    /// <summary>BCD 覆盖授权签名信封（可选；仅 auto 模式，由 CNG 签发）。</summary>
    public DeploymentBcdApproval? BcdApproval { get; init; }

    /// <summary>一次性引导策略（可选）。</summary>
    public DeploymentBoot? Boot { get; init; }

    /// <summary>首次进系统自清理动作清单（可选）。</summary>
    public DeploymentCleanup? Cleanup { get; init; }

    /// <summary>首登延后驱动与显卡保护节点（可选）。</summary>
    public DesktopOps.Core.Drivers.DeploymentDriverFirstLogon? DriverFirstLogon { get; init; }

    /// <summary>PE 内进度心跳与阶段（可选）。</summary>
    public DeploymentProgress? Progress { get; init; }
}

/// <summary>把向导/界面输入组装为 v2 闭环部署计划；复用 v1 规整逻辑并叠加 v2 节点。</summary>
public static class DeploymentPlanFactory
{
    /// <summary>构造 v2 计划；结构校验仍由 <see cref="DeploymentPlanValidator.Validate"/> 完成。</summary>
    /// <param name="input">输入参数。</param>
    /// <returns>v2 计划。</returns>
    public static DeploymentPlan Build(DeploymentPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.JobId);

        var v1 = PeGuidedPlanFactory.Build(input.Base);
        var plan = DeploymentPlan.FromPeGuidedPlan(v1, input.JobId);
        var built = plan with
        {
            PlanId = string.IsNullOrWhiteSpace(input.PlanId) ? plan.PlanId : input.PlanId!,
            PlanSha256 = input.PlanSha256,
            Image = input.Image,
            Unattend = input.Unattend,
            PeCarrier = input.PeCarrier,
            Staging = input.Staging,
            Authorization = input.Authorization,
            BcdApproval = input.BcdApproval,
            Boot = input.Boot,
            Cleanup = input.Cleanup,
            DriverFirstLogon = input.DriverFirstLogon,
            Progress = input.Progress ?? DeploymentProgressDefaults.CreateDefault()
        };

        // 未显式提供哈希时按计划内容自动计算（授权绑定与 PE 侧防篡改复核用）。
        return string.IsNullOrWhiteSpace(input.PlanSha256)
            ? DeploymentPlanHasher.WithComputedHash(built)
            : built;
    }
}
