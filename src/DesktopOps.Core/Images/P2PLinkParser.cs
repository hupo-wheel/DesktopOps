using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DesktopOps.Core.Images;

/// <summary>解析后的 ED2K 文件链接信息。</summary>
/// <param name="FileName">文件名。</param>
/// <param name="SizeBytes">文件字节数。</param>
/// <param name="FileHashHex">32 位小写十六进制 eD2k 文件哈希。</param>
/// <param name="AichRootHash">可选的 AICH 根哈希（h=）。</param>
/// <param name="HttpSource">可选的 HTTP 来源（s=）。</param>
public sealed record Ed2kFileLink(
    string FileName,
    long SizeBytes,
    string FileHashHex,
    string? AichRootHash = null,
    string? HttpSource = null)
{
    /// <summary>生成规范化文件链接。</summary>
    /// <returns>ed2k://|file|...|/ 文本。</returns>
    public string ToUri() => $"ed2k://|file|{FileName}|{SizeBytes.ToString(CultureInfo.InvariantCulture)}|{FileHashHex.ToUpperInvariant()}|/";
}

/// <summary>解析后的 BitTorrent 磁力链接信息。</summary>
/// <param name="InfoHashHex">40 位小写十六进制 info hash。</param>
/// <param name="DisplayName">显示名称（dn，可选）。</param>
/// <param name="Trackers">Tracker 列表（tr）。</param>
/// <param name="SizeBytes">声明大小（xl，可选）。</param>
public sealed record MagnetLinkInfo(
    string InfoHashHex,
    string? DisplayName,
    IReadOnlyList<string> Trackers,
    long? SizeBytes = null);

/// <summary>识别并解析 ED2K / BitTorrent 链接（兼容 MSDN I Tell You 与 Next I Tell You 常见格式）。</summary>
public static partial class P2PLinkParser
{
    /// <summary>根据文本识别 P2P 源类型；不属于 P2P 时返回 null。</summary>
    /// <param name="text">用户输入或粘贴的文本。</param>
    /// <returns>识别出的源类型。</returns>
    public static ImageSourceKind? DetectKind(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var normalized = NormalizeInput(text);
        if (ExtractEd2kLink(normalized) is not null)
        {
            return ImageSourceKind.Ed2k;
        }

        if (TryParseMagnet(normalized, out _) || TryGetTorrentFileSource(normalized, out _) is not null)
        {
            return ImageSourceKind.BitTorrent;
        }

        return null;
    }

    /// <summary>解析 ED2K 文件链接；自动剥离 HTML 包裹、转义竖线与首尾空白。</summary>
    /// <param name="text">原始文本。</param>
    /// <param name="link">解析结果。</param>
    /// <returns>成功返回 true。</returns>
    public static bool TryParseEd2k(string? text, out Ed2kFileLink? link)
    {
        link = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var extracted = ExtractEd2kLink(NormalizeInput(text));
        if (extracted is null)
        {
            return false;
        }

        var match = Ed2kRegex().Match(extracted);
        if (!match.Success)
        {
            return false;
        }

        var fileName = match.Groups[1].Value.Trim();
        if (fileName.Length == 0)
        {
            return false;
        }

        if (!long.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var size)
            || size <= 0)
        {
            return false;
        }

