using System.Globalization;
using System.Text.RegularExpressions;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>diskpart 布局复测输出解析：中英双语回显，解析失败一律 fail-closed。</summary>
public static partial class EspLayoutVerifier
{
    /// <summary>校验输出确认了 磁盘/Windows 分区/ESP 分区 三个选择回显。</summary>
    /// <param name="output">diskpart 标准输出。</param>
    /// <param name="diskNumber">期望磁盘序号。</param>
    /// <param name="windowsPartition">期望 Windows 分区号。</param>
    /// <param name="espPartition">期望 ESP 分区号。</param>
    /// <returns>是否全部确认。</returns>
    public static bool Verify(string output, int diskNumber, int windowsPartition, int espPartition)
        => VerifyCore(output, diskNumber, windowsPartition, espPartition);

    /// <summary>校验输出确认了 磁盘/Windows 分区 两个选择回显（Legacy/MBR 无 ESP）。</summary>
    /// <param name="output">diskpart 标准输出。</param>
    /// <param name="diskNumber">期望磁盘序号。</param>
    /// <param name="windowsPartition">期望 Windows 分区号。</param>
    /// <returns>是否全部确认。</returns>
    public static bool Verify(string output, int diskNumber, int windowsPartition)
        => VerifyCore(output, diskNumber, windowsPartition, espPartition: null);

    private static bool VerifyCore(string output, int diskNumber, int windowsPartition, int? espPartition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(output);
        var disks = DiskSelectedRegex().Matches(output)
            .Select(match => ParseNumber(match.Groups[1].Value))
            .ToHashSet();
        var partitions = PartitionSelectedRegex().Matches(output)
            .Select(match => ParseNumber(match.Groups[1].Value))
            .ToHashSet();
        return disks.Contains(diskNumber)
            && partitions.Contains(windowsPartition)
            && (espPartition is null || partitions.Contains(espPartition.Value));
    }

    private static int ParseNumber(string text)
        => int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"(?:Disk|磁盘)\s+(\d+)\s+(?:is now the selected disk|现在是所选磁盘)", RegexOptions.IgnoreCase)]
    private static partial Regex DiskSelectedRegex();

    [GeneratedRegex(@"(?:Partition|分区)\s+(\d+)\s+(?:is now the selected partition|现在是所选分区)", RegexOptions.IgnoreCase)]
    private static partial Regex PartitionSelectedRegex();
}
