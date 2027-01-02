using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using DesktopOps.Core.Deployment;

namespace DesktopOps.Infrastructure.Security;

/// <summary>已通过体积/类型校验的 BCD 授权信任公钥（只能从固定暂存路径加载，不接受信封自报公钥）。</summary>
/// <param name="FilePath">信任公钥文件路径。</param>
/// <param name="PublicKeyBlob">CNG ECC 公钥 blob。</param>
/// <param name="KeyId">公钥 blob 的 SHA256 小写十六进制。</param>
/// <param name="Unattended">是否为无人值守机器锚（固定文件名 <c>bcd-trust-auto-v1.pub</c>）。</param>
public sealed record BcdTrustAnchorData(
    string FilePath,
    byte[] PublicKeyBlob,
    string KeyId,
    bool Unattended = false)
{
    /// <summary>本信任锚允许的信封有效期上限。</summary>
    public TimeSpan MaxValidity => Unattended
        ? BcdApprovalEnvelope.UnattendedMaxValidity
        : BcdApprovalEnvelope.MaxValidity;

    /// <summary>用本信任公钥完整验签 BCD 授权信封。</summary>
    /// <param name="token">信封文本。</param>
    /// <param name="context">计划上下文。</param>
    /// <param name="nowUtc">当前时间（UTC）。</param>
    /// <returns>验签结果。</returns>
    public BcdApprovalVerification Verify(string? token, BcdApprovalContext context, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            using var key = CngKey.Import(PublicKeyBlob, CngKeyBlobFormat.EccPublicBlob);
            if (key.Algorithm != CngAlgorithm.ECDsaP256)
            {
                return new BcdApprovalVerification(false, null, ["信任公钥不是 ECDSA P-256 公钥。"]);
            }

            using var ecdsa = new ECDsaCng(key);
            if (ecdsa.KeySize != 256)
            {
                return new BcdApprovalVerification(false, null, ["信任公钥长度不是 P-256。"]);
            }

            return BcdApprovalEnvelope.Verify(token, KeyId, ecdsa, context, nowUtc, MaxValidity);
        }
        catch (CryptographicException exception)
        {
            return new BcdApprovalVerification(
                false,
                null,
                ["信任公钥无法导入 CNG：" + exception.Message]);
        }
    }
}

/// <summary>BCD 授权信任公钥读写：固定文件名、拒绝重解析点、限制体积、校验 CNG P-256 类型与指纹。</summary>
public static class BcdTrustAnchorStore
{
    /// <summary>人工模式信任公钥文件名。</summary>
    public const string TrustFileName = "bcd-trust-v1.pub";

    /// <summary>自动模式（无人值守签名）信任公钥文件名。</summary>
    public const string AutoTrustFileName = "bcd-trust-auto-v1.pub";

    /// <summary>暂存目录下信任公钥的固定相对目录。</summary>
    public const string TrustRelativeDirectory = "security";

    private const uint EcdsaPublicP256Magic = 0x31534345u;
    private const int CoordinateLength = 32;

    /// <summary>返回暂存目录下固定信任公钥路径。</summary>
    /// <param name="stagingDirectory">暂存根目录。</param>
    /// <returns>信任公钥完整路径。</returns>
    public static string GetStagedTrustPath(string stagingDirectory, bool unattended = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingDirectory);
        return Path.Combine(
            Path.GetFullPath(stagingDirectory),
            TrustRelativeDirectory,
            unattended ? AutoTrustFileName : TrustFileName);
    }

    /// <summary>从文件加载并校验信任公钥；失败时返回 null 并给出错误。</summary>
    /// <param name="filePath">信任公钥路径。</param>
    /// <param name="error">错误说明。</param>
    /// <returns>信任公钥数据；失败为 null。</returns>
    public static BcdTrustAnchorData? Load(string filePath, out string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        error = null;
        try
        {
            var fullPath = Path.GetFullPath(filePath);
            if (!File.Exists(fullPath))
            {
                error = "未找到 BCD 授权信任公钥（" + fullPath + "）：请重新 prepare 或先签发 BCD 授权信封。";
                return null;
            }

            var info = new FileInfo(fullPath);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null)
            {
                error = "BCD 授权信任公钥不得是重解析点或符号链接：" + fullPath;
                return null;
            }

            var directory = info.Directory;
            for (var current = directory; current is not null; current = current.Parent)
            {
                if ((current.Attributes & FileAttributes.ReparsePoint) != 0 || current.LinkTarget is not null)
                {
                    error = "BCD 授权信任公钥所在目录链不得包含重解析点：" + current.FullName;
                    return null;
                }
            }

            if (info.Length < 64 || info.Length > BcdApprovalEnvelope.PublicKeyBlobMaxBytes)
            {
                error = "BCD 授权信任公钥大小非法（实际 " + info.Length.ToString(CultureInfo.InvariantCulture) + " 字节）。";
                return null;
            }

            var blob = File.ReadAllBytes(fullPath);
            if (blob.Length != BcdApprovalEnvelope.PublicKeyBlobLength)
            {
                error = "BCD 授权信任公钥长度必须为 72 字节（CNG ECC P-256 公钥 blob），实际 "
                    + blob.Length.ToString(CultureInfo.InvariantCulture) + " 字节。";
                return null;
            }

            using (var key = CngKey.Import(blob, CngKeyBlobFormat.EccPublicBlob))
            {
                if (key.Algorithm != CngAlgorithm.ECDsaP256)
                {
                    error = "BCD 授权信任公钥不是 CNG ECDSA P-256 公钥（" + key.Algorithm.Algorithm + "）。";
                    return null;
                }
            }

            var keyId = BcdApprovalEnvelope.ComputeKeyId(blob);
            return new BcdTrustAnchorData(
                fullPath,
                blob,
                keyId,
                Unattended: string.Equals(
                    Path.GetFileName(fullPath),
                    AutoTrustFileName,
                    StringComparison.OrdinalIgnoreCase));
        }
        catch (CryptographicException exception)
        {
            error = "BCD 授权信任公钥不是合法的 CNG 公钥 blob：" + exception.Message;
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            error = "读取 BCD 授权信任公钥失败：" + exception.Message;
            return null;
        }
    }

    /// <summary>由 ECDSA 导出参数构造标准 CNG ECC P-256 公钥 blob（72 字节）。</summary>
    /// <param name="parameters">只读公开参数（必须含 Q.X/Q.Y）。</param>
    /// <returns>CNG 公钥 blob。</returns>
    public static byte[] BuildPublicKeyBlobFromParameters(ECParameters parameters)
    {
        var x = parameters.Q.X;
        var y = parameters.Q.Y;
        if (x is null || y is null || x.Length > CoordinateLength || y.Length > CoordinateLength)
        {
            throw new CryptographicException("ECDSA 公钥坐标缺失或长度超过 P-256 坐标长度。");
        }

        var blob = new byte[BcdApprovalEnvelope.PublicKeyBlobLength];
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(0, 4), EcdsaPublicP256Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(4, 4), CoordinateLength);
        x.AsSpan().CopyTo(blob.AsSpan(8 + CoordinateLength - x.Length, x.Length));
        y.AsSpan().CopyTo(blob.AsSpan(40 + CoordinateLength - y.Length, y.Length));
        return blob;
    }
}
