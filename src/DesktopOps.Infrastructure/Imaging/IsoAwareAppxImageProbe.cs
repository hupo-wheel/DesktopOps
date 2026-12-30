using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Images;

namespace DesktopOps.Infrastructure.Imaging;

/// <summary>ISO 镜像的 AppX 探测装饰器：只读挂载 ISO 定位 install.wim/esd 后委托内部探测器，finally 卸载。</summary>
public sealed class IsoAwareAppxImageProbe : IAppxImageProbe
{
    private readonly IAppxImageProbe _inner;
    private readonly IsoMediaMounter _isoMedia;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建 ISO 感知的探测装饰器。</summary>
    /// <param name="inner">实际执行 WIM/ESD 探测的探测器。</param>
    /// <param name="isoMedia">ISO 挂载器。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public IsoAwareAppxImageProbe(
        IAppxImageProbe inner,
        IsoMediaMounter isoMedia,
        IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(isoMedia);
        _inner = inner;
        _isoMedia = isoMedia;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<AppxProbeResult> ProbeAsync(
        string imagePath,
        int imageIndex,
        string? cacheKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        if (!Path.GetExtension(imagePath).Equals(".iso", StringComparison.OrdinalIgnoreCase))
        {
            return await _inner.ProbeAsync(imagePath, imageIndex, cacheKey, cancellationToken)
                .ConfigureAwait(false);
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(imagePath);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return AppxProbeResult.Failed("镜像路径无效：" + exception.Message);
        }

        IsoMountResult mounted;
        try
        {
            mounted = await _isoMedia.MountAndLocateAsync(fullPath, cancellationToken).ConfigureAwait(false);
        }
        catch (IsoMediaException exception)
        {
            await LogAsync(
                LogLevel.Warning,
                "appx-probe.iso-mount-failed",
                new Dictionary<string, object?> { ["iso"] = fullPath },
                exception.Message).ConfigureAwait(false);
            return AppxProbeResult.Failed(exception.Message);
        }
        catch (ArgumentException exception)
        {
            return AppxProbeResult.Failed(exception.Message);
        }

        try
        {
            return await _inner.ProbeAsync(mounted.InstallImagePath, imageIndex, cacheKey, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await _isoMedia.DismountAsync(mounted.IsoPath, CancellationToken.None).ConfigureAwait(false);
            }
            catch (IsoMediaException exception)
            {
                await LogAsync(
                    LogLevel.Warning,
                    "appx-probe.iso-unmount-failed",
                    new Dictionary<string, object?> { ["iso"] = mounted.IsoPath },
                    exception.Message).ConfigureAwait(false);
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
