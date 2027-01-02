using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DesktopOps.Core.Deployment;

/// <summary>BCD 覆盖授权的签名信封（BCDSIG-v1）：固定顺序 JSON 负载 + ECDSA P-256/SHA256(P1363) 签名。</summary>
/// <remarks>
/// 威胁模型边界：本信封只证明“持有本机 CNG 私钥并完成 ForceHighProtection 确认的主体批准了该计划”；
/// 已取得管理员/SYSTEM 权限并控制进程或暂存目录的攻击者仍可直接调用 bcdedit 或替换信任文件，
/// 应用层闸门无法防御本地管理员，需由 ACL、短有效期、一次性消费账本与 OS 策略（Secure Boot/BitLocker PIN/WDAC/AppLocker）共同兜底。
/// </remarks>
public static class BcdApprovalEnvelope
{
    /// <summary>签名信封前缀。</summary>
    public const string TokenPrefix = "BCDSIG-v1";

    /// <summary>负载版本。</summary>
    public const int SchemaVersion = 1;

    /// <summary>固定动作标识。</summary>
    public const string Action = "BCD-OVERWRITE";

    /// <summary>负载规范 JSON 的 UTF-8 字节数上限。</summary>
    public const int MaxPayloadBytes = 1024;

    /// <summary>信封文本长度上限。</summary>
    public const int MaxTokenLength = 2048;

    /// <summary>ECDSA P-256 的 P1363 固定长度签名（r || s，各 32 字节）。</summary>
    public const int SignatureLength = 64;

    /// <summary>随机 nonce 字节数。</summary>
    public const int NonceLength = 16;

    /// <summary>公钥 blob 体积上限（CNG ECC P-256 公钥 blob 为 72 字节）。</summary>
    public const int PublicKeyBlobMaxBytes = 128;

    /// <summary>P-256 公钥 blob 固定长度。</summary>
    public const int PublicKeyBlobLength = 72;

    /// <summary>人工（交互密钥）信任锚允许的最大有效期。</summary>
    public static readonly TimeSpan MaxValidity = TimeSpan.FromMinutes(10);

    /// <summary>
    /// 无人值守机器密钥（auto 信任锚）允许的最大有效期：信封在主机端确认后签发，
    /// 必须活过「一次性引导重启 + PE 载入 ramdisk WIM」这段时间，否则无人值守链必然在守门处过期。
    /// </summary>
    public static readonly TimeSpan UnattendedMaxValidity = TimeSpan.FromMinutes(45);

    /// <summary>负载结构校验的硬上限；信任锚各自的策略上限在 <see cref="Verify"/> 收紧。</summary>
    public static readonly TimeSpan PayloadValidityHardCap = UnattendedMaxValidity;

    /// <summary>允许的签发时间未来偏差。</summary>
    public static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(2);

    /// <summary>暂存目录内信任公钥的固定相对路径。</summary>
    public const string TrustFileRelativePath = "security\\bcd-trust-v1.pub";

    private const string LegacyRejectedToken = "BCD-OVERWRITE-OK";

