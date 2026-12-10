using System.Globalization;
using System.Text.RegularExpressions;

namespace DesktopOps.Core.Deployment;

/// <summary>破坏性部署的确认串构造与校验；方案 R 主确认串与 BCD 覆盖确认串严格分离。</summary>
public static partial class DeployConfirmTokens
{
    /// <summary>BCD 覆盖风险的独立确认串（与方案 R 主确认串双要素分离）。</summary>
    public const string BcdOverwriteToken = "BCD-OVERWRITE-OK";

    /// <summary>方案 R 主确认串格式（文档用）。</summary>
    public const string RTokenFormat = "DEPLOY-R-<disk>-<partition>-<labelOrSnLast4>-<capacityGB>";

    private const long BytesPerGb = 1024L * 1024L * 1024L;

    /// <summary>构造方案 R 四要素主确认串：DEPLOY-R-&lt;磁盘序号&gt;-&lt;分区号&gt;-&lt;卷标或SN后4位&gt;-&lt;目标分区容量GB&gt;。</summary>
    /// <param name="diskNumber">目标磁盘序号。</param>
    /// <param name="partitionNumber">目标 Windows 分区号。</param>
    /// <param name="discriminator">卷标；卷标不可用时使用序列号后 4 位。</param>
    /// <param name="capacityBytes">目标分区容量（字节）。</param>
    /// <returns>确认串。</returns>
    public static string BuildRToken(
        int diskNumber,
        int partitionNumber,
        string discriminator,
        long capacityBytes)
    {
        if (diskNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(diskNumber), "磁盘序号不能为负数。");
        }

        if (partitionNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(partitionNumber), "分区号必须大于等于 1。");
        }

        if (capacityBytes < BytesPerGb)
        {
            throw new ArgumentOutOfRangeException(nameof(capacityBytes), "目标分区容量不足 1 GB。");
        }

        var text = discriminator?.Trim() ?? string.Empty;
        if (!DiscriminatorRegex().IsMatch(text))
        {
            throw new ArgumentException(
                "卷标/SN 判别串只能包含字母、数字、点、下划线或中日韩字符，长度 1-32，且不得包含空格或短横线（确认串四要素不允许歧义）。",
                nameof(discriminator));
        }

        var capacityGb = capacityBytes / BytesPerGb;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"DEPLOY-R-{diskNumber}-{partitionNumber}-{text}-{capacityGb}");
    }

    /// <summary>校验用户输入是否与期望的方案 R 主确认串完全一致。</summary>
    /// <param name="input">用户输入。</param>
    /// <param name="expected">期望确认串。</param>
    /// <returns>是否一致。</returns>
    public static bool MatchesRToken(string? input, string expected)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expected);
        return !string.IsNullOrWhiteSpace(input)
            && string.Equals(input.Trim(), expected, StringComparison.Ordinal);
    }

    /// <summary>校验用户输入是否为独立的 BCD 覆盖确认串。</summary>
    /// <param name="input">用户输入。</param>
    /// <returns>是否一致。</returns>
    public static bool MatchesBcdOverwrite(string? input)
        => string.Equals(input?.Trim(), BcdOverwriteToken, StringComparison.Ordinal);

    /// <summary>把卷标规整为四要素判别串：仅保留字母、数字、点、下划线与中日韩字符；空结果回退为 WINDOWS。</summary>
    /// <param name="label">卷标（可为 null）。</param>
    /// <returns>判别串。</returns>
    public static string SanitizeDiscriminator(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return "WINDOWS";
        }

        var characters = label.Trim()
            .Where(character => char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_'
                || (character >= '\u4e00' && character <= '\u9fff'))
            .ToArray();
        return characters.Length == 0 ? "WINDOWS" : new string(characters);
    }

    [GeneratedRegex(@"^[A-Za-z0-9._\u4e00-\u9fff]{1,32}$")]
    private static partial Regex DiscriminatorRegex();
}
