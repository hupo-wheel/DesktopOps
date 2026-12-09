using System.Globalization;

namespace DesktopOps.Core.Deployment;

/// <summary>目标磁盘上的 ESP（EFI 系统分区）候选。</summary>
/// <param name="DiskNumber">磁盘序号。</param>
/// <param name="PartitionNumber">分区号。</param>
/// <param name="SizeBytes">分区容量（字节）。</param>
/// <param name="FileSystem">文件系统类型（如 FAT32）。</param>
/// <param name="HasBootDirectory">是否检测到 \EFI\Microsoft\Boot。</param>
/// <param name="DriveLetter">卷的盘符（可选，未分配时为 null）。</param>
/// <param name="VolumeLabel">卷标（可选）。</param>
public sealed record EspCandidate(
    int DiskNumber,
    int PartitionNumber,
    long SizeBytes,
    string FileSystem,
    bool HasBootDirectory,
    string? DriveLetter = null,
    string? VolumeLabel = null)
{
    /// <summary>供报告展示的说明文本。</summary>
    public string Display => string.Create(
        CultureInfo.InvariantCulture,
        $"磁盘 {DiskNumber} 分区 {PartitionNumber}｜{SizeBytes / (1024d * 1024d * 1024d):0.##} GB｜{FileSystem}｜{(HasBootDirectory ? "含 \\EFI\\Microsoft\\Boot" : "未发现 \\EFI\\Microsoft\\Boot")}");
}

/// <summary>ESP 决策结果类型。</summary>
public enum EspSelectionKind
{
    /// <summary>恰好唯一合法 ESP，自动采用。</summary>
    AutoSelected,

    /// <summary>用户从候选列表中显式指定。</summary>
    UserSelected,

    /// <summary>存在多个合法 ESP，必须由用户指定。</summary>
    NeedsUserSelection,

    /// <summary>不存在合法 ESP。</summary>
    NoCandidate
}

/// <summary>ESP 决策结果。</summary>
/// <param name="Kind">决策类型。</param>
/// <param name="Selected">被采用的候选；未采用时为 null。</param>
/// <param name="Candidates">全部合法候选。</param>
/// <param name="Message">决策说明。</param>
public sealed record EspSelectionResult(
    EspSelectionKind Kind,
    EspCandidate? Selected,
    IReadOnlyList<EspCandidate> Candidates,
    string Message);

/// <summary>ESP 自动选择决策树：唯一才自动采用；多候选禁止自动挑选。</summary>
public static class EspSelector
{
    /// <summary>根据候选数量作出自动决策。</summary>
    /// <param name="candidates">合法 ESP 候选（不得为 null）。</param>
    /// <returns>决策结果；多候选时 Selected 恒为 null。</returns>
    public static EspSelectionResult Select(IReadOnlyList<EspCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var list = candidates.ToArray();
        return list.Length switch
        {
            0 => new EspSelectionResult(
                EspSelectionKind.NoCandidate,
                null,
                list,
                "未发现合法 ESP：方案 R 无法继续（0 个候选）。可改用方案 F/C，或在决策页人工准备 ESP。"),
            1 => new EspSelectionResult(
                EspSelectionKind.AutoSelected,
                list[0],
                list,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"恰好一个合法 ESP：磁盘 {list[0].DiskNumber} 分区 {list[0].PartitionNumber}，自动采用。")),
            _ => new EspSelectionResult(
                EspSelectionKind.NeedsUserSelection,
                null,
                list,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"发现 {list.Length} 个合法 ESP：禁止自动挑选，必须由用户显式指定。"))
        };
    }

    /// <summary>应用用户在决策页的显式选择。</summary>
    /// <param name="candidates">合法 ESP 候选。</param>
    /// <param name="diskNumber">用户指定的磁盘序号。</param>
    /// <param name="partitionNumber">用户指定的分区号。</param>
    /// <returns>决策结果；仅当选择命中候选时返回 UserSelected。</returns>
    /// <exception cref="ArgumentException">指定的分区不在候选列表中。</exception>
    public static EspSelectionResult SelectByUser(
        IReadOnlyList<EspCandidate> candidates,
        int diskNumber,
        int partitionNumber)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var list = candidates.ToArray();
        var match = list.FirstOrDefault(item =>
            item.DiskNumber == diskNumber && item.PartitionNumber == partitionNumber);
        if (match is null)
        {
            throw new ArgumentException(string.Create(
                CultureInfo.InvariantCulture,
                $"指定的 ESP（磁盘 {diskNumber} 分区 {partitionNumber}）不在候选列表中。"));
        }

        return new EspSelectionResult(
            EspSelectionKind.UserSelected,
            match,
            list,
            string.Create(
                CultureInfo.InvariantCulture,
                $"用户指定 ESP：磁盘 {diskNumber} 分区 {partitionNumber}。"));
    }
}
