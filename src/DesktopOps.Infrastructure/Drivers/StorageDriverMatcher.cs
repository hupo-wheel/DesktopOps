using System.Text.RegularExpressions;
using DesktopOps.Core.Drivers;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>PE 阵列驱动精确匹配：按命中控制器的 PCI VEN+DEV 精确配对，避免把同厂商声卡/网卡/蓝牙选入 PE 注入集。</summary>
public static partial class StorageDriverMatcher
{
    public static List<string> FindMatchingDirectories(
        StorageControllerInfo storage,
        IReadOnlyList<DriverPackageRecord> packages)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(packages);
        if (!storage.RequiresDriverInjection)
        {
            return [];
        }

        var instanceIds = storage.MatchedInstanceIds.Count > 0
            ? storage.MatchedInstanceIds
            : string.IsNullOrWhiteSpace(storage.EvidenceDeviceId) ? [] : [storage.EvidenceDeviceId];
        var pairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in instanceIds)
        {
            foreach (var pair in ExtractPairs(id))
            {
                pairs.Add(pair);
            }
        }

        if (pairs.Count == 0)
        {
            return [];
        }

        return packages
            .Where(package => package.HardwareIds.Any(hid => ExtractPairs(hid).Any(pairs.Contains)))
            .Select(package => package.ExportDirectory)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static IEnumerable<string> ExtractPairs(string hardwareId)
    {
        if (string.IsNullOrWhiteSpace(hardwareId))
        {
            yield break;
        }

        var ven = VenRegex().Match(hardwareId);
        var dev = DevRegex().Match(hardwareId);
        if (ven.Success && dev.Success)
        {
            yield return ven.Value.ToUpperInvariant() + "&" + dev.Value.ToUpperInvariant();
        }
    }

    [GeneratedRegex(@"VEN_[0-9A-Fa-f]{4}", RegexOptions.CultureInvariant)]
    private static partial Regex VenRegex();

    [GeneratedRegex(@"DEV_[0-9A-Fa-f]{4}", RegexOptions.CultureInvariant)]
    private static partial Regex DevRegex();
}
