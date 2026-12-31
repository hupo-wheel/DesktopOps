using System.Buffers.Binary;
using System.Reflection;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>内置透明多尺寸图标（blank.ico）的加载与 ICO 基础校验。</summary>
public static class BlankIconAsset
{
    /// <summary>资产标识（清单 assetWrite.asset 白名单值）。</summary>
    public const string AssetName = "blank.ico";

    /// <summary>目标路径白名单值（%systemroot%\\BlankOverlay.ico）。</summary>
    public const string TargetPath = @"%systemroot%\BlankOverlay.ico";

    /// <summary>目标文件名。</summary>
    public const string TargetFileName = "BlankOverlay.ico";

    /// <summary>旧目标路径（用于存量自愈识别）。</summary>
    public const string LegacyTargetPath = @"%systemroot%\Blank.ico";

    private const string ResourceName = "DesktopOps.Infrastructure.Optimization.Assets.blank.ico";

    /// <summary>读取内置 ICO 字节。</summary>
    public static byte[] Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("缺少内置资源：" + ResourceName);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    /// <summary>校验字节是否为结构完整的 ICO（头部 + 目录项边界）。</summary>
    public static bool IsValidIco(ReadOnlySpan<byte> data)
    {
        if (data.Length < 6)
        {
            return false;
        }

        // ICONDIR: reserved=0, type=1(icon), count>0。
        if (BinaryPrimitives.ReadUInt16LittleEndian(data[..2]) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(2, 2)) != 1)
        {
            return false;
        }

        var count = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(4, 2));
        if (count == 0 || data.Length < 6 + count * 16)
        {
            return false;
        }

        for (var i = 0; i < count; i++)
        {
            var entry = data.Slice(6 + i * 16, 16);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(8, 4));
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(12, 4));
            if (size == 0 || offset > data.Length || size > data.Length - offset)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>判断字节是否与内置资产完全一致。</summary>
    public static bool IsExpectedContent(ReadOnlySpan<byte> data)
        => data.SequenceEqual(Load());

    /// <summary>校验文件是否为结构合法且内容与内置资产完全一致的 ICO。</summary>
    public static bool IsValidIcoFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > 1024 * 1024)
            {
                return false;
            }

            var bytes = File.ReadAllBytes(path);
            return IsValidIco(bytes) && IsExpectedContent(bytes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>判断清单路径是否等于 %systemroot%\\BlankOverlay.ico（或展开后的对应绝对路径）。</summary>
    public static bool IsTargetPath(string? path)
        => MatchesPath(path, TargetPath);

    /// <summary>判断路径是否为旧 %systemroot%\\Blank.ico（或展开后的对应绝对路径）。</summary>
    public static bool IsLegacyTargetPath(string? path)
        => MatchesPath(path, LegacyTargetPath);

    private static bool MatchesPath(string? path, string expected)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var trimmed = path.Trim();
        if (string.Equals(trimmed, expected, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var expanded = Environment.ExpandEnvironmentVariables(trimmed);
        var expectedExpanded = Environment.ExpandEnvironmentVariables(expected);
        if (!Path.IsPathRooted(expanded))
        {
            return false;
        }

        try
        {
            return string.Equals(
                Path.GetFullPath(expanded),
                Path.GetFullPath(expectedExpanded),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
