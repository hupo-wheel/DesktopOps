using DesktopOps.Core.Deployment;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>GPT 分区类型 GUID 常量。</summary>
public static class GptPartitionTypes
{
    /// <summary>EFI 系统分区。</summary>
    public const string Esp = "c12a7328-f81f-11d2-ba4b-00a0c93ec93b";

    /// <summary>Microsoft 保留分区（MSR）。</summary>
    public const string Msr = "e3c9e316-0b5c-4db8-817d-f92df00215ae";

    /// <summary>Windows 恢复分区。</summary>
    public const string Recovery = "de94bba4-06d1-4d40-a16a-bfd50179d6ac";

    /// <summary>判断 GptType 文本是否匹配指定 GUID（容忍花括号与大小写）。</summary>
    /// <param name="gptType">GptType 文本。</param>
    /// <param name="expected">期望 GUID。</param>
    /// <returns>是否匹配。</returns>
    public static bool Matches(string? gptType, string expected)
        => !string.IsNullOrWhiteSpace(gptType)
            && gptType.Contains(expected, StringComparison.OrdinalIgnoreCase);
}

/// <summary>探测到的磁盘。</summary>
public sealed record ProbeDisk(
    int Number,
    string? FriendlyName,
    string? PartitionStyle,
    string? BusType,
    bool? IsBoot,
    bool? IsSystem,
    long? Size,
    bool? IsReadOnly);

/// <summary>探测到的分区。</summary>
public sealed record ProbePartition(
    int DiskNumber,
    int PartitionNumber,
    long? Size,
    long? Offset,
    string? Type,
    string? GptType,
    IReadOnlyList<string> AccessPaths);

/// <summary>探测到的卷。</summary>
public sealed record ProbeVolume(
    string? DriveLetter,
    string? FileSystemType,
    string? FileSystemLabel,
    long? Size,
    long? SizeRemaining,
    string? Path);

/// <summary>远程磁盘布局快照。</summary>
public sealed record EspProbeSnapshot(
    string? ComputerName,
    string? SystemDrive,
    string? FirmwareType,
    DateTimeOffset? CollectedAtUtc,
    IReadOnlyList<ProbeDisk> Disks,
    IReadOnlyList<ProbePartition> Partitions,
    IReadOnlyList<ProbeVolume> Volumes,
    IReadOnlyList<EspCandidate> EspCandidates);

/// <summary>探测结果非法。</summary>
public sealed class EspProbeException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常（可选）。</param>
    public EspProbeException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>解析 EspProbeScripts.Layout 的 JSON 输出（fail-closed）。</summary>
public static class EspProbeParser
{
    /// <summary>解析快照。</summary>
    /// <param name="json">目标机返回的 JSON。</param>
    /// <returns>快照。</returns>
    /// <exception cref="EspProbeException">JSON 缺失或结构非法。</exception>
    public static EspProbeSnapshot Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        System.Text.Json.JsonDocument document;
        try
        {
            document = System.Text.Json.JsonDocument.Parse(json);
        }
        catch (System.Text.Json.JsonException exception)
        {
            throw new EspProbeException("磁盘探测 JSON 解析失败：" + exception.Message, exception);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                throw new EspProbeException("磁盘探测 JSON 根节点不是对象。");
            }

            var disks = new List<ProbeDisk>();
            foreach (var item in GetArray(root, "disks"))
            {
                disks.Add(new ProbeDisk(
                    RequireInt(item, "Number", "disks"),
                    GetString(item, "FriendlyName"),
                    GetString(item, "PartitionStyle"),
                    GetString(item, "BusType"),
                    GetBool(item, "IsBoot"),
                    GetBool(item, "IsSystem"),
                    GetLong(item, "Size"),
                    GetBool(item, "IsReadOnly")));
            }

            var partitions = new List<ProbePartition>();
            foreach (var item in GetArray(root, "partitions"))
            {
                partitions.Add(new ProbePartition(
                    RequireInt(item, "DiskNumber", "partitions"),
                    RequireInt(item, "PartitionNumber", "partitions"),
                    GetLong(item, "Size"),
                    GetLong(item, "Offset"),
                    GetString(item, "Type"),
                    GetString(item, "GptType"),
                    GetStringArray(item, "AccessPaths")));
            }

            var volumes = new List<ProbeVolume>();
            foreach (var item in GetArray(root, "volumes"))
            {
                volumes.Add(new ProbeVolume(
                    GetString(item, "DriveLetter"),
                    GetString(item, "FileSystemType"),
                    GetString(item, "FileSystemLabel"),
                    GetLong(item, "Size"),
                    GetLong(item, "SizeRemaining"),
                    GetString(item, "Path")));
            }

            var espCandidates = new List<EspCandidate>();
            foreach (var item in GetArray(root, "espCandidates"))
            {
                espCandidates.Add(new EspCandidate(
                    RequireInt(item, "diskNumber", "espCandidates"),
                    RequireInt(item, "partitionNumber", "espCandidates"),
                    RequireLong(item, "sizeBytes", "espCandidates"),
                    GetString(item, "fileSystem") ?? "UNKNOWN",
                    GetBool(item, "hasBootDirectory") ?? false,
                    GetString(item, "driveLetter"),
                    GetString(item, "volumeLabel")));
            }

            var collectedAt = GetString(root, "collectedAtUtc");
            return new EspProbeSnapshot(
                GetString(root, "computerName"),
                GetString(root, "systemDrive"),
                GetString(root, "firmwareType"),
                DateTimeOffset.TryParse(
                    collectedAt,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal,
                    out var parsed)
                    ? parsed
                    : null,
                disks,
                partitions,
                volumes,
                espCandidates);
        }
    }

    private static System.Text.Json.JsonElement.ArrayEnumerator GetArray(
        System.Text.Json.JsonElement parent,
        string name)
        => parent.TryGetProperty(name, out var value)
            && value.ValueKind == System.Text.Json.JsonValueKind.Array
            ? value.EnumerateArray()
            : default;

    private static string? GetString(System.Text.Json.JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            System.Text.Json.JsonValueKind.String => value.GetString(),
            System.Text.Json.JsonValueKind.Null => null,
            _ => value.ToString()
        };
    }

    private static bool? GetBool(System.Text.Json.JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            System.Text.Json.JsonValueKind.True => true,
            System.Text.Json.JsonValueKind.False => false,
            System.Text.Json.JsonValueKind.Null => null,
            _ => null
        };
    }

    private static int? GetInt(System.Text.Json.JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind == System.Text.Json.JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;
    }

    private static long? GetLong(System.Text.Json.JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind == System.Text.Json.JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : null;
    }

    private static int RequireInt(System.Text.Json.JsonElement parent, string name, string section)
        => GetInt(parent, name)
            ?? throw new EspProbeException("磁盘探测 JSON 缺少整数字段 " + section + "." + name + "。");

    private static long RequireLong(System.Text.Json.JsonElement parent, string name, string section)
        => GetLong(parent, name)
            ?? throw new EspProbeException("磁盘探测 JSON 缺少整数字段 " + section + "." + name + "。");

    private static List<string> GetStringArray(System.Text.Json.JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value)
            || value.ValueKind != System.Text.Json.JsonValueKind.Array)
        {
            return [];
        }

        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var text = item.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    items.Add(text);
                }
            }
        }

        return items;
    }
}
