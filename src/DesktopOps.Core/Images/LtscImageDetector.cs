namespace DesktopOps.Core.Images;

/// <summary>
/// Windows LTSC / LTSB 长期服务版镜像识别：这类版本不预装商店与 AppX 应用，无需执行预装 AppX 扫描。
/// 识别依据：版本类别 Edition（EnterpriseS / IoTEnterpriseS 及其 N 变体），或名称/描述中的 LTSC、LTSB、“长期服务版”。
/// </summary>
public static class LtscImageDetector
{
    private static readonly string[] NameKeywords = ["LTSC", "LTSB", "长期服务版", "长期服务"];

    /// <summary>判断名称或版本类别是否属于 LTSC / LTSB 长期服务版。</summary>
    /// <param name="name">索引名称或描述。</param>
    /// <param name="editionId">版本类别（如 “EnterpriseS”“IoTEnterpriseS”）。</param>
    /// <returns>是否为长期服务版。</returns>
    public static bool IsLtscName(string? name, string? editionId = null)
    {
        if (!string.IsNullOrWhiteSpace(editionId))
        {
            var trimmed = editionId.Trim();
            if (trimmed.StartsWith("EnterpriseS", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("IoTEnterpriseS", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return NameKeywords.Any(keyword => name.Contains(keyword, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>判断单个镜像索引是否属于 LTSC / LTSB 长期服务版。</summary>
    /// <param name="index">镜像索引。</param>
    /// <returns>是否为长期服务版。</returns>
    public static bool IsLtscIndex(ImageIndexInfo? index)
    {
        if (index is null)
        {
            return false;
        }

        return IsLtscName(index.Name, index.Edition) || IsLtscName(index.Description, index.Edition);
    }

    /// <summary>索引列表中是否包含 LTSC / LTSB 长期服务版。</summary>
    /// <param name="indexes">镜像索引列表。</param>
    /// <returns>是否包含长期服务版。</returns>
    public static bool ContainsLtsc(IEnumerable<ImageIndexInfo> indexes)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        return indexes.Any(IsLtscIndex);
    }

    /// <summary>
    /// 在 LTSC 镜像中选择默认的“企业版 LTSC”索引：优先非 IoT 的企业版（Edition 以 EnterpriseS 开头或名称不含 IoT）。
    /// </summary>
    /// <param name="indexes">镜像索引列表。</param>
    /// <returns>首选索引；没有 LTSC 索引时返回 null。</returns>
    public static ImageIndexInfo? SelectPreferredLtsc(IEnumerable<ImageIndexInfo> indexes)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        var ltsc = indexes.Where(IsLtscIndex).ToList();
        if (ltsc.Count == 0)
        {
            return null;
        }

        var enterprise = ltsc.FirstOrDefault(index => !IsIotLtsc(index));
        return enterprise ?? ltsc[0];
    }

    private static bool IsIotLtsc(ImageIndexInfo index)
        => (index.Edition?.Trim().StartsWith("IoT", StringComparison.OrdinalIgnoreCase) ?? false)
            || (index.Name?.Contains("IoT", StringComparison.OrdinalIgnoreCase) ?? false)
            || (index.Description?.Contains("IoT", StringComparison.OrdinalIgnoreCase) ?? false);
}
