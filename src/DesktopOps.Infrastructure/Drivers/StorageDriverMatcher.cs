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

    /// <summary>
    /// 双模式预注入匹配：从驱动备份中挑选阵列类（Intel RST/VMD、AMD RAID）驱动包，
    /// 使新系统同时具备 AHCI/NVMe 与阵列两套存储驱动，BIOS 被误改回阵列模式也不会蓝屏（INACCESSIBLE_BOOT_DEVICE）。
    /// 命中依据为清单 rules[].packageContains（匹配包的设备名/INF 名），不参与控制器模式识别。
    /// </summary>
    /// <param name="rules">存储控制器规则（含 packageContains 令牌）。</param>
    /// <param name="packages">驱动备份包列表。</param>
    /// <returns>命中的备份导出目录（去重、按路径排序）。</returns>
    public static List<string> FindArrayModeDriverDirectories(
        IReadOnlyList<StorageControllerRule> rules,
        IReadOnlyList<DriverPackageRecord> packages)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(packages);
        var tokens = rules
            .Where(rule => rule.Kind is StorageControllerKind.IntelVmd or StorageControllerKind.AmdRaid)
            .SelectMany(rule => rule.PackageContains ?? [])
            .Where(token => !string.IsNullOrWhiteSpace(token))
            .Select(token => token.Trim())
            .ToList();
        if (tokens.Count == 0)
        {
            return [];
        }

        return packages
            .Where(package => package.DeviceNames.Concat([package.InfName])
                .Any(text => tokens.Any(token => text.Contains(token, StringComparison.OrdinalIgnoreCase))))
            .Select(package => package.ExportDirectory)
            .Where(directory => !string.IsNullOrWhiteSpace(directory))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(directory => directory, StringComparer.OrdinalIgnoreCase)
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