        var hash = match.Groups[3].Value.ToLowerInvariant();
        string? aich = null;
        string? httpSource = null;
        foreach (var part in match.Groups[4].Value.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("h=", StringComparison.OrdinalIgnoreCase))
            {
                aich = part[2..].Trim();
            }
            else if (part.StartsWith("s=", StringComparison.OrdinalIgnoreCase))
            {
                httpSource = part[2..].Trim();
            }
        }

        link = new Ed2kFileLink(fileName, size, hash, aich, httpSource);
        return true;
    }

    /// <summary>解析磁力链接（magnet:?xt=urn:btih:...&amp;dn=...&amp;tr=...）。</summary>
    /// <param name="text">原始文本。</param>
    /// <param name="link">解析结果。</param>
    /// <returns>成功返回 true。</returns>
    public static bool TryParseMagnet(string? text, out MagnetLinkInfo? link)
    {
        link = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var normalized = NormalizeInput(text);
        var start = normalized.IndexOf("magnet:?", StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return false;
        }

        var magnet = normalized[start..];
        var end = magnet.IndexOfAny([' ', '\t', '\r', '\n', '"', '\'']);
        if (end >= 0)
        {
            magnet = magnet[..end];
        }

        if (!magnet.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string? hash = null;
        string? name = null;
        long? size = null;
        var trackers = new List<string>();
        foreach (var segment in magnet[8..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = segment.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var key = segment[..separator];
            var value = segment[(separator + 1)..];
            if (key.Equals("xt", StringComparison.OrdinalIgnoreCase))
            {
                if (value.StartsWith("urn:btih:", StringComparison.OrdinalIgnoreCase))
                {
                    hash = NormalizeInfoHash(value[9..]);
                }
            }
            else if (key.Equals("dn", StringComparison.OrdinalIgnoreCase))
            {
                name = Decode(value);
            }
            else if (key.Equals("xl", StringComparison.OrdinalIgnoreCase))
            {
                if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
                {
                    size = parsed;
                }
            }
            else if (key.Equals("tr", StringComparison.OrdinalIgnoreCase))
            {
                var tracker = Decode(value);
                if (tracker.Length > 0 && !trackers.Contains(tracker, StringComparer.OrdinalIgnoreCase))
                {
                    trackers.Add(tracker);
                }
            }
        }

        if (hash is null)
        {
            return false;
        }

        link = new MagnetLinkInfo(hash, string.IsNullOrWhiteSpace(name) ? null : name, trackers, size);
        return true;
    }

    /// <summary>判断 BT 源是否合法：磁力链接、本地 .torrent 文件或 http(s) .torrent 地址。</summary>
    /// <param name="text">源地址。</param>
    /// <returns>合法返回 true。</returns>
    public static bool IsValidTorrentSource(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (TryParseMagnet(text, out _))
        {
            return true;
        }

        var normalized = NormalizeInput(text);
        if (TryGetTorrentFileSource(normalized, out var uriLike) is null)
        {
            return false;
        }

        if (Uri.TryCreate(uriLike, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrWhiteSpace(uri.Host) == false;
        }

        return Path.IsPathFullyQualified(uriLike)
            && !uriLike.StartsWith(@"\\", StringComparison.Ordinal);
    }

    /// <summary>获取 .torrent 种子来源（本地绝对路径或 http(s) 地址）；不是种子时返回 null。</summary>
    /// <param name="text">原始文本。</param>
    /// <returns>种子位置。</returns>
    public static string? GetTorrentFileSource(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var normalized = NormalizeInput(text);
        return TryGetTorrentFileSource(normalized, out var source) is not null ? source : null;
    }

    private static string? TryGetTorrentFileSource(string normalized, out string source)
    {
        source = normalized.Trim().Trim('"', '\'', '<', '>');
        if (source.Length == 0 || source.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (Uri.TryCreate(source, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            var path = Uri.UnescapeDataString(uri.AbsolutePath);
            if (path.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
            {
                return source;
            }

            return null;
        }

        return source.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)
            && Path.IsPathFullyQualified(source)
            && !source.StartsWith(@"\\", StringComparison.Ordinal)
            ? source
            : null;
    }

    private static string? ExtractEd2kLink(string normalized)
    {
        var match = Ed2kExtractRegex().Match(normalized);
        return match.Success ? match.Value : null;
    }

    private static string NormalizeInput(string text)
    {
        var normalized = text.Trim();
        if (normalized.Contains("&amp;", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized.Replace("&amp;", "&", StringComparison.OrdinalIgnoreCase);
        }

        normalized = normalized.Replace("\\|", "|", StringComparison.Ordinal);
        return normalized;
    }

    private static string? NormalizeInfoHash(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 40 && trimmed.All(Uri.IsHexDigit))
        {
            return trimmed.ToLowerInvariant();
        }

        if (trimmed.Length == 32)
        {
            var bytes = DecodeBase32(trimmed);
            return bytes is { Length: 20 } ? Convert.ToHexString(bytes).ToLowerInvariant() : null;
        }

        return null;
    }

    private static byte[]? DecodeBase32(string value)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var output = new List<byte>(20);
        var buffer = 0;
        var bits = 0;
        foreach (var character in value.ToUpperInvariant())
        {
            var index = alphabet.IndexOf(character);
            if (index < 0)
            {
                return null;
            }

            buffer = (buffer << 5) | index;
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                output.Add((byte)((buffer >> bits) & 0xFF));
            }
        }

        return output.ToArray();
    }

    private static string Decode(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value.Replace('+', ' ')).Trim();
        }
        catch (UriFormatException)
        {
            return value.Trim();
        }
    }

    [GeneratedRegex(@"ed2k://\|file\|([^|\r\n]+)\|(\d+)\|([0-9A-Fa-f]{32})\|([^/\r\n]*?)/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ed2kRegex();

    [GeneratedRegex(@"ed2k://\|file\|[^|\r\n]+\|\d+\|[0-9A-Fa-f]{32}\|[^/\r\n]*/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ed2kExtractRegex();
}
