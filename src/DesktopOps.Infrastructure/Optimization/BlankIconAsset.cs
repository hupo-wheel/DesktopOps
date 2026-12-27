using System.Buffers.Binary;
using System.Reflection;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>内置透明多尺寸图标（blank.ico）的加载与 ICO 基础校验。</summary>
public static class BlankIconAsset
{
    /// <summary>资产标识（清单 assetWrite.asset 白名单值）。</summary>
    public const string AssetName = "blank.ico";

    /// <summary>目标路径白名单值（%systemroot%\\Blank.ico）。</summary>
    public const string TargetPath = @"%systemroot%\Blank.ico";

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

    /// <summary>校验文件是否为有效 ICO 文件。</summary>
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

            return IsValidIco(File.ReadAllBytes(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>判断清单路径是否等于 %systemroot%\\Blank.ico。</summary>
    public static bool IsTargetPath(string? path)
        => path is not null
            && string.Equals(path.Trim(), TargetPath, StringComparison.OrdinalIgnoreCase);
}
