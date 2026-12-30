using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Pe.Guided;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>把 v1/v2 部署计划绑定到 BCD 授权信封上下文（计划哈希与目标四要素由计划重新计算）。</summary>
public static class BcdApprovalPlanBinding
{
    private static readonly JsonSerializerOptions CanonicalOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>v1 计划派生的作业标识前缀。</summary>
    public const string V1JobIdPrefix = "v1-";

    /// <summary>计算 v1 pe-guided 计划的内容哈希（排除承载信封的 bcdToken 字段）。</summary>
    /// <param name="plan">v1 计划。</param>
    /// <returns>64 位小写十六进制 SHA256。</returns>
    public static string ComputeV1PlanHash(PeGuidedPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var canonical = plan with { BcdToken = null };
        var json = JsonSerializer.Serialize(canonical, CanonicalOptions);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    /// <summary>由 v1 计划哈希派生确定性的作业标识（v1 计划没有 jobId 字段）。</summary>
    /// <param name="v1PlanHash">v1 计划哈希。</param>
    /// <returns>作业标识。</returns>
    public static string DeriveV1JobId(string v1PlanHash)
    {
        if (v1PlanHash is not { Length: >= 16 } || !v1PlanHash.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException("v1 计划哈希非法。", nameof(v1PlanHash));
        }

        return V1JobIdPrefix + v1PlanHash[..16].ToLowerInvariant();
    }

    /// <summary>构造 v1 计划的 BCD 授权绑定上下文。</summary>
    /// <param name="plan">v1 计划。</param>
    /// <returns>绑定上下文。</returns>
    public static BcdApprovalContext CreateV1Context(PeGuidedPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var hash = ComputeV1PlanHash(plan);
        return new BcdApprovalContext(
            hash,
            DeriveV1JobId(hash),
            plan.DiskNumber,
            plan.WindowsPartitionNumber,
            plan.EspPartitionNumber,
            MapBootMode(plan.BootMode));
    }

    /// <summary>构造 v2 闭环计划的 BCD 授权绑定上下文（计划哈希排除 planSha256/authorization/progress/bcdApproval）。</summary>
    /// <param name="plan">v2 计划。</param>
    /// <returns>绑定上下文。</returns>
    public static BcdApprovalContext CreateV2Context(DeploymentPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new BcdApprovalContext(
            DeploymentPlanHasher.Compute(plan),
            plan.JobId,
            plan.DiskNumber,
            plan.WindowsPartitionNumber,
            plan.EspPartitionNumber,
            MapBootMode(plan.BootMode));
    }

    /// <summary>把部署层引导模式映射为 Core 信封枚举。</summary>
    /// <param name="mode">部署引导模式。</param>
    /// <returns>信封引导模式。</returns>
    public static BcdBootMode MapBootMode(DeployBootMode mode) => mode switch
    {
        DeployBootMode.Auto => BcdBootMode.Auto,
        DeployBootMode.Uefi => BcdBootMode.Uefi,
        DeployBootMode.Legacy => BcdBootMode.Legacy,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), "未知引导固件模式。")
    };
}
