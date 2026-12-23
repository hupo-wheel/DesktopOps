using System.Security.Cryptography;
using System.Text;
using DesktopOps.Core.Images;

namespace DesktopOps.Infrastructure.Images;

/// <summary>按源和哈希组织缓存目录，并生成不含凭据的断点文件名。</summary>
internal sealed class ImageCacheLayout
{
    /// <summary>创建缓存布局。</summary>
    /// <param name="cacheRoot">缓存根目录。</param>
    /// <param name="source">已通过格式校验的镜像源。</param>
    public ImageCacheLayout(string cacheRoot, ImageSourceDescriptor source)
    {
        CacheRoot = Path.GetFullPath(cacheRoot);
        IncomingDirectory = Path.Combine(CacheRoot, "incoming");
        ObjectsDirectory = Path.Combine(CacheRoot, "objects");

        var normalizedLocation = NormalizeLocation(source);
        SourceKey = ComputeSourceKey($"{source.Kind}:{normalizedLocation}");
        PartPath = Path.Combine(IncomingDirectory, SourceKey + ".part");
        StatePath = PartPath + ".state.json";
        P2PWorkingDirectory = Path.Combine(IncomingDirectory, SourceKey + ".p2p");
        FileName = ResolveFileName(source, normalizedLocation);
    }

    /// <summary>缓存根目录。</summary>
    public string CacheRoot { get; }

    /// <summary>未完成传输目录。</summary>
    public string IncomingDirectory { get; }

    /// <summary>按哈希分组的对象目录。</summary>
    public string ObjectsDirectory { get; }

    /// <summary>基于源地址计算的稳定键；不包含原文。</summary>
    public string SourceKey { get; }

    /// <summary>断点文件路径。</summary>
    public string PartPath { get; }

    /// <summary>断点状态文件路径。</summary>
    public string StatePath { get; }

    /// <summary>P2P 下载引擎工作目录（元数据、分片与快速恢复数据）。</summary>
    public string P2PWorkingDirectory { get; }

    /// <summary>用于缓存对象的文件名。</summary>
    public string FileName { get; }

    /// <summary>获取指定哈希的对象目录。</summary>
    /// <param name="sha256">SHA256（小写）。</param>
    /// <returns>对象目录。</returns>
    public string GetObjectDirectory(string sha256) => Path.Combine(ObjectsDirectory, sha256);

    /// <summary>获取指定哈希和当前源文件名的对象路径。</summary>
    /// <param name="sha256">SHA256（小写）。</param>
    /// <returns>对象路径。</returns>
    public string GetObjectPath(string sha256) => Path.Combine(GetObjectDirectory(sha256), FileName);

    private static string NormalizeLocation(ImageSourceDescriptor source)
    {
        var location = source.Location.Trim();
        return source.Kind switch
        {
            ImageSourceKind.Http => new Uri(location, UriKind.Absolute).AbsoluteUri,
            ImageSourceKind.LocalFile => Path.GetFullPath(location),
            ImageSourceKind.Ed2k when P2PLinkParser.TryParseEd2k(location, out var ed2k) && ed2k is not null
                => ed2k.ToUri().ToLowerInvariant(),
            ImageSourceKind.BitTorrent when P2PLinkParser.TryParseMagnet(location, out var magnet) && magnet is not null
                => $"magnet:btih:{magnet.InfoHashHex}",
            _ => location
        };
    }

    private static string ComputeSourceKey(string value)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string ResolveFileName(ImageSourceDescriptor source, string normalizedLocation)
    {
        string? rawFileName = source.Kind switch
        {
            ImageSourceKind.Http => GetFileNameFromUrl(normalizedLocation),
            ImageSourceKind.Ed2k when P2PLinkParser.TryParseEd2k(source.Location, out var ed2k) && ed2k is not null
                => ed2k.FileName,
            ImageSourceKind.BitTorrent when P2PLinkParser.TryParseMagnet(source.Location, out var magnet) && magnet is not null
                => string.IsNullOrWhiteSpace(magnet.DisplayName) ? magnet.InfoHashHex + ".bin" : magnet.DisplayName,
            ImageSourceKind.BitTorrent => GetFileNameFromUrlOrPath(normalizedLocation),
            _ => Path.GetFileName(normalizedLocation)
        };
        var fileName = rawFileName;

        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = "image";
        }

        var invalidCharacters = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(fileName.Length);
        foreach (var character in fileName)
        {
            builder.Append(invalidCharacters.Contains(character) ? '_' : character);
        }

        var sanitized = builder.ToString().Trim().TrimEnd('.');
        if (sanitized.Length == 0)
        {
            sanitized = "image";
        }

        return TruncateFileName(sanitized);
    }

    private static string GetFileNameFromUrl(string location)
    {
        try
        {
            var uri = new Uri(location, UriKind.Absolute);
            var decodedPath = Uri.UnescapeDataString(uri.AbsolutePath);
            return Path.GetFileName(decodedPath);
        }
        catch (UriFormatException)
        {
            return "image";
        }
    }

    private static string GetFileNameFromUrlOrPath(string location)
    {
        return Uri.TryCreate(location, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? GetFileNameFromUrl(location)
            : Path.GetFileName(location);
    }

    private static string TruncateFileName(string fileName)
    {
        const int maximumLength = 180;
        if (fileName.Length <= maximumLength)
        {
            return fileName;
        }

        var extension = Path.GetExtension(fileName);
        if (extension.Length >= maximumLength)
        {
            return fileName[..maximumLength];
        }

        var stemLength = maximumLength - extension.Length;
        return string.Concat(fileName.AsSpan(0, stemLength), extension);
    }
}
