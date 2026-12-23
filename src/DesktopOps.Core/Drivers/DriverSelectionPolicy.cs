namespace DesktopOps.Core.Drivers;

/// <summary>驱动版本选择：有更新的有效候选时选新版，否则回退备份。</summary>
public static class DriverSelectionPolicy
{
    /// <summary>执行驱动选择。</summary>
    /// <param name="request">候选集合与目标架构。</param>
    /// <returns>每个硬件 ID 的选择结果。</returns>
    public static IReadOnlyList<DriverSelectionDecision> Select(DriverSelectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var decisions = new List<DriverSelectionDecision>();
        foreach (var backup in request.BackupCandidates)
        {
            var baseline = new DriverVersionInfo(backup.Version, backup.DriverDate);
            var validNewer = request.NewerCandidates
                .Where(candidate => IsUsable(candidate, backup.HardwareIds, request.TargetArchitecture))
                .Where(candidate => DriverVersionComparer.IsNewer(
                    new DriverVersionInfo(candidate.Version, candidate.DriverDate),
                    baseline))
                .OrderByDescending(candidate => candidate, DriverCandidateVersionComparer.Instance)
                .ToList();

            var rejected = request.NewerCandidates
                .Where(candidate => SharesHardwareId(candidate, backup.HardwareIds))
                .Where(candidate => !validNewer.Contains(candidate))
                .ToList();

            if (validNewer.Count > 0)
            {
                var chosen = validNewer[0];
                decisions.Add(new DriverSelectionDecision(
                    backup.HardwareIds.Count > 0 ? backup.HardwareIds[0] : string.Empty,
                    chosen.Source,
                    chosen.InfName,
                    chosen.Version,
                    "存在更新且有效的新版驱动：使用新版",
                    rejected));
            }
            else
            {
                decisions.Add(new DriverSelectionDecision(
                    backup.HardwareIds.Count > 0 ? backup.HardwareIds[0] : string.Empty,
                    DriverPackageSource.Backup,
                    backup.InfName,
                    backup.Version,
                    rejected.Count > 0
                        ? "新版候选未通过校验或版本不高于备份：回退备份"
                        : "无新版候选：使用备份",
                    rejected));
            }
        }

        return decisions;
    }

    private static bool IsUsable(
        DriverCandidate candidate,
        IReadOnlyList<string> harvestHardwareIds,
        string? targetArchitecture)
    {
        if (!candidate.IsSigned || string.IsNullOrWhiteSpace(candidate.InfName))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(targetArchitecture)
            && !string.IsNullOrWhiteSpace(candidate.Architecture)
            && !string.Equals(candidate.Architecture, targetArchitecture, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return SharesHardwareId(candidate, harvestHardwareIds);
    }

    private static bool SharesHardwareId(
        DriverCandidate candidate,
        IReadOnlyList<string> hardwareIds)
    {
        if (candidate.HardwareIds.Count == 0 || hardwareIds.Count == 0)
        {
            return false;
        }

        foreach (var candidateId in candidate.HardwareIds)
        {
            foreach (var hardwareId in hardwareIds)
            {
                if (!string.IsNullOrWhiteSpace(hardwareId)
                    && string.Equals(candidateId, hardwareId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private sealed class DriverCandidateVersionComparer : IComparer<DriverCandidate>
    {
        public static DriverCandidateVersionComparer Instance { get; } = new();

        public int Compare(DriverCandidate? x, DriverCandidate? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null)
            {
                return -1;
            }

            if (y is null)
            {
                return 1;
            }

            return DriverVersionComparer.Compare(
                new DriverVersionInfo(x.Version, x.DriverDate),
                new DriverVersionInfo(y.Version, y.DriverDate));
        }
    }
}
