using DesktopOps.Core.Deployment;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Dism;

namespace DesktopOps.Infrastructure.Imaging;

/// <summary>ISO 探测结果。</summary>
/// <param name="IsoPath">ISO 绝对路径。</param>
/// <param name="DriveLetter">挂载盘符。</param>
/// <param name="ImageFile">install.wim/esd 的挂载内路径。</param>
/// <param name="ImageFileSizeBytes">映像文件大小。</param>
/// <param name="Format">映像格式。</param>
/// <param name="HasSxs">sources\sxs 是否存在。</param>
/// <param name="Indexes">镜像索引列表。</param>
/// <param name="InspectionSource">索引来源（dism / wim-xml-fallback）。</param>
/// <param name="Warnings">警告列表。</param>
public sealed record IsoInspection(
    string IsoPath,
    string DriveLetter,
    string ImageFile,
    long ImageFileSizeBytes,
    ImageFileFormat Format,
    bool HasSxs,
    IReadOnlyList<ImageIndexInfo> Indexes,
    string InspectionSource,
    IReadOnlyList<string> Warnings);

/// <summary>ISO 探测：只读挂载 → 定位 install.wim/esd 与 sxs → DISM 索引（740 时回退 WIM XML 解析）→ finally 卸载。</summary>
public sealed class ImageInspector
{
    /// <summary>install.wim 相对路径。</summary>
    public const string WimRelativePath = "sources/install.wim";

    /// <summary>install.esd 相对路径。</summary>
    public const string EsdRelativePath = "sources/install.esd";

    /// <summary>sxs 相对路径。</summary>
    public const string SxsRelativePath = "sources/sxs";

    private readonly IDismService _dism;
    private readonly IIsoMounter _mounter;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建探测器。</summary>
    /// <param name="dism">DISM 服务（主路径）。</param>
    /// <param name="mounter">ISO 挂载器。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public ImageInspector(IDismService dism, IIsoMounter mounter, IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(dism);
        ArgumentNullException.ThrowIfNull(mounter);
        _dism = dism;
        _mounter = mounter;
        _logger = logger;
    }

    /// <summary>探测 ISO。</summary>
    /// <param name="isoPath">ISO 绝对路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>探测结果。</returns>
    public async Task<IsoInspection> InspectAsync(
        string isoPath,
        CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(isoPath);
        var session = await _mounter.MountAsync(fullPath, cancellationToken).ConfigureAwait(false);
        Exception? primary = null;
        try
        {
            var root = session.DriveLetter.TrimEnd('\\') + "\\";
            var wimPath = Path.Combine(root, WimRelativePath.Replace('/', '\\'));
            var esdPath = Path.Combine(root, EsdRelativePath.Replace('/', '\\'));
            var sxsPath = Path.Combine(root, SxsRelativePath.Replace('/', '\\'));

            string imageFile;
            ImageFileFormat format;
            if (File.Exists(wimPath))
            {
                imageFile = wimPath;
                format = ImageFileFormat.Wim;
            }
            else if (File.Exists(esdPath))
            {
                imageFile = esdPath;
                format = ImageFileFormat.Esd;
            }
            else
            {
                throw new ImageAcquisitionException(
                    "ISO 中未找到 sources\\install.wim 或 sources\\install.esd。");
            }

            var hasSxs = Directory.Exists(sxsPath);
            var sizeBytes = new FileInfo(imageFile).Length;
            var warnings = new List<string>();
            var (indexes, source) = await ReadIndexesAsync(imageFile, warnings, cancellationToken)
                .ConfigureAwait(false);

            await LogAsync(
                LogLevel.Information,
                "image.inspect.completed",
                new Dictionary<string, object?>
                {
                    ["iso"] = fullPath,
                    ["format"] = format.ToString(),
                    ["indexCount"] = indexes.Count,
                    ["hasSxs"] = hasSxs,
                    ["source"] = source
                }).ConfigureAwait(false);

            return new IsoInspection(
                fullPath,
                session.DriveLetter,
                imageFile,
                sizeBytes,
                format,
                hasSxs,
                indexes,
                source,
                warnings);
        }
        catch (Exception exception)
        {
            primary = exception;
            throw;
        }
        finally
        {
            try
            {
                await session.DismountAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception dismountException) when (primary is not null)
            {
                await LogAsync(
                    LogLevel.Warning,
                    "image.inspect.dismount-failed",
                    new Dictionary<string, object?> { ["iso"] = fullPath },
                    dismountException.Message).ConfigureAwait(false);
            }
        }
    }

    private async Task<(IReadOnlyList<ImageIndexInfo> Indexes, string Source)> ReadIndexesAsync(
        string imageFile,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        try
        {
            var info = await _dism.GetWimInfoAsync(imageFile, imageIndex: null, cancellationToken)
                .ConfigureAwait(false);
            var mapped = info.Images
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
            return (mapped, "dism");
        }
        catch (DismException exception) when (IsElevationRequired(exception))
        {
            warnings.Add("DISM 需要提升权限（740），已回退 WIM XML 免提权解析；产品 CLI 以管理员运行时走 DISM 主路径。");
            await LogAsync(
                LogLevel.Warning,
                "image.inspect.dism-fallback",
                new Dictionary<string, object?> { ["file"] = imageFile },
                exception.Message).ConfigureAwait(false);
            return (WimXmlIndexReader.Read(imageFile), "wim-xml-fallback");
        }
    }

    private static bool IsElevationRequired(DismException exception)
    {
        if (exception.ExitCode == 740)
        {
            return true;
        }

        var text = exception.Message
            + "\n" + exception.StandardError
            + "\n" + exception.StandardOutput;
        return text.Contains("740", StringComparison.Ordinal)
            || text.Contains("提升权限", StringComparison.OrdinalIgnoreCase)
            || text.Contains("elevat", StringComparison.OrdinalIgnoreCase);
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