    private static readonly JsonSerializerOptions CanonicalOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>规范化引导模式字符串。</summary>
    /// <param name="mode">引导模式枚举。</param>
    /// <returns>小写固定字符串。</returns>
    public static string FormatBootMode(BcdBootMode mode) => mode switch
    {
        BcdBootMode.Auto => "auto",
        BcdBootMode.Uefi => "uefi",
        BcdBootMode.Legacy => "legacy",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), "未知引导固件模式。")
    };

    /// <summary>解析引导模式字符串。</summary>
    /// <param name="value">小写固定字符串。</param>
    /// <param name="mode">解析结果。</param>
    /// <returns>是否成功。</returns>
    public static bool TryParseBootMode(string? value, out BcdBootMode mode)
    {
        switch (value)
        {
            case "auto":
                mode = BcdBootMode.Auto;
                return true;
            case "uefi":
                mode = BcdBootMode.Uefi;
                return true;
            case "legacy":
                mode = BcdBootMode.Legacy;
                return true;
            default:
                mode = BcdBootMode.Auto;
                return false;
        }
    }

    /// <summary>判断文本是否为已废弃的静态 BCD 口令（仅用于迁移诊断，绝不当作有效授权）。</summary>
    /// <param name="token">用户输入。</param>
    /// <returns>是否旧静态口令。</returns>
    public static bool IsLegacyRejectedToken(string? token)
        => string.Equals(token?.Trim(), LegacyRejectedToken, StringComparison.Ordinal);

    /// <summary>计算信任公钥的 keyId（SHA256 小写十六进制）。</summary>
    /// <param name="publicKeyBlob">公钥 blob。</param>
    /// <returns>keyId。</returns>
    public static string ComputeKeyId(ReadOnlySpan<byte> publicKeyBlob)
    {
        if (publicKeyBlob.Length == 0)
        {
            throw new ArgumentException("公钥 blob 不能为空。", nameof(publicKeyBlob));
        }

        return Convert.ToHexStringLower(SHA256.HashData(publicKeyBlob));
    }

    /// <summary>构造待签负载并校验字段约束。</summary>
    /// <param name="context">绑定上下文。</param>
    /// <param name="keyId">信任公钥 keyId。</param>
    /// <param name="issuedAtUtc">签发时间（UTC）。</param>
    /// <param name="expiresAtUtc">失效时间（缺省为签发 + 10 分钟）。</param>
    /// <param name="nonce">可选 Base64Url nonce（缺省随机 16 字节）。</param>
    /// <returns>负载。</returns>
    public static BcdApprovalPayload CreatePayload(
        BcdApprovalContext context,
        string keyId,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset? expiresAtUtc = null,
        string? nonce = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var issued = issuedAtUtc.ToUniversalTime();
        var expires = (expiresAtUtc ?? issued.Add(MaxValidity)).ToUniversalTime();
        var payload = new BcdApprovalPayload(
            SchemaVersion,
            Action,
            context.PlanSha256,
            context.JobId,
            context.DiskNumber,
            context.WindowsPartitionNumber,
            context.EspPartitionNumber,
            FormatBootMode(context.BootMode),
            nonce ?? EncodeBase64Url(RandomNumberGenerator.GetBytes(NonceLength)),
            issued,
            expires,
            keyId);
        var errors = new List<string>();
        ValidatePayload(payload, errors);
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join("；", errors), nameof(context));
        }

        return payload;
    }

    /// <summary>对负载签名并生成 BCDSIG-v1 信封文本。</summary>
    /// <param name="payload">待签负载。</param>
    /// <param name="privateKey">ECDSA P-256 私钥。</param>
    /// <returns>信封文本。</returns>
    public static string Sign(BcdApprovalPayload payload, ECDsa privateKey)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(privateKey);
        var errors = new List<string>();
        ValidatePayload(payload, errors);
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join("；", errors), nameof(payload));
        }

        if (privateKey.KeySize != 256)
        {
            throw new ArgumentException("BCD 授权签名必须使用 ECDSA P-256 密钥。", nameof(privateKey));
        }

        var payloadBytes = SerializeCanonical(payload);
        var signature = privateKey.SignData(
            payloadBytes,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        if (signature.Length != SignatureLength)
        {
            throw new CryptographicException("ECDSA P-256 签名长度异常（应为 64 字节 P1363）。");
        }

        return TokenPrefix + "." + EncodeBase64Url(payloadBytes) + "." + EncodeBase64Url(signature);
    }

    /// <summary>仅解析并做结构与字段约束校验（不验签、不校验当前时间）。</summary>
    /// <param name="token">信封文本。</param>
    /// <returns>解析结果。</returns>
    public static BcdApprovalParseResult Parse(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return InvalidParse("BCD 签名授权信封缺失（需要 BCDSIG-v1.<payload>.<signature>）。");
        }

        var trimmed = token.Trim();
        if (IsLegacyRejectedToken(trimmed))
        {
            return InvalidParse("静态口令 BCD-OVERWRITE-OK 已废弃：请使用 CNG 签发的 BCDSIG-v1 签名授权信封（deploy bcd-authorize 签发）。");
        }

        if (trimmed.Length > MaxTokenLength)
        {
            return InvalidParse("BCD 授权信封长度超出上限（" + MaxTokenLength.ToString(CultureInfo.InvariantCulture) + " 字符）。");
        }

        var parts = trimmed.Split('.');
        if (parts.Length != 3 || !string.Equals(parts[0], TokenPrefix, StringComparison.Ordinal))
        {
            return InvalidParse("BCD 授权信封格式非法：必须为 BCDSIG-v1.<payload>.<signature>。");
        }

        if (!TryDecodeBase64Url(parts[1], out var payloadBytes) || payloadBytes.Length == 0 || payloadBytes.Length > MaxPayloadBytes)
        {
            return InvalidParse("BCD 授权信封负载不是合法的 Base64Url（或体积超限）。");
        }

        if (!TryDecodeBase64Url(parts[2], out var signatureBytes) || signatureBytes.Length != SignatureLength)
        {
            return InvalidParse("BCD 授权信封签名不是合法的 64 字节 Base64Url（P1363）。");
        }

        BcdApprovalPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<BcdApprovalPayload>(payloadBytes, CanonicalOptions);
        }
        catch (JsonException)
        {
            return InvalidParse("BCD 授权信封负载不是合法 JSON。");
        }

        if (payload is null)
        {
            return InvalidParse("BCD 授权信封负载为空。");
        }

        var canonicalBytes = SerializeCanonical(payload);
        if (!payloadBytes.AsSpan().SequenceEqual(canonicalBytes))
        {
            return InvalidParse("BCD 授权信封负载不是规范格式（字段顺序、大小写、时间格式或多余字段被修改）。");
        }

        var errors = new List<string>();
        ValidatePayload(payload, errors);
        return errors.Count == 0
            ? new BcdApprovalParseResult(true, payload, payloadBytes, signatureBytes, [])
            : new BcdApprovalParseResult(false, null, null, null, errors);
    }

    /// <summary>校验负载字段与计划上下文绑定（不含时间与签名）。</summary>
    /// <param name="payload">负载。</param>
    /// <param name="context">计划上下文。</param>
    /// <returns>错误列表；为空表示一致。</returns>
    public static IReadOnlyList<string> ValidateBinding(BcdApprovalPayload payload, BcdApprovalContext context)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);
        var errors = new List<string>();
        if (!IsLowerHexSha256(context.PlanSha256))
        {
            errors.Add("计划上下文缺少合法的 planSha256（64 位小写十六进制）。");
        }

        if (string.IsNullOrWhiteSpace(context.JobId))
        {
            errors.Add("计划上下文缺少 jobId。");
        }

        if (!string.Equals(payload.PlanSha256, context.PlanSha256, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("BCD 授权信封绑定的计划哈希不一致：计划已被修改或信封来自其他计划。");
        }

        if (!string.Equals(payload.JobId, context.JobId, StringComparison.Ordinal))
        {
            errors.Add("BCD 授权信封绑定的作业标识（jobId）不一致。");
        }

        if (payload.DiskNumber != context.DiskNumber
            || payload.WindowsPartitionNumber != context.WindowsPartitionNumber
            || payload.EspPartitionNumber != context.EspPartitionNumber)
        {
            errors.Add("BCD 授权信封绑定的目标磁盘/分区与当前计划不一致。");
        }

        var expectedBoot = FormatBootMode(context.BootMode);
        if (!string.Equals(payload.BootMode, expectedBoot, StringComparison.Ordinal))
        {
            errors.Add("BCD 授权信封绑定的引导固件模式与当前计划不一致。");
        }

        return errors;
    }

    /// <summary>完整验签与绑定校验（fail-closed：任一失败即无效）。</summary>
    /// <param name="token">信封文本。</param>
    /// <param name="expectedKeyId">可信公钥的 keyId。</param>
    /// <param name="publicKey">可信公钥（由固定信任文件解析）。</param>
    /// <param name="context">计划上下文。</param>
    /// <param name="nowUtc">当前时间（UTC）。</param>
    /// <param name="maxValidity">本信任锚的有效期上限（缺省人工上限 10 分钟；auto 机器锚传 <see cref="UnattendedMaxValidity"/>）。</param>
    /// <returns>校验结果。</returns>
    public static BcdApprovalVerification Verify(
        string? token,
        string expectedKeyId,
        ECDsa publicKey,
        BcdApprovalContext context,
        DateTimeOffset nowUtc,
        TimeSpan? maxValidity = null)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        ArgumentNullException.ThrowIfNull(context);
        var parse = Parse(token);
        if (!parse.Valid)
        {
            return new BcdApprovalVerification(false, null, parse.Errors);
        }

        var payload = parse.Payload!;
        var errors = new List<string>();
        if (!IsLowerHexSha256(expectedKeyId))
        {
            errors.Add("可信公钥 keyId 非法。");
        }
        else if (!string.Equals(payload.KeyId, expectedKeyId, StringComparison.Ordinal))
        {
            errors.Add("BCD 授权信封的 keyId 与可信公钥不一致。");
        }

        try
        {
            if (!publicKey.VerifyData(
                    parse.PayloadBytes!,
                    parse.SignatureBytes!,
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                errors.Add("BCD 授权信封签名校验失败（内容被篡改或非可信密钥签发）。");
            }
        }
        catch (CryptographicException)
        {
            errors.Add("BCD 授权信封签名校验失败（公钥或签名数据非法）。");
        }

        var policy = maxValidity ?? MaxValidity;
        if (policy <= TimeSpan.Zero)
        {
            errors.Add("BCD 授权信封有效期上限非法（必须大于 0）。");
        }
        else if (payload.ExpiresAtUtc - payload.IssuedAtUtc > policy)
        {
            errors.Add("BCD 授权信封有效期超过本信任锚上限（"
                + policy.TotalMinutes.ToString(CultureInfo.InvariantCulture) + " 分钟），拒绝接受。");
        }

        var now = nowUtc.ToUniversalTime();
        if (payload.IssuedAtUtc > now.Add(MaxClockSkew))
        {
            errors.Add("BCD 授权信封签发时间晚于当前时间超过 2 分钟（请检查系统时钟）。");
        }

        if (payload.ExpiresAtUtc <= now)
        {
            errors.Add("BCD 授权信封已过期，请重新签发。");
        }

        errors.AddRange(ValidateBinding(payload, context));
        return new BcdApprovalVerification(
            errors.Count == 0,
            errors.Count == 0 ? payload : null,
            errors);
    }

    private static BcdApprovalParseResult InvalidParse(string error)
        => new(false, null, null, null, [error]);

    private static byte[] SerializeCanonical(BcdApprovalPayload payload)
        => JsonSerializer.SerializeToUtf8Bytes(payload, CanonicalOptions);

    private static void ValidatePayload(BcdApprovalPayload payload, List<string> errors)
    {
        if (payload.SchemaVersion != SchemaVersion)
        {
            errors.Add("BCD 授权信封 schemaVersion 必须为 " + SchemaVersion.ToString(CultureInfo.InvariantCulture) + "。");
        }

        if (!string.Equals(payload.Action, Action, StringComparison.Ordinal))
        {
            errors.Add("BCD 授权信封 action 必须为 " + Action + "。");
        }

        if (!IsLowerHexSha256(payload.PlanSha256))
        {
            errors.Add("BCD 授权信封 planSha256 必须为 64 位小写十六进制。");
        }

        if (string.IsNullOrWhiteSpace(payload.JobId) || payload.JobId.Length > 128 || payload.JobId.Any(char.IsControl))
        {
            errors.Add("BCD 授权信封 jobId 不能为空、不得含控制字符且不超过 128 字符。");
        }

        if (payload.DiskNumber < 0)
        {
            errors.Add("BCD 授权信封磁盘序号不能为负数。");
        }

        if (payload.WindowsPartitionNumber < 1)
        {
            errors.Add("BCD 授权信封 Windows 分区号必须大于等于 1。");
        }

        if (payload.EspPartitionNumber is < 1)
        {
            errors.Add("BCD 授权信封 ESP 分区号必须大于等于 1（Legacy 请留空）。");
        }

        if (!TryParseBootMode(payload.BootMode, out _))
        {
            errors.Add("BCD 授权信封 bootMode 必须为 auto/uefi/legacy。");
        }

        if (!TryDecodeBase64Url(payload.Nonce, out var nonceBytes) || nonceBytes.Length != NonceLength)
        {
            errors.Add("BCD 授权信封 nonce 必须为 16 字节随机值的规范 Base64Url。");
        }

        if (payload.IssuedAtUtc.Offset != TimeSpan.Zero || payload.ExpiresAtUtc.Offset != TimeSpan.Zero)
        {
            errors.Add("BCD 授权信封时间必须为 UTC（偏移 +00:00）。");
        }

        if (payload.ExpiresAtUtc <= payload.IssuedAtUtc)
        {
            errors.Add("BCD 授权信封 expiresAtUtc 必须晚于 issuedAtUtc。");
        }
        else if (payload.ExpiresAtUtc - payload.IssuedAtUtc > PayloadValidityHardCap)
        {
            errors.Add("BCD 授权信封有效期不得超过 "
                + PayloadValidityHardCap.TotalMinutes.ToString(CultureInfo.InvariantCulture) + " 分钟。");
        }

        if (!IsLowerHexSha256(payload.KeyId))
        {
            errors.Add("BCD 授权信封 keyId 必须为 64 位小写十六进制。");
        }
    }

    private static bool IsLowerHexSha256(string? value)
        => value is { Length: 64 } && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static string EncodeBase64Url(ReadOnlySpan<byte> bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryDecodeBase64Url(string? text, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrEmpty(text) || text.Length % 4 == 1)
        {
            return false;
        }

        foreach (var character in text)
        {
            if (!(character is >= 'A' and <= 'Z'
                || character is >= 'a' and <= 'z'
                || character is >= '0' and <= '9'
                || character is '-' or '_'))
            {
                return false;
            }
        }

        var padded = text.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - (text.Length % 4)) % 4);
        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(padded);
        }
        catch (FormatException)
        {
            return false;
        }

        // 规范解码：重新编码必须与原文本完全一致（拒绝非零尾位等非规范编码）。
        if (!string.Equals(EncodeBase64Url(decoded), text, StringComparison.Ordinal))
        {
            return false;
        }

        bytes = decoded;
        return true;
    }
}

