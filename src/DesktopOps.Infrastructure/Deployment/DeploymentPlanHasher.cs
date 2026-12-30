using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>v2 闭环部署计划的内容哈希与授权绑定（绑定字段本身不参与哈希）。</summary>
public static class DeploymentPlanHasher
{
    private static readonly JsonSerializerOptions CanonicalOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>计算计划内容哈希（排除 planSha256 / authorization / bcdApproval / progress 四个非内容字段）。</summary>
    /// <param name="plan">计划。</param>
    /// <returns>64 位小写十六进制 SHA256。</returns>
    public static string Compute(DeploymentPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var canonical = plan with
        {
            PlanSha256 = null,
            Authorization = null,
            BcdApproval = null,
            Progress = null
        };
        var json = JsonSerializer.Serialize(canonical, CanonicalOptions);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    /// <summary>返回已回填 planSha256 的计划副本。</summary>
    /// <param name="plan">计划。</param>
    /// <returns>带内容哈希的计划。</returns>
    public static DeploymentPlan WithComputedHash(DeploymentPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan with { PlanSha256 = Compute(plan) };
    }

    /// <summary>生成一次性人工授权并绑定计划内容哈希（同时回填 planSha256）。</summary>
    /// <param name="plan">待授权计划。</param>
    /// <param name="source">授权来源。</param>
    /// <param name="confirmedAtUtc">确认时间（UTC）。</param>
    /// <param name="expiresAtUtc">可选失效时间。</param>
    /// <returns>带授权的新计划。</returns>
    public static DeploymentPlan Authorize(
        DeploymentPlan plan,
        AuthorizationSource source,
        DateTimeOffset confirmedAtUtc,
        DateTimeOffset? expiresAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var hash = Compute(plan);
        var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        return plan with
        {
            PlanSha256 = hash,
            Authorization = new DeploymentAuthorization(source, confirmedAtUtc, hash, expiresAtUtc, nonce)
        };
    }

    /// <summary>校验计划哈希与授权绑定（fail-closed：不符即报错）。</summary>
    /// <param name="plan">计划。</param>
    /// <returns>错误列表；为空表示通过。</returns>
    public static IReadOnlyList<string> Verify(DeploymentPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var errors = new List<string>();
        var computed = Compute(plan);
        if (plan.PlanSha256 is not null)
        {
            if (!IsHexSha256(plan.PlanSha256))
            {
                errors.Add("planSha256 必须是 64 位十六进制。");
            }
            else if (!string.Equals(plan.PlanSha256, computed, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("计划哈希不匹配：计划内容与 planSha256 不一致（计划可能被修改）。");
            }
        }

        if (plan.Authorization is not null)
        {
            if (string.IsNullOrWhiteSpace(plan.PlanSha256))
            {
                errors.Add("存在授权记录但计划缺少 planSha256：授权无法绑定计划内容。");
            }

            if (!string.Equals(plan.Authorization.PlanSha256, computed, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("授权与计划哈希不匹配：授权已失效，请重新确认。");
            }
        }

        return errors;
    }

    private static bool IsHexSha256(string value)
        => value.Length == 64 && value.All(char.IsAsciiHexDigit);
}
