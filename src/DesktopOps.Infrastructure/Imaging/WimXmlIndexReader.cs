using System.Globalization;
using System.Text;
using System.Xml.Linq;
using DesktopOps.Core.Images;

namespace DesktopOps.Infrastructure.Imaging;

/// <summary>WIM/ESD XML 元数据解析失败。</summary>
public sealed class WimXmlIndexException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常（可选）。</param>
    public WimXmlIndexException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>免提权读取 WIM/ESD 索引：二进制扫描 UTF-16LE XML 资源（位于文件尾部）。</summary>
public static class WimXmlIndexReader
{
    private const int HeaderSize = 208;
    private const int ScanWindowSize = 1024 * 1024;

    private static readonly byte[] WimTagUtf16 =
    [
        0x3C, 0x00, 0x57, 0x00, 0x49, 0x00, 0x4D, 0x00, 0x3E, 0x00
    ];

    /// <summary>读取镜像索引列表。</summary>
    /// <param name="wimPath">WIM/ESD 文件路径。</param>
    /// <returns>按索引排序的镜像列表。</returns>
    /// <exception cref="WimXmlIndexException">文件不是 WIM/ESD 或 XML 资源无法解析。</exception>
    public static IReadOnlyList<ImageIndexInfo> Read(string wimPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(wimPath);
        if (!File.Exists(wimPath))
        {
            throw new FileNotFoundException("WIM/ESD 文件不存在。", wimPath);
        }

        using var stream = new FileStream(
            wimPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
        if (stream.Length < HeaderSize)
        {
            throw new WimXmlIndexException("文件过小，不是有效的 WIM/ESD。");
        }

        var header = new byte[HeaderSize];
        ReadExactly(stream, header);
        if (!header.AsSpan(0, 8).SequenceEqual("MSWIM\0\0\0"u8))
        {
            throw new WimXmlIndexException("文件头不是 WIM/ESD 标识（MSWIM）。");
        }

        var windowLength = (int)Math.Min(stream.Length, ScanWindowSize);
        var window = new byte[windowLength];
        stream.Seek(-windowLength, SeekOrigin.End);
        ReadExactly(stream, window);

        var tagIndex = FindLastTag(window);
        if (tagIndex < 0)
        {
            throw new WimXmlIndexException("未在文件尾部 1MB 内找到 WIM XML 资源。");
        }

        var xmlText = Encoding.Unicode.GetString(window, tagIndex, windowLength - tagIndex);
        var endIndex = xmlText.IndexOf("</WIM>", StringComparison.Ordinal);
        if (endIndex < 0)
        {
            throw new WimXmlIndexException("WIM XML 资源缺少 </WIM> 结束标记。");
        }

        xmlText = xmlText[..(endIndex + 6)].TrimEnd('\0', ' ', '\r', '\n', '\t');

        XDocument document;
        try
        {
            document = XDocument.Parse(xmlText);
        }
        catch (System.Xml.XmlException exception)
        {
            throw new WimXmlIndexException("WIM XML 资源解析失败：" + exception.Message, exception);
        }

        var root = document.Root;
        if (root is null || !string.Equals(root.Name.LocalName, "WIM", StringComparison.Ordinal))
        {
            throw new WimXmlIndexException("WIM XML 缺少 WIM 根节点。");
        }

        var images = new List<ImageIndexInfo>();
        foreach (var image in root.Elements("IMAGE"))
        {
            images.Add(Map(image));
        }

        if (images.Count == 0)
        {
            throw new WimXmlIndexException("WIM XML 中没有任何 IMAGE 节点。");
        }

        return images.OrderBy(item => item.Index).ToArray();
    }

    private static ImageIndexInfo Map(XElement image)
    {
        var index = ParseIndex(image);
        var name = image.Element("NAME")?.Value?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new WimXmlIndexException(
                string.Create(CultureInfo.InvariantCulture, $"索引 {index} 缺少 NAME。"));
        }

        var description = NullIfEmpty(image.Element("DESCRIPTION")?.Value);
        var totalBytes = ParseLong(image.Element("TOTALBYTES"));
        var windows = image.Element("WINDOWS");
        var version = windows?.Element("VERSION");
        var versionText = version is null
            ? null
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{version.Element("MAJOR")?.Value ?? "0"}.{version.Element("MINOR")?.Value ?? "0"}.{version.Element("BUILD")?.Value ?? "0"}");
        var architecture = NullIfEmpty(windows?.Element("ARCH")?.Value);
        var edition = NullIfEmpty(windows?.Element("EDITIONID")?.Value);
        var languages = image.Element("LANGUAGES")?
            .Elements("LANGUAGE")
            .Select(item => item.Value.Trim())
            .Where(item => item.Length > 0)
            .ToArray();

        return new ImageIndexInfo(
            index,
            name!,
            description,
            totalBytes,
            architecture,
            versionText,
            edition,
            null,
            languages is { Length: > 0 } ? languages : null);
    }

    private static int ParseIndex(XElement image)
    {
        var text = image.Attribute("INDEX")?.Value ?? image.Element("INDEX")?.Value;
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new WimXmlIndexException("WIM XML 缺少 INDEX。");
        }

        if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            throw new WimXmlIndexException("WIM XML 的 INDEX 不是整数。");
        }

        return value;
    }

    private static long? ParseLong(XElement? element)
    {
        if (element is null || string.IsNullOrWhiteSpace(element.Value))
        {
            return null;
        }

        return long.TryParse(element.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static string? NullIfEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int FindLastTag(ReadOnlySpan<byte> window)
    {
        for (var index = window.Length - WimTagUtf16.Length; index >= 0; index--)
        {
            if (window.Slice(index, WimTagUtf16.Length).SequenceEqual(WimTagUtf16))
            {
                return index;
            }
        }

        return -1;
    }

    private static void ReadExactly(Stream stream, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read <= 0)
            {
                throw new WimXmlIndexException("读取 WIM/ESD 失败（提前到达文件末尾）。");
            }

            offset += read;
        }
    }
}
