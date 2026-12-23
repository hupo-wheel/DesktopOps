namespace DesktopOps.Infrastructure.Paths;

/// <summary>缓存清理结果。</summary>
/// <param name="Succeeded">是否全部清理成功。</param>
/// <param name="FilesDeleted">删除的文件数。</param>
/// <param name="BytesFreed">释放的字节数。</param>
/// <param name="Error">失败原因（成功时为 null）。</param>
public sealed record CacheCleanupResult(bool Succeeded, int FilesDeleted, long BytesFreed, string? Error)
{
    /// <summary>清理失败结果。</summary>
    /// <param name="error">失败原因。</param>
    /// <returns>失败结果。</returns>
    public static CacheCleanupResult Failed(string error) => new(false, 0, 0, error);
}

/// <summary>清理应用自建缓存（DesktopOps\cache\images）：只允许清理标准缓存目录，绝不删除用户源文件。</summary>
public static class CacheCleanupService
{
    private const string ExpectedParentDirectory = "cache";
    private const string ExpectedLeafDirectory = "images";

    /// <summary>清空指定的 DesktopOps 图片/探测缓存根目录。</summary>
    /// <param name="cacheRoot">缓存根目录（必须形如 ...\DesktopOps\cache\images）。</param>
    /// <returns>清理结果。</returns>
    public static CacheCleanupResult Clear(string cacheRoot)
    {
        if (string.IsNullOrWhiteSpace(cacheRoot))
        {
            return CacheCleanupResult.Failed("缓存目录为空。");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(cacheRoot.Trim());
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return CacheCleanupResult.Failed("缓存目录无效：" + exception.Message);
        }

        var pathRoot = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(pathRoot)
            || string.Equals(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                pathRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
        {
            return CacheCleanupResult.Failed("拒绝清理磁盘根目录。");
        }

        var leaf = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var parent = Path.GetFileName(Path.GetDirectoryName(fullPath.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar)));
        if (!string.Equals(leaf, ExpectedLeafDirectory, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(parent, ExpectedParentDirectory, StringComparison.OrdinalIgnoreCase))
        {
            return CacheCleanupResult.Failed("拒绝清理非 DesktopOps 缓存目录：" + fullPath);
        }

        if (!Directory.Exists(fullPath))
        {
            return new CacheCleanupResult(true, 0, 0, null);
        }

        var filesDeleted = 0;
        long bytesFreed = 0;
        var errors = new List<string>();
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(fullPath, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            }).ToList();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return CacheCleanupResult.Failed("枚举缓存文件失败：" + exception.Message);
        }

        foreach (var file in files)
        {
            try
            {
                var info = new FileInfo(file);
                var length = info.Length;
                if (info.Attributes.HasFlag(FileAttributes.ReadOnly))
                {
                    info.Attributes &= ~FileAttributes.ReadOnly;
                }

                File.Delete(file);
                filesDeleted++;
                bytesFreed += length;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                errors.Add(Path.GetFileName(file) + "：" + exception.Message);
            }
        }

        try
        {
            Directory.Delete(fullPath, recursive: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            if (!Directory.Exists(fullPath))
            {
                // 并发或重复清理：目录已不存在视为成功。
            }
            else if (errors.Count == 0)
            {
                errors.Add("删除缓存目录失败：" + exception.Message);
            }
        }

        return errors.Count == 0
            ? new CacheCleanupResult(true, filesDeleted, bytesFreed, null)
            : new CacheCleanupResult(false, filesDeleted, bytesFreed, string.Join("；", errors.Take(3)));
    }
}
