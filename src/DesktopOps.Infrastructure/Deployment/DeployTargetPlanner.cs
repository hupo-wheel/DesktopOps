using System.Globalization;
using DesktopOps.Core.Deployment;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>分区尺寸下限（来自 manifests/p4c/deploy.yaml 的 partitioning 段）。</summary>
/// <param name="WindowsMinimumSizeGb">Windows 分区最小容量（GB）。</param>
/// <param name="EspMinimumSizeMb">ESP 最小容量（MB）。</param>
/// <param name="RecoveryMinimumSizeMb">恢复分区最小容量（MB）。</param>
/// <param name="RecoveryMinimumFreeMb">恢复分区最小可用空间（MB）。</param>
public sealed record DeployTargetLimits(
    int WindowsMinimumSizeGb,
    int EspMinimumSizeMb,
    int RecoveryMinimumSizeMb,
    int RecoveryMinimumFreeMb)
{
    /// <summary>Windows 分区最小容量（字节）。</summary>
    public long WindowsMinimumBytes => WindowsMinimumSizeGb * 1024L * 1024 * 1024;

    /// <summary>ESP 最小容量（字节）。</summary>
    public long EspMinimumBytes => EspMinimumSizeMb * 1024L * 1024;

    /// <summary>恢复分区最小容量（字节）。</summary>
    public long RecoveryMinimumSizeBytes => RecoveryMinimumSizeMb * 1024L * 1024;

    /// <summary>恢复分区最小可用空间（字节）。</summary>
    public long RecoveryMinimumFreeBytes => RecoveryMinimumFreeMb * 1024L * 1024;
}

/// <summary>用户在"目标与分区"步骤的选择。</summary>
/// <param name="DiskNumber">目标磁盘序号。</param>
/// <param name="WindowsPartitionNumber">Windows 安装分区号。</param>
/// <param name="EspDiskNumber">ESP 磁盘序号（可选；缺省时按唯一候选自动采用）。</param>
/// <param name="EspPartitionNumber">ESP 分区号（可选；多候选时必须显式指定）。</param>
public sealed record DeployTargetSelection(
    int DiskNumber,
    int WindowsPartitionNumber,
    int? EspDiskNumber = null,
    int? EspPartitionNumber = null);

/// <summary>目标预检问题项（阻断或警告）。</summary>
/// <param name="Blocking">是否阻断。</param>
/// <param name="Message">说明。</param>
public sealed record DeployTargetIssue(bool Blocking, string Message);

/// <summary>目标与分区预检结果；权威评估仍为 CLI deploy --plan，本结果只服务向导界面。</summary>
/// <param name="Ready">无阻断项。</param>
/// <param name="Disk">目标磁盘。</param>
/// <param name="WindowsPartition">Windows 安装分区。</param>
/// <param name="WindowsVolume">Windows 分区对应卷。</param>
/// <param name="Esp">ESP 决策结果。</param>
/// <param name="MsrPresent">目标磁盘存在 MSR。</param>
/// <param name="RecoveryPresent">目标磁盘存在恢复分区。</param>
/// <param name="RecoveryAdjacent">恢复分区紧邻 Windows 分区。</param>
/// <param name="ConfirmTokenSample">方案 R 主确认串样例。</param>
/// <param name="DiskpartPreview">方案 R diskpart 模板渲染预览。</param>
/// <param name="Issues">阻断与警告列表。</param>
public sealed record DeployTargetPlan(
    bool Ready,
    ProbeDisk? Disk,
    ProbePartition? WindowsPartition,
    ProbeVolume? WindowsVolume,
    EspSelectionResult? Esp,
    bool MsrPresent,
    bool RecoveryPresent,
    bool RecoveryAdjacent,
    string? ConfirmTokenSample,
    string? DiskpartPreview,
    IReadOnlyList<DeployTargetIssue> Issues)
{
    /// <summary>阻断项文本。</summary>
    public IReadOnlyList<string> BlockedReasons
        => Issues.Where(issue => issue.Blocking).Select(issue => issue.Message).ToArray();

    /// <summary>警告项文本。</summary>
    public IReadOnlyList<string> Warnings
        => Issues.Where(issue => !issue.Blocking).Select(issue => issue.Message).ToArray();
}

/// <summary>目标与分区预检：方案 R（UEFI + GPT + 安全 ESP）；只读快照驱动、零写盘。</summary>
public static class DeployTargetPlanner
{
    private const long BytesPerGb = 1024L * 1024 * 1024;
    private const long BytesPerMb = 1024L * 1024;

