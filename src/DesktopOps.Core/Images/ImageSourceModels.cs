namespace DesktopOps.Core.Images;

/// <summary>镜像源的访问方式。</summary>
public enum ImageSourceKind
{
    /// <summary>本机文件。</summary>
    LocalFile,

    /// <summary>SMB 或 UNC 共享路径。</summary>
    SmbShare,

    /// <summary>HTTP 或 HTTPS 下载地址。</summary>
    Http,

    /// <summary>ED2K 文件链接（ed2k://|file|...|/）。</summary>
    Ed2k,

    /// <summary>BitTorrent 磁力链接或 .torrent 种子。</summary>
    BitTorrent
}

/// <summary>用户配置的镜像源。</summary>
/// <param name="Kind">源类型。</param>
/// <param name="Location">本地绝对路径、UNC 路径或 HTTP(S) 地址。</param>
/// <param name="ExpectedSha256">期望的 SHA256（可选，不区分大小写）。</param>
public sealed record ImageSourceDescriptor(
    ImageSourceKind Kind,
    string Location,
    string? ExpectedSha256 = null);

/// <summary>镜像传输进度。</summary>
/// <param name="Stage">当前阶段，例如“传输”“校验”。</param>
/// <param name="BytesTransferred">已处理字节数。</param>
/// <param name="TotalBytes">总字节数（未知时为 null）。</param>
/// <param name="Message">可选的阶段说明。</param>
public sealed record ImageTransferProgress(
    string Stage,
    long BytesTransferred,
    long? TotalBytes = null,
    string? Message = null)
{
    /// <summary>完成百分比；总大小未知时为 null。</summary>
    public double? Percent => TotalBytes is > 0
        ? Math.Clamp((double)BytesTransferred / TotalBytes.Value * 100d, 0d, 100d)
        : null;
}

/// <summary>已进入本地缓存的镜像文件。</summary>
/// <param name="FilePath">缓存中的绝对文件路径。</param>
/// <param name="FileName">文件名。</param>
/// <param name="SizeBytes">文件大小。</param>
/// <param name="Sha256">文件 SHA256（小写十六进制）。</param>
/// <param name="SourceKind">原始源类型。</param>
/// <param name="SourceDisplay">已脱敏的源显示文本。</param>
/// <param name="Deduplicated">是否复用了既有缓存。</param>
public sealed record CachedImage(
    string FilePath,
    string FileName,
    long SizeBytes,
    string Sha256,
    ImageSourceKind SourceKind,
    string SourceDisplay,
    bool Deduplicated);

/// <summary>WIM/ESD 中的单个镜像索引。</summary>
/// <param name="Index">索引编号。</param>
/// <param name="Name">名称。</param>
/// <param name="Description">描述（可选）。</param>
/// <param name="ExpandedSizeBytes">展开大小（可选）。</param>
/// <param name="Architecture">体系结构（可选）。</param>
/// <param name="Version">版本（可选）。</param>
/// <param name="Edition">版本类别（可选）。</param>
/// <param name="IsBootable">是否可启动（可选）。</param>
/// <param name="Languages">语言列表（可选）。</param>
public sealed record ImageIndexInfo(
    int Index,
    string Name,
    string? Description = null,
    long? ExpandedSizeBytes = null,
    string? Architecture = null,
    string? Version = null,
    string? Edition = null,
    bool? IsBootable = null,
    IReadOnlyList<string>? Languages = null);

/// <summary>镜像获取失败。</summary>
public class ImageAcquisitionException : Exception
{
    /// <summary>创建镜像获取异常。</summary>
    /// <param name="message">已脱敏的说明。</param>
    /// <param name="innerException">内部异常（可选）。</param>
    public ImageAcquisitionException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>SHA256 校验失败。</summary>
public sealed class ImageHashMismatchException : ImageAcquisitionException
{
    /// <summary>创建哈希校验异常。</summary>
    /// <param name="expectedSha256">期望哈希。</param>
    /// <param name="actualSha256">实际哈希。</param>
    public ImageHashMismatchException(string expectedSha256, string actualSha256)
        : base($"SHA256 校验失败：期望 {expectedSha256}，实际 {actualSha256}。")
    {
        ExpectedSha256 = expectedSha256;
        ActualSha256 = actualSha256;
    }

    /// <summary>期望的 SHA256。</summary>
    public string ExpectedSha256 { get; }

    /// <summary>实际计算出的 SHA256。</summary>
    public string ActualSha256 { get; }
}

/// <summary>镜像获取入口：校验源、下载或复制、校验 SHA256 并按哈希缓存。</summary>
public interface IImageAcquisitionService
{
    /// <summary>缓存根目录。</summary>
    string CacheRoot { get; }

    /// <summary>获取并校验镜像；已存在相同哈希的缓存时直接复用。</summary>
    /// <param name="source">镜像源。</param>
    /// <param name="progress">进度接收器（可选）。</param>
    /// <param name="cancellationToken">取消令牌；取消后保留断点文件。</param>
    /// <returns>缓存镜像。</returns>
    Task<CachedImage> AcquireAsync(
        ImageSourceDescriptor source,
        IProgress<ImageTransferProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>读取缓存镜像的索引信息。</summary>
public interface IImageIndexService
{
    /// <summary>枚举 WIM/ESD 索引。</summary>
    /// <param name="image">已校验的缓存镜像。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>镜像索引列表。</returns>
    Task<IReadOnlyList<ImageIndexInfo>> GetIndexesAsync(
        CachedImage image,
        CancellationToken cancellationToken = default);
}
