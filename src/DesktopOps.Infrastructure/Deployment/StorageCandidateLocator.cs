using System.Globalization;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>存储候选类型：盘符卷或 NTFS 挂载点（类 Linux 挂载目录）。</summary>
public enum StorageCandidateKind
{
    /// <summary>盘符卷（如 E:）。</summary>
    DriveLetter,

    /// <summary>NTFS 挂载点（如 C:\Mount\Data）。</summary>
    MountPoint
}

/// <summary>可存放部署缓存的存储候选。</summary>
/// <param name="Root">候选根（盘符根形如 E:，挂载点形如 C:\Mount\Data，均不含尾部分隔符）。</param>
/// <param name="FreeBytes">可用空间（字节；未知为 0）。</param>
/// <param name="Kind">候选类型。</param>
public sealed record StorageCandidate(string Root, long FreeBytes, StorageCandidateKind Kind);

/// <summary>
/// 存储候选定位：盘符卷 + NTFS 挂载点统一枚举（纯函数，供单测）。
/// 挂载点来自分区 AccessPaths（Get-Partition 采集），卷可用空间按卷 Path 关联。
/// </summary>
public static class StorageCandidateLocator
{
    /// <summary>卷 GUID 路径前缀（非用户可访问路径，不作为候选）。</summary>
    private const string VolumeGuidPrefix = @"\\?\volume{";