/// <summary>BCD 授权信封的规范负载（属性声明顺序即固定 JSON 字段顺序）。</summary>
/// <param name="SchemaVersion">负载版本。</param>
/// <param name="Action">固定动作标识。</param>
/// <param name="PlanSha256">绑定的计划内容哈希。</param>
/// <param name="JobId">绑定的作业标识。</param>
/// <param name="DiskNumber">目标磁盘序号。</param>
/// <param name="WindowsPartitionNumber">目标 Windows 分区号。</param>
/// <param name="EspPartitionNumber">ESP 分区号（Legacy 为 null）。</param>
/// <param name="BootMode">引导固件模式（auto/uefi/legacy）。</param>
/// <param name="Nonce">一次性随机 nonce（16 字节 Base64Url）。</param>
/// <param name="IssuedAtUtc">签发时间（UTC）。</param>
/// <param name="ExpiresAtUtc">失效时间（UTC，不超出签发 + 信任锚有效期上限）。</param>
/// <param name="KeyId">签名公钥 keyId（SHA256 小写十六进制）。</param>
public sealed record BcdApprovalPayload(
    int SchemaVersion,
    string Action,
    string PlanSha256,
    string JobId,
    int DiskNumber,
    int WindowsPartitionNumber,
    int? EspPartitionNumber,
    string BootMode,
    string Nonce,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string KeyId);