    /// <summary>可选 Windows 安装分区（排除 ESP/MSR/恢复分区）。</summary>
    /// <param name="snapshot">探测快照。</param>
    /// <param name="diskNumber">磁盘序号。</param>
    /// <returns>分区列表。</returns>
    public static IReadOnlyList<ProbePartition> WindowsCandidates(EspProbeSnapshot snapshot, int diskNumber)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.Partitions
            .Where(partition => partition.DiskNumber == diskNumber && !IsSystemGptPartition(partition.GptType))
            .ToArray();
    }

    /// <summary>查找分区对应卷（按 AccessPaths 与卷 Path 匹配）。</summary>
    /// <param name="snapshot">探测快照。</param>
    /// <param name="partition">分区。</param>
    /// <returns>卷；未找到时为 null。</returns>
    public static ProbeVolume? VolumeForPartition(EspProbeSnapshot snapshot, ProbePartition partition)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(partition);
        foreach (var accessPath in partition.AccessPaths)
        {
            var normalized = accessPath.TrimEnd('\\');
            var volume = snapshot.Volumes.FirstOrDefault(item =>
                string.Equals(item.Path?.TrimEnd('\\'), normalized, StringComparison.OrdinalIgnoreCase));
            if (volume is not null)
            {
                return volume;
            }
        }

        return null;
    }

    /// <summary>当前系统卷（SystemDrive 匹配）。</summary>
    /// <param name="snapshot">探测快照。</param>
    /// <returns>卷；未找到时为 null。</returns>
    public static ProbeVolume? SystemVolume(EspProbeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var systemDrive = (snapshot.SystemDrive ?? "C:").TrimEnd(':');
        return snapshot.Volumes.FirstOrDefault(volume =>
            string.Equals(volume.DriveLetter, systemDrive, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>当前系统卷所在分区。</summary>
    /// <param name="snapshot">探测快照。</param>
    /// <returns>分区；未找到时为 null。</returns>
    public static ProbePartition? SystemPartition(EspProbeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var volume = SystemVolume(snapshot);
        return volume is null ? null : PartitionForVolume(snapshot, volume);
    }

    /// <summary>指定磁盘上的 ESP 候选。</summary>
    /// <param name="snapshot">探测快照。</param>
    /// <param name="diskNumber">磁盘序号。</param>
    /// <returns>候选列表。</returns>
    public static IReadOnlyList<EspCandidate> EspCandidatesFor(EspProbeSnapshot snapshot, int diskNumber)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.EspCandidates.Where(item => item.DiskNumber == diskNumber).ToArray();
    }

    /// <summary>评估目标与分区选择（方案 R 语义）；不执行任何写操作。</summary>
    /// <param name="snapshot">探测快照（null 表示尚未探测）。</param>
    /// <param name="limits">清单尺寸下限。</param>
    /// <param name="selection">用户选择（null 表示尚未选择）。</param>
    /// <param name="diskpartTemplate">方案 R diskpart 模板文本（可为 null，此时不渲染预览）。</param>
    /// <returns>预检结果。</returns>
    public static DeployTargetPlan Evaluate(
        EspProbeSnapshot? snapshot,
        DeployTargetLimits limits,
        DeployTargetSelection? selection,
        string? diskpartTemplate)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var issues = new List<DeployTargetIssue>();

        if (snapshot is null)
        {
            AddBlocked(issues, "尚未完成本机磁盘探测：请先点击“探测本机磁盘”。");
            return Empty(issues);
        }

        if (selection is null)
        {
            AddBlocked(issues, "尚未选择目标磁盘与安装分区。");
            return Empty(issues);
        }

        var disk = snapshot.Disks.FirstOrDefault(item => item.Number == selection.DiskNumber);
        if (disk is null)
        {
            AddBlocked(issues, string.Create(
                CultureInfo.InvariantCulture,
                $"磁盘 {selection.DiskNumber} 不存在。"));
            return Empty(issues);
        }

        var isGpt = string.Equals(disk.PartitionStyle, "GPT", StringComparison.OrdinalIgnoreCase);
        var isUefi = string.Equals(snapshot.FirmwareType, "UEFI", StringComparison.OrdinalIgnoreCase)
            || (string.IsNullOrWhiteSpace(snapshot.FirmwareType) && isGpt);
        if (!isUefi || !isGpt)
        {
            AddBlocked(issues, $"目标磁盘必须为 GPT 且系统以 UEFI 启动（当前固件 {(string.IsNullOrWhiteSpace(snapshot.FirmwareType) ? "未知" : snapshot.FirmwareType)}、分区表 {(disk.PartitionStyle ?? "未知")}）；本批次仅支持方案 R。");
        }

        if (disk.IsReadOnly == true)
        {
            AddBlocked(issues, "目标磁盘为只读，无法部署。");
        }

        var windowsPartition = snapshot.Partitions.FirstOrDefault(item =>
            item.DiskNumber == selection.DiskNumber && item.PartitionNumber == selection.WindowsPartitionNumber);
        ProbeVolume? windowsVolume = null;
        if (windowsPartition is null)
        {
            AddBlocked(issues, string.Create(
                CultureInfo.InvariantCulture,
                $"磁盘 {selection.DiskNumber} 上不存在分区 {selection.WindowsPartitionNumber}。"));
        }
        else if (IsSystemGptPartition(windowsPartition.GptType))
        {
            AddBlocked(issues, string.Create(
                CultureInfo.InvariantCulture,
                $"分区 {windowsPartition.PartitionNumber} 是系统/保留分区（ESP/MSR/恢复），不能作为 Windows 安装分区。"));
            windowsPartition = null;
        }
        else
        {
            windowsVolume = VolumeForPartition(snapshot, windowsPartition);
            if (windowsVolume is null)
            {
                AddBlocked(issues, string.Create(
                    CultureInfo.InvariantCulture,
                    $"分区 {windowsPartition.PartitionNumber} 未关联卷（未格式化或无访问路径），无法生成确认串。"));
                windowsPartition = null;
            }
            else
            {
                if (!string.Equals(windowsVolume.FileSystemType, "NTFS", StringComparison.OrdinalIgnoreCase))
                {
                    AddWarning(issues, string.Create(
                        CultureInfo.InvariantCulture,
                        $"分区文件系统为 {windowsVolume.FileSystemType ?? "未知"}（预期 NTFS），执行前计划会复核。"));
                }

                var capacity = windowsPartition.Size ?? windowsVolume.Size ?? 0;
                if (capacity < limits.WindowsMinimumBytes)
                {
                    AddBlocked(issues, string.Create(
                        CultureInfo.InvariantCulture,
                        $"Windows 分区容量 {FormatGb(capacity)} 低于清单下限 {limits.WindowsMinimumSizeGb} GB。"));
                }
            }
        }

        var espIssuesBefore = issues.Count;
        var esp = EvaluateEsp(snapshot, selection, windowsPartition, limits, issues);

        var diskPartitions = snapshot.Partitions
            .Where(item => item.DiskNumber == selection.DiskNumber)
            .ToArray();
        var msrPresent = diskPartitions.Any(item => GptPartitionTypes.Matches(item.GptType, GptPartitionTypes.Msr));
        if (!msrPresent)
        {
            AddWarning(issues, "未发现 MSR 分区：保留布局（方案 R）假设不成立，建议人工确认。");
        }

        var recoveryPartition = diskPartitions.FirstOrDefault(item =>
            GptPartitionTypes.Matches(item.GptType, GptPartitionTypes.Recovery));
        var recoveryPresent = recoveryPartition is not null;
        var recoveryAdjacent = recoveryPartition is not null
            && windowsPartition is not null
            && recoveryPartition.PartitionNumber == windowsPartition.PartitionNumber + 1;
        if (!recoveryPresent)
        {
            AddWarning(issues, "未发现恢复分区：WinRE 需后续人工处理。");
        }
        else
        {
            var recoveryVolume = VolumeForPartition(snapshot, recoveryPartition!);
            if (!recoveryAdjacent && windowsPartition is not null)
            {
                AddWarning(issues, "恢复分区未紧邻 Windows 分区：请人工确认恢复环境可用性。");
            }

            if (recoveryVolume?.Size is { } recoverySize && recoverySize < limits.RecoveryMinimumSizeBytes)
            {
                AddWarning(issues, string.Create(
                    CultureInfo.InvariantCulture,
                    $"恢复分区容量 {FormatGb(recoverySize)} 低于建议值 {limits.RecoveryMinimumSizeMb} MB。"));
            }
            else if (recoveryVolume?.SizeRemaining is { } recoveryFree && recoveryFree < limits.RecoveryMinimumFreeBytes)
            {
                AddWarning(issues, string.Create(
                    CultureInfo.InvariantCulture,
                    $"恢复分区可用空间 {recoveryFree / BytesPerMb} MB 低于建议值 {limits.RecoveryMinimumFreeMb} MB。"));
            }
        }

        string? confirmToken = null;
        if (windowsPartition is not null && windowsVolume is not null && issues.Count <= espIssuesBefore)
        {
            try
            {
                confirmToken = DeployConfirmTokens.BuildRToken(
                    selection.DiskNumber,
                    windowsPartition.PartitionNumber,
                    DeployConfirmTokens.SanitizeDiscriminator(windowsVolume.FileSystemLabel),
                    windowsPartition.Size ?? windowsVolume.Size ?? 0);
            }
            catch (ArgumentException exception)
            {
                AddBlocked(issues, "无法构造方案 R 主确认串：" + exception.Message);
            }
        }

        string? diskpartPreview = null;
        if (!string.IsNullOrWhiteSpace(diskpartTemplate) && windowsPartition is not null && windowsVolume is not null)
        {
            try
            {
                diskpartPreview = DiskpartTemplateRenderer.Render(
                    diskpartTemplate,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["DISK_NUMBER"] = selection.DiskNumber.ToString(CultureInfo.InvariantCulture),
                        ["WINDOWS_PARTITION_INDEX"] = windowsPartition.PartitionNumber.ToString(CultureInfo.InvariantCulture),
                        ["WINDOWS_LABEL"] = BuildTemplateLabel(windowsVolume.FileSystemLabel),
                        ["WINDOWS_LETTER"] = "W"
                    });
            }
            catch (ArgumentException exception)
            {
                AddBlocked(issues, "diskpart 模板渲染失败：" + exception.Message);
            }
        }

        return new DeployTargetPlan(
            issues.All(issue => !issue.Blocking),
            disk,
            windowsPartition,
            windowsVolume,
            esp,
            msrPresent,
            recoveryPresent,
            recoveryAdjacent,
            confirmToken,
            diskpartPreview,
            issues);
    }

    private static EspSelectionResult? EvaluateEsp(
        EspProbeSnapshot snapshot,
        DeployTargetSelection selection,
        ProbePartition? windowsPartition,
        DeployTargetLimits limits,
        List<DeployTargetIssue> issues)
    {
        var candidates = EspCandidatesFor(snapshot, selection.DiskNumber);
        var baseline = EspSelector.Select(candidates);
        var esp = baseline;
        if (selection.EspDiskNumber is int espDisk && selection.EspPartitionNumber is int espPartition)
        {
            try
            {
                esp = EspSelector.SelectByUser(candidates, espDisk, espPartition);
            }
            catch (ArgumentException exception)
            {
                AddBlocked(issues, exception.Message);
                esp = null;
            }
        }
        else
        {
            switch (baseline.Kind)
            {
                case EspSelectionKind.NeedsUserSelection:
                    AddBlocked(issues, "发现多个合法 ESP：禁止自动挑选，必须显式指定引导分区。");
                    break;
                case EspSelectionKind.NoCandidate:
                    AddBlocked(issues, "未发现合法 ESP：方案 R 无法继续。");
                    break;
            }
        }

        if (esp?.Selected is { } selected)
        {
            if (selected.DiskNumber == selection.DiskNumber
                && selected.PartitionNumber == selection.WindowsPartitionNumber)
            {
                AddBlocked(issues, "引导分区（ESP）与 Windows 安装分区不能相同。");
            }

            if (selected.SizeBytes < limits.EspMinimumBytes)
            {
                AddWarning(issues, string.Create(
                    CultureInfo.InvariantCulture,
                    $"ESP 容量 {selected.SizeBytes / BytesPerMb} MB 低于清单下限 {limits.EspMinimumSizeMb} MB，执行前计划会复核。"));
            }
        }

        return esp;
    }

    private static ProbePartition? PartitionForVolume(EspProbeSnapshot snapshot, ProbeVolume volume)
    {
        if (string.IsNullOrWhiteSpace(volume.Path))
        {
            return null;
        }

        var path = volume.Path.TrimEnd('\\');
        return snapshot.Partitions.FirstOrDefault(partition =>
            partition.AccessPaths.Any(access =>
                string.Equals(access.TrimEnd('\\'), path, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsSystemGptPartition(string? gptType)
        => GptPartitionTypes.Matches(gptType, GptPartitionTypes.Esp)
            || GptPartitionTypes.Matches(gptType, GptPartitionTypes.Msr)
            || GptPartitionTypes.Matches(gptType, GptPartitionTypes.Recovery);

    private static string BuildTemplateLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return "WINDOWS";
        }

        var characters = label.Trim()
            .Where(character => char.IsAsciiLetterOrDigit(character) || character is ' ' or '.' or '_' or '-')
            .ToArray();
        var text = new string(characters).Trim();
        if (text.Length == 0)
        {
            return "WINDOWS";
        }

        return text.Length <= 11 ? text : text[..11].TrimEnd();
    }

    private static string FormatGb(long bytes)
        => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)BytesPerGb:0.#} GB");

    private static void AddBlocked(List<DeployTargetIssue> issues, string message)
        => issues.Add(new DeployTargetIssue(true, message));

    private static void AddWarning(List<DeployTargetIssue> issues, string message)
        => issues.Add(new DeployTargetIssue(false, message));

    private static DeployTargetPlan Empty(List<DeployTargetIssue> issues)
        => new(
            false,
            null,
            null,
            null,
            null,
            false,
            false,
            false,
            null,
            null,
            issues);
}
