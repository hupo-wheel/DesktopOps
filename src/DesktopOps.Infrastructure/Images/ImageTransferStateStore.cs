using System.Text;
using System.Text.Json;

namespace DesktopOps.Infrastructure.Images;

/// <summary>读写不含源地址和凭据的断点状态。</summary>
internal static class ImageTransferStateStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>读取状态；文件不存在或内容损坏时返回 null。</summary>
    /// <param name="path">状态文件路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>状态或 null。</returns>
    public static async Task<IncomingTransferState?> ReadAsync(
        string path,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.Asynchronous);
            return await JsonSerializer.DeserializeAsync<IncomingTransferState>(
                stream,
                SerializerOptions,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>写入状态。</summary>
    /// <param name="path">状态文件路径。</param>
    /// <param name="state">状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>写入任务。</returns>
    public static async Task WriteAsync(
        string path,
        IncomingTransferState state,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(state, SerializerOptions);
        await File.WriteAllTextAsync(path, json, Utf8NoBom, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>删除断点文件和状态。</summary>
    /// <param name="layout">缓存布局。</param>
    public static void DeleteAll(ImageCacheLayout layout)
    {
        TryDeleteFile(layout.PartPath);
        TryDeleteFile(layout.StatePath);
    }

    /// <summary>尽力删除单个文件。</summary>
    /// <param name="path">文件路径。</param>
    public static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