    /// <summary>从磁盘快照提取候选：盘符卷 + 挂载点，按可用空间降序。排除移动/USB 总线磁盘上的卷。</summary>
    /// <param name="snapshot">磁盘布局快照。</param>
    /// <returns>候选列表（同一路径只保留一条，按空间降序）。</returns>
    public static IReadOnlyList<StorageCandidate> FromSnapshot(EspProbeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var byRoot = new Dictionary<string, StorageCandidate>(StringComparer.OrdinalIgnoreCase);
        var removableDiskNumbers = new HashSet<int>();
        foreach (var disk in snapshot.Disks)
        {
            if (StorageBusProbe.IsRemovableBusType(disk.BusType))
            {
                removableDiskNumbers.Add(disk.Number);
            }
        }

        foreach (var volume in snapshot.Volumes)
        {
            var free = volume.SizeRemaining ?? 0;
            if (!string.IsNullOrWhiteSpace(volume.DriveLetter))
            {
                var letter = MediaStagingPlanner.NormalizeRoot(volume.DriveLetter);
                if (letter.Length > 0)
                {
                    AddCandidate(byRoot, new StorageCandidate(letter, free, StorageCandidateKind.DriveLetter));
                }
            }
        }

        foreach (var partition in snapshot.Partitions)
        {
            if (removableDiskNumbers.Contains(partition.DiskNumber))
            {
                continue;
            }

            var volume = DeployTargetPlanner.VolumeForPartition(snapshot, partition);
            if (volume is null)
            {
                continue;
            }

            var free = volume.SizeRemaining ?? 0;
            foreach (var accessPath in partition.AccessPaths)
            {
                var root = NormalizeMountPoint(accessPath);
                if (root.Length == 0)
                {
                    continue;
                }

                AddCandidate(byRoot, new StorageCandidate(root, free, StorageCandidateKind.MountPoint));
            }
        }

        var result = byRoot.Values
            .Where(candidate => !IsOnRemovableDisk(candidate.Root, snapshot, removableDiskNumbers))
            .OrderByDescending(item => item.FreeBytes)
            .ThenBy(item => item.Root, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return result;
    }

    /// <summary>枚举本机就绪盘符作为候选（不依赖 PowerShell；挂载点不可见时的兜底）。排除移动/USB 存储。</summary>
    /// <returns>候选列表（按可用空间降序）。</returns>
    public static IReadOnlyList<StorageCandidate> FromLogicalDrives()
    {
        var candidates = new List<StorageCandidate>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady)
                {
                    continue;
                }

                if (drive.DriveType is DriveType.CDRom or DriveType.Ram or DriveType.Network or DriveType.Removable)
                {
                    continue;
                }

                var root = MediaStagingPlanner.NormalizeRoot(drive.Name);
                if (root.Length == 0)
                {
                    continue;
                }

                if (StorageBusProbe.IsRemovableBus(root))
                {
                    continue;
                }

                candidates.Add(new StorageCandidate(root, drive.AvailableFreeSpace, StorageCandidateKind.DriveLetter));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return candidates
            .OrderByDescending(item => item.FreeBytes)
            .ThenBy(item => item.Root, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>排除目标分区根与源路径所在候选（同盘复制去重），保持空间降序。</summary>
    /// <param name="candidates">候选列表。</param>
    /// <param name="excludedRoots">需排除的根（目标分区根、源镜像根等）。</param>
    /// <returns>过滤后的候选。</returns>
    public static IReadOnlyList<StorageCandidate> Exclude(
        IEnumerable<StorageCandidate> candidates,
        IEnumerable<string> excludedRoots)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(excludedRoots);
        var excluded = excludedRoots
            .Select(MediaStagingPlanner.NormalizeCandidateRoot)
            .Where(root => root.Length > 0)
            .ToList();
        var result = new List<StorageCandidate>();
        foreach (var candidate in candidates)
        {
            var normalized = MediaStagingPlanner.NormalizeCandidateRoot(candidate.Root);
            if (normalized.Length == 0)
            {
                continue;
            }

            if (excluded.Any(entry =>
                    string.Equals(normalized, entry, StringComparison.OrdinalIgnoreCase)
                    || Covers(normalized, entry)))
            {
                continue; // 候选即被排除根，或被排除路径（如源镜像文件）落在该候选卷上。
            }

            result.Add(candidate);
        }

        return result;
    }

    /// <summary>判断候选是否承载某路径（源镜像落在该候选卷内即命中）。</summary>
    /// <param name="candidateRoot">候选根（盘符根或挂载点）。</param>
    /// <param name="path">待判断路径（绝对路径）。</param>
    /// <returns>路径位于候选卷内时返回 true。</returns>
    public static bool Covers(string candidateRoot, string path)
    {
        var root = MediaStagingPlanner.NormalizeCandidateRoot(candidateRoot);
        if (root.Length == 0 || string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var full = MediaStagingPlanner.NormalizeCandidateRoot(path);
        if (full.Length == 0)
        {
            return false;
        }

        // 盘符根：按盘符比较；挂载点：按路径前缀（目录边界）比较。
        if (root.Length == 2 && root[1] == ':')
        {
            return Path.GetPathRoot(full) is string pathRoot
                && string.Equals(pathRoot.TrimEnd('\\'), root, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(root + '\\', StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>判断盘符根候选是否位于移动/USB 总线磁盘上（通过分区→磁盘关联）。</summary>
    private static bool IsOnRemovableDisk(string root, EspProbeSnapshot snapshot, HashSet<int> removableDiskNumbers)
    {
        if (removableDiskNumbers.Count == 0 || root.Length != 2 || root[1] != ':')
        {
            return false;
        }

        var letter = root[0];
        foreach (var partition in snapshot.Partitions)
        {
            if (!removableDiskNumbers.Contains(partition.DiskNumber))
            {
                continue;
            }

            var volume = DeployTargetPlanner.VolumeForPartition(snapshot, partition);
            if (volume is not null
                && string.Equals(volume.DriveLetter?.TrimEnd(':'), letter.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>归一化 AccessPath 为挂载点候选根；盘符根与卷 GUID 路径返回空串（另有归类）。</summary>
    private static string NormalizeMountPoint(string? accessPath)
    {
        if (string.IsNullOrWhiteSpace(accessPath))
        {
            return string.Empty;
        }

        var text = accessPath.Trim();
        if (text.StartsWith(VolumeGuidPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        text = text.TrimEnd('\\', '/');
        if (text.Length == 2 && text[1] == ':' && char.IsAsciiLetter(text[0]))
        {
            return string.Empty; // 盘符根：已由卷表 DriveLetter 归类。
        }

        // 挂载点必须是「盘符 + 至少一级子目录」的绝对路径。
        var root = Path.GetPathRoot(text);
        if (string.IsNullOrWhiteSpace(root) || text.Length <= root.Length + 1)
        {
            return string.Empty;
        }

        return text.StartsWith(@"\\\?", StringComparison.OrdinalIgnoreCase) ? string.Empty : text;
    }

    private static void AddCandidate(
        Dictionary<string, StorageCandidate> byRoot,
        StorageCandidate candidate)
    {
        if (byRoot.TryGetValue(candidate.Root, out var existing))
        {
            byRoot[candidate.Root] = existing with { FreeBytes = Math.Max(existing.FreeBytes, candidate.FreeBytes) };
            return;
        }

        byRoot[candidate.Root] = candidate;
    }

    /// <summary>格式化空间用于提示文案。</summary>
    /// <param name="bytes">字节数。</param>
    /// <returns>GB 文本。</returns>
    public static string FormatGb(long bytes)
        => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024d * 1024 * 1024):F1} GB");
}
