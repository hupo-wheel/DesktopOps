namespace DesktopOps.Infrastructure.Images;

/// <summary>镜像缓存选项。</summary>
public sealed class ImageCacheOptions
{
    /// <summary>缓存根目录；必须为绝对或可解析的本地路径。</summary>
    public string CacheRoot { get; init; } = string.Empty;

    /// <summary>文件读写缓冲区大小，默认 80 KiB。</summary>
    public int BufferSize { get; init; } = 80 * 1024;
}
