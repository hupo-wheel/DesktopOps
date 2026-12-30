using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Dism;

namespace DesktopOps.Infrastructure.Images;

/// <summary>通过 DISM 枚举已缓存 WIM/ESD 的索引；ISO 会只读挂载定位 install.wim/esd 后在 finally 卸载。</summary>
public sealed class WimImageIndexService : IImageIndexService
{
    private readonly IDismService _dismService;
    private readonly IStructuredLogger? _logger;
    private readonly IsoMediaMounter? _isoMedia;

    /// <summary>创建索引服务。</summary>
    /// <param name="dismService">DISM 服务。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    /// <param name="isoMedia">ISO 挂载器（可选；为 null 时无法读取 ISO 索引）。</param>
    public WimImageIndexService(
        IDismService dismService,
        IStructuredLogger? logger = null,
        IsoMediaMounter? isoMedia = null)
    {
        ArgumentNullException.ThrowIfNull(dismService);
        _dismService = dismService;
        _logger = logger;
        _isoMedia = isoMedia;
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
            if (_isoMedia is null)
            {
                throw new NotSupportedException("当前版本未配置 ISO 挂载器，无法读取 ISO 镜像索引。");
            }
        }
        else if (!extension.Equals(".wim", StringComparison.OrdinalIgnoreCase)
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

        IsoMountResult? mounted = null;
        try
        {
            var imagePath = image.FilePath;
            if (extension.Equals(".iso", StringComparison.OrdinalIgnoreCase))
            {
                mounted = await _isoMedia!.MountAndLocateAsync(image.FilePath, cancellationToken)
                    .ConfigureAwait(false);
                imagePath = mounted.InstallImagePath;
                await LogAsync(
                    LogLevel.Information,
                    "image.index.iso-mounted",
                    new Dictionary<string, object?>
                    {
                        ["iso"] = image.FilePath,
                        ["innerPath"] = imagePath
                    }).ConfigureAwait(false);
            }

            var info = await _dismService.GetWimInfoAsync(
                imagePath,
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
        catch (IsoMediaException exception)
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
        finally
        {
            if (mounted is not null && _isoMedia is not null)
            {
                try
                {
                    await _isoMedia.DismountAsync(mounted.IsoPath, CancellationToken.None).ConfigureAwait(false);
                }
                catch (IsoMediaException exception)
                {
                    await LogAsync(
                        LogLevel.Warning,
                        "image.index.iso-unmount-failed",
                        new Dictionary<string, object?>
                        {
                            ["iso"] = mounted.IsoPath
                        },
                        exception.Message).ConfigureAwait(false);
                }
            }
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
