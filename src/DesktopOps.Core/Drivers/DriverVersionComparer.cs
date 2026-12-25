using System.Globalization;

namespace DesktopOps.Core.Drivers;

/// <summary>驱动版本与日期比较；版本优先，版本相同再比较日期。</summary>
public static class DriverVersionComparer
{
    /// <summary>比较两个驱动版本。</summary>
    /// <param name="left">左侧版本。</param>
    /// <param name="right">右侧版本。</param>
    /// <returns>左侧较旧为负数，较新为正数，相同为 0。</returns>
    public static int Compare(DriverVersionInfo left, DriverVersionInfo right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        var versionCompare = CompareVersionText(left.Version, right.Version);
        if (versionCompare != 0)
        {
            return versionCompare;
        }

        var leftDate = ParseDate(left.DriverDate);
        var rightDate = ParseDate(right.DriverDate);
        if (leftDate is null && rightDate is null)
        {
            return 0;
        }

        if (leftDate is null)
        {
            return -1;
        }

        if (rightDate is null)
        {
            return 1;
        }

        return leftDate.Value.CompareTo(rightDate.Value);
    }

    /// <summary>比较版本号文本（支持 1-4 段数字，缺失段按 0 处理）。</summary>
    /// <param name="left">左侧版本文本。</param>
    /// <param name="right">右侧版本文本。</param>
    /// <returns>比较结果。</returns>
    public static int CompareVersionText(string? left, string? right)
    {
        var leftParts = ParseVersion(left);
        var rightParts = ParseVersion(right);
        for (var i = 0; i < 4; i++)
        {
            var compare = leftParts[i].CompareTo(rightParts[i]);
            if (compare != 0)
            {
                return compare;
            }
        }

        return 0;
    }

    /// <summary>候选版本是否严格新于基准版本。</summary>
    /// <param name="candidate">候选版本。</param>
    /// <param name="baseline">基准版本。</param>
    /// <returns>是否更新。</returns>
    public static bool IsNewer(DriverVersionInfo candidate, DriverVersionInfo baseline)
    {
        var hasCandidateVersion = !string.IsNullOrWhiteSpace(candidate.Version);
        var hasBaselineVersion = !string.IsNullOrWhiteSpace(baseline.Version);
        if (hasCandidateVersion && hasBaselineVersion)
        {
            var versionCompare = CompareVersionText(candidate.Version, baseline.Version);
            if (versionCompare != 0)
            {
                return versionCompare > 0;
            }
        }
        else if (hasCandidateVersion != hasBaselineVersion)
        {
            // 版本未知（如 Windows Update 条目）时不比较版本号，转用驱动日期判断。
            var dateOnlyCompare = CompareDate(candidate.DriverDate, baseline.DriverDate);
            return dateOnlyCompare > 0;
        }

        return CompareDate(candidate.DriverDate, baseline.DriverDate) > 0;
    }

    private static int CompareDate(string? left, string? right)
    {
        var leftDate = ParseDate(left);
        var rightDate = ParseDate(right);
        if (leftDate is null && rightDate is null)
        {
            return 0;
        }

        if (leftDate is null)
        {
            return -1;
        }

        if (rightDate is null)
        {
            return 1;
        }

        return leftDate.Value.CompareTo(rightDate.Value);
    }

    /// <summary>归一化前缀后再比较（版本数值优先，相同比日期，仍相同返回 0）。</summary>
    public static int CompareNormalized(
        DriverVersionInfo left,
        DriverVersionInfo right,
        IReadOnlyList<IReadOnlyList<string>>? prefixGroups = null)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        var leftVersion = DriverVersionNormalization.NormalizeVersionText(left.Version, prefixGroups);
        var rightVersion = DriverVersionNormalization.NormalizeVersionText(right.Version, prefixGroups);
        var versionCompare = CompareVersionText(leftVersion, rightVersion);
        if (versionCompare != 0)
        {
            return versionCompare;
        }

        return CompareDate(left.DriverDate, right.DriverDate);
    }

    /// <summary>归一化后候选是否严格新于基准。</summary>
    public static bool IsNewerNormalized(
        DriverVersionInfo candidate,
        DriverVersionInfo baseline,
        IReadOnlyList<IReadOnlyList<string>>? prefixGroups = null)
        => CompareNormalized(candidate, baseline, prefixGroups) > 0;

    /// <summary>解析驱动日期文本。</summary>
    /// <param name="text">日期文本（ISO 或常见本地格式）。</param>
    /// <returns>日期；无法解析时为 null。</returns>
    public static DateOnly? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return DateOnly.FromDateTime(parsed.UtcDateTime);
        }

        return DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateOnly)
            ? dateOnly
            : null;
    }

    private static int[] ParseVersion(string? text)
    {
        var result = new int[4];
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        var tokens = text.Trim().Split('.');
        for (var i = 0; i < result.Length && i < tokens.Length; i++)
        {
            var token = tokens[i].Trim();
            if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                result[i] = value;
            }
        }

        return result;
    }
}
