using System.Runtime.CompilerServices;

namespace DesktopOps.Infrastructure.Images.P2P;

/// <summary>按本机逻辑核心数自适应下载并发度，并做过量保护避免触发封禁。</summary>
public static class DownloadConcurrency
{
    /// <summary>并行工作线程/分片上限（即使核心再多也不会无限放大连接数）。</summary>
    public const int MaxParallelSegments = 8;

    /// <summary>BT 全局最大连接数上限。</summary>
    public const int MaxPeerConnectionsCap = 48;

    /// <summary>大文件分片缓存单块缓冲。</summary>
    public const int StreamBufferBytes = 1024 * 1024;

    /// <summary>BT / ED2K 磁盘写缓存（64 MB）。</summary>
    public const int DiskCacheBytes = 64 * 1024 * 1024;

    /// <summary>HTTP 多线程分段的起始大小阈值（16 MB）。</summary>
    public const long HttpSegmentThresholdBytes = 16L * 1024 * 1024;

    /// <summary>按逻辑核心数计算并行分片数，默认等于核心数但不超过安全上限。</summary>
    /// <returns>并行数（1..MaxParallelSegments）。</returns>
    public static int DetectParallelism() => Math.Clamp(Environment.ProcessorCount, 1, MaxParallelSegments);

    /// <summary>按逻辑核心数计算 BT 全局连接数上限（每核心 4 条，限制在 8..48）。</summary>
    /// <returns>连接数上限。</returns>
    public static int DetectPeerConnections()
        => Math.Clamp(Environment.ProcessorCount * 4, 8, MaxPeerConnectionsCap);
}

/// <summary>P2P 下载请求。</summary>
/// <param name="Location">磁力链接、.torrent 位置或 ED2K 链接。</param>
/// <param name="WorkingDirectory">引擎工作目录（断点与元数据）。</param>
/// <param name="DestinationPath">最终写入的 .part 文件路径。</param>
/// <param name="Parallelism">最大并行分片/连接数。</param>
public sealed record P2PDownloadRequest(
    string Location,
    string WorkingDirectory,
    string DestinationPath,
    int Parallelism);

/// <summary>BitTorrent 镜像下载器抽象。</summary>
public interface IBitTorrentImageDownloader
{
    /// <summary>下载单文件种子或磁力资源到目标路径。</summary>
    /// <param name="request">下载请求。</param>
    /// <param name="progress">进度接收器。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行任务。</returns>
    Task DownloadAsync(
        P2PDownloadRequest request,
        IProgress<Core.Images.ImageTransferProgress>? progress,
        CancellationToken cancellationToken);
}

/// <summary>ED2K 镜像下载器抽象。</summary>
public interface IEd2kImageDownloader
{
    /// <summary>下载 ED2K 文件链接到目标路径。</summary>
    /// <param name="request">下载请求。</param>
    /// <param name="progress">进度接收器。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行任务。</returns>
    Task DownloadAsync(
        P2PDownloadRequest request,
        IProgress<Core.Images.ImageTransferProgress>? progress,
        CancellationToken cancellationToken);
}
