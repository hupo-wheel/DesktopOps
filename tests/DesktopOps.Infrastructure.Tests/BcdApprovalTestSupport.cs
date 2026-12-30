using System.Security.Cryptography;
using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Pe.Guided;
using DesktopOps.Infrastructure.Security;

namespace DesktopOps.Infrastructure.Tests;

/// <summary>纯密码学测试密钥（临时 CNG P-256 密钥，不弹 UI、不落地；用于生成 BCDSIG-v1 测试信封与信任公钥）。</summary>
internal sealed class BcdApprovalTestKey : IDisposable
{
    private readonly ECDsaCng _ecdsa;

    public BcdApprovalTestKey()
    {
        _ecdsa = new ECDsaCng(CngKey.Create(CngAlgorithm.ECDsaP256));
        PublicKeyBlob = _ecdsa.Key.Export(CngKeyBlobFormat.EccPublicBlob);
        KeyId = BcdApprovalEnvelope.ComputeKeyId(PublicKeyBlob);
    }

    public byte[] PublicKeyBlob { get; }

    public string KeyId { get; }

    public string Sign(BcdApprovalContext context, DateTimeOffset issuedAtUtc, TimeSpan? validity = null)
    {
        var payload = BcdApprovalEnvelope.CreatePayload(
            context,
            KeyId,
            issuedAtUtc,
            issuedAtUtc.Add(validity ?? TimeSpan.FromMinutes(5)));
        return BcdApprovalEnvelope.Sign(payload, _ecdsa);
    }

    public string WriteTrustFile(string stagingRoot)
    {
        var path = BcdTrustAnchorStore.GetStagedTrustPath(stagingRoot);
        var autoPath = BcdTrustAnchorStore.GetStagedTrustPath(stagingRoot, unattended: true);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, PublicKeyBlob);
        File.WriteAllBytes(autoPath, PublicKeyBlob);
        return path;
    }

    public void Dispose() => _ecdsa.Dispose();
}

/// <summary>BCD 授权测试辅助：为 v1/v2 计划签发绑定正确的测试信封。</summary>
internal static class BcdApprovalTestFactory
{
    public static PeGuidedPlan SignedV1(
        PeGuidedPlan plan,
        BcdApprovalTestKey key,
        DateTimeOffset? issuedAtUtc = null,
        TimeSpan? validity = null)
    {
        var context = BcdApprovalPlanBinding.CreateV1Context(plan);
        return plan with { BcdToken = key.Sign(context, issuedAtUtc ?? DateTimeOffset.UtcNow, validity) };
    }

    public static string SignV2Token(
        DeploymentPlan plan,
        BcdApprovalTestKey key,
        DateTimeOffset? issuedAtUtc = null,
        TimeSpan? validity = null)
    {
        var context = BcdApprovalPlanBinding.CreateV2Context(plan);
        return key.Sign(context, issuedAtUtc ?? DateTimeOffset.UtcNow, validity);
    }

    public static DeploymentPlan SignedV2(
        DeploymentPlan plan,
        BcdApprovalTestKey key,
        DateTimeOffset? issuedAtUtc = null,
        TimeSpan? validity = null)
        => plan with
        {
            BcdApproval = new DeploymentBcdApproval(SignV2Token(plan, key, issuedAtUtc, validity))
        };
}
