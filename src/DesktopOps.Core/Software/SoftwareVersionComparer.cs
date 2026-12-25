using System.Text.RegularExpressions;

namespace DesktopOps.Core.Software;

/// <summary>软件版本比较（用于判断是否存在可用更新）。</summary>
public static class SoftwareVersionComparer
{
    private static readonly Regex NumberRegex = new(@"\d+", RegexOptions.Compiled);

    /// <summary>判断本机版本是否低于最新版本（存在更新）。</summary>
    public static bool IsUpgradeAvailable(string? installedVersion, string? latestVersion)
    {
        if (string.IsNullOrWhiteSpace(installedVersion) || string.IsNullOrWhiteSpace(latestVersion))
        {
            return false;
        }

        var installed = installedVersion.Trim().TrimStart('v', 'V');
        var latest = latestVersion.Trim().TrimStart('v', 'V');
        if (latest.Contains("latest", StringComparison.OrdinalIgnoreCase) || latest.Contains("最新", StringComparison.Ordinal))
        {
            return false;
        }

        if (string.Equals(installed, latest, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var installedParts = ParseParts(installed);
        var latestParts = ParseParts(latest);
        if (installedParts.Count == 0 || latestParts.Count == 0)
        {
            return !string.Equals(installed, latest, StringComparison.OrdinalIgnoreCase);
        }

        var latestHasWildcard = latest.Contains('x', StringComparison.OrdinalIgnoreCase) || latest.Contains('*');
        var wildcardIndex = latestHasWildcard ? latestParts.Count : -1;
        var count = Math.Max(installedParts.Count, latestParts.Count);
        for (var index = 0; index < count; index++)
        {
            if (latestHasWildcard && index >= wildcardIndex)
            {
                return false;
            }

            var left = index < installedParts.Count ? installedParts[index] : 0;
            var right = index < latestParts.Count ? latestParts[index] : 0;
            if (left < right)
            {
                return true;
            }

            if (left > right)
            {
                return false;
            }
        }

        return false;
    }

    private static List<int> ParseParts(string value)
    {
        var parts = new List<int>();
        foreach (Match match in NumberRegex.Matches(value))
        {
            if (int.TryParse(match.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number))
            {
                parts.Add(number);
            }
        }

        return parts;
    }
}
