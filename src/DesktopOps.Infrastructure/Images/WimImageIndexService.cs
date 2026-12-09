using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Dism;

namespace DesktopOps.Infrastructure.Images;

/// <summary>通过 DISM 枚举已缓存 WIM/ESD 的索引。</summary>
public sealed class WimImageIndexService : IImageIndexService
{
    private readonly IDismService _dismService;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建索引服务。</summary>
    /// <param name="dismService">DISM 服务。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public WimImageIndexService(IDismService dismService, IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(dismService);
        _dismService = dismService;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ImageIndexInfo>> GetIndexesAsync(
        CachedImage image,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);

        if (!File.Exists(image.FilePath))
        {
            throw new FileNotFoundException("缓存镜像不存在。", image.FilePath);
        }

        var extension = Path.GetExtension(image.FilePath);
        if (extension.Equals(".swm", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("P2 暂不支持拆分镜像（.swm）。请提供完整 WIM 或 ESD。");
        }

        if (extension.Equals(".iso", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("P2 不挂载 ISO。请提供 WIM/ESD 文件，ISO 支持将在后续阶段提供。");
        }

        if (!extension.Equals(".wim", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".esd", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("P2 仅支持 .wim 和 .esd 镜像。");
        }

        await LogAsync(
            LogLevel.Information,
            "image.index.started",
            new Dictionary<string, object?>
            {
                ["path"] = image.FilePath,
                ["sha256"] = image.Sha256
            }).ConfigureAwait(false);

        try
        {
            var info = await _dismService.GetWimInfoAsync(
                image.FilePath,
                imageIndex: null,
                cancellationToken).ConfigureAwait(false);

            var result = info.Images
                .Select(item => new ImageIndexInfo(
                    item.Index,
                    item.Name,
                    item.Description,
                    item.SizeBytes,
                    item.Architecture,
                    item.Version,
                    item.Edition,
                    item.IsBootable,
                    item.Languages))
                .ToArray();

            await LogAsync(
                LogLevel.Information,
                "image.index.completed",
                new Dictionary<string, object?>
                {
                    ["path"] = image.FilePath,
                    ["indexCount"] = result.Length
                }).ConfigureAwait(false);
            return result;
        }
        catch (DismException exception)
        {
            await LogAsync(
                LogLevel.Error,
                "image.index.failed",
                new Dictionary<string, object?>
                {
                    ["path"] = image.FilePath
                },
                exception.Message).ConfigureAwait(false);
            throw;
        }
    }

    private Task LogAsync(
        LogLevel level,
        string message,
        IReadOnlyDictionary<string, object?>? properties = null,
        string? exception = null)
        => _logger?.LogAsync(
            LogEntry.Create(level, message, null, properties, exception),
            CancellationToken.None) ?? Task.CompletedTask;
}