/// <summary>BCD 授权的计划绑定上下文（由计划重新计算，不信任信封自述值）。</summary>
/// <param name="PlanSha256">计划内容哈希。</param>
/// <param name="JobId">作业标识。</param>
/// <param name="DiskNumber">目标磁盘序号。</param>
/// <param name="WindowsPartitionNumber">目标 Windows 分区号。</param>
/// <param name="EspPartitionNumber">ESP 分区号（Legacy 为 null）。</param>
/// <param name="BootMode">引导固件模式。</param>
public sealed record BcdApprovalContext(
    string PlanSha256,
    string JobId,
    int DiskNumber,
    int WindowsPartitionNumber,
    int? EspPartitionNumber,
    BcdBootMode BootMode);

/// <summary>BCD 授权信封绑定的引导固件模式（与 Core 解耦的独立枚举）。</summary>
public enum BcdBootMode
{
    /// <summary>自动（PE 内探测）。</summary>
    Auto,

    /// <summary>UEFI。</summary>
    Uefi,

    /// <summary>Legacy/BIOS。</summary>
    Legacy
}

/// <summary>信封解析结果。</summary>
/// <param name="Valid">是否通过结构与字段约束校验。</param>
/// <param name="Payload">解析出的负载（失败为 null）。</param>
/// <param name="PayloadBytes">规范负载原始字节（失败为 null）。</param>
/// <param name="SignatureBytes">64 字节 P1363 签名（失败为 null）。</param>
/// <param name="Errors">错误列表。</param>
public sealed record BcdApprovalParseResult(
    bool Valid,
    BcdApprovalPayload? Payload,
    byte[]? PayloadBytes,
    byte[]? SignatureBytes,
    IReadOnlyList<string> Errors);

/// <summary>信封完整验签结果。</summary>
/// <param name="Valid">是否有效。</param>
/// <param name="Payload">负载（仅有效时非 null）。</param>
/// <param name="Errors">错误列表。</param>
public sealed record BcdApprovalVerification(
    bool Valid,
    BcdApprovalPayload? Payload,
    IReadOnlyList<string> Errors);
