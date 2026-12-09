using System.Security.Cryptography;
using DesktopOps.Core.Images;

namespace DesktopOps.Infrastructure.Imaging;

/// <summary>流式计算文件 SHA256（小写十六进制），用于自生成 ISO 指纹与缓存校验。</summary>
public static class ImageHasher
{
    private const int BufferSize = 1024 * 1024;

    /// <summary>计算文件 SHA256。</summary>
    /// <param name="filePath">文件绝对路径。</param>
    /// <param name="progress">进度接收器（可选）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>SHA256（小写十六进制）。</returns>
    public static async Task<string> ComputeSha256Async(
        string filePath,
        IProgress<ImageTransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("待哈希文件不存在。", filePath);
        }

        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            useAsync: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        var totalBytes = stream.Length;
        long processed = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            processed += read;
            progress?.Report(new ImageTransferProgress("哈希", processed, totalBytes));
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
}
