namespace DesktopOps.Core.Drivers;

/// <summary>驱动版本前缀归一化：处理同一驱动在不同接口中呈现不同主版本前缀的情形。</summary>
public static class DriverVersionNormalization
{
    /// <summary>默认等价前缀组：组内任一前缀开头视为等价（归一化为组内首项），仅匹配开头两段。</summary>
    public static readonly IReadOnlyList<IReadOnlyList<string>> DefaultPrefixGroups =
    [
        ["10.0", "15"]
    ];

    /// <summary>按等价前缀组归一化版本号文本（仅改前缀，后续段与段序保持数值可比）。</summary>
    /// <param name="version">原始版本文本。</param>
    /// <param name="prefixGroups">等价前缀组（可选；null 使用默认组）。</param>
    /// <returns>归一化后的四段版本文本。</returns>
    public static string NormalizeVersionText(
        string? version,
        IReadOnlyList<IReadOnlyList<string>>? prefixGroups = null)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return string.Empty;
        }

        var trimmed = version.Trim().TrimStart('v', 'V');
        var tokens = trimmed.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var groups = prefixGroups ?? DefaultPrefixGroups;

        foreach (var group in groups)
        {
            if (group.Count == 0)
            {
                continue;
            }

            var canonical = group[0];
            foreach (var alias in group)
            {
                if (alias.Length == 0 || !StartsWithPrefix(tokens, alias))
                {
                    continue;
                }

                var aliasSegments = alias.Split('.').Length;
                var remainder = tokens.Skip(aliasSegments).ToList();
                var canonicalSegments = canonical.Split('.').ToList();
                canonicalSegments.AddRange(remainder);
                return PadFour(canonicalSegments);
            }
        }

        return PadFour(tokens);
    }

    private static bool StartsWithPrefix(string[] tokens, string prefix)
    {
        var parts = prefix.Split('.');
        if (tokens.Length < parts.Length)
        {
            return false;
        }

        for (var i = 0; i < parts.Length; i++)
        {
            if (!string.Equals(tokens[i], parts[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static string PadFour(IReadOnlyList<string> segments)
    {
        var numbers = new long[4];
        for (var i = 0; i < 4 && i < segments.Count; i++)
        {
            if (long.TryParse(segments[i], out var value) && value >= 0)
            {
                numbers[i] = value;
            }
        }

        return string.Join('.', numbers);
    }
}
