namespace DesktopOps.Infrastructure.Cleanup;

/// <summary>目录/文件清理的匹配规则。</summary>
/// <param name="Include">包含的文件名通配模式；为空视为 *。</param>
/// <param name="Exclude">排除的文件名通配模式。</param>
/// <param name="Recurse">是否递归子目录。</param>
/// <param name="MinAgeHours">仅处理早于该小时数的文件；0 表示不限制。</param>
public sealed record CleanupFolderRules(
    IReadOnlyList<string> Include,
    IReadOnlyList<string> Exclude,
    bool Recurse,
    int MinAgeHours)
{
    /// <summary>匹配全部文件。</summary>
    public static CleanupFolderRules All(bool recurse) => new(["*"], [], recurse, 0);
}

/// <summary>只读统计结果。</summary>
/// <param name="Bytes">文件总字节数。</param>
/// <param name="Files">文件数。</param>
public sealed record CleanupFileStats(long Bytes, int Files);

/// <summary>删除执行结果。</summary>
/// <param name="Succeeded">是否未发生致命错误（占用/个别失败计入 skipped）。</param>
/// <param name="FreedBytes">已释放字节数。</param>
/// <param name="DeletedFiles">已删除文件数。</param>
/// <param name="SkippedFiles">跳过文件数（占用、被排除或删除失败）。</param>
/// <param name="Error">致命错误（成功时为 null）。</param>
public sealed record CleanupDeleteOutcome(bool Succeeded, long FreedBytes, int DeletedFiles, int SkippedFiles, string? Error)
{
    /// <summary>空结果（成功且未删除任何文件）。</summary>
    public static CleanupDeleteOutcome Empty => new(true, 0, 0, 0, null);

    /// <summary>失败结果。</summary>
    /// <param name="error">失败原因。</param>
    /// <returns>失败结果。</returns>
    public static CleanupDeleteOutcome Failed(string error) => new(false, 0, 0, 0, error);
}

/// <summary>
/// 清理文件引擎：只读统计与删除目录内容/文件；不跟随重解析点，占用中的文件跳过，重复执行幂等。
/// </summary>
public static class CleanupFileEngine
{
    /// <summary>只读统计目录内容大小。</summary>
    /// <param name="path">清单中的目录路径。</param>
    /// <param name="rules">匹配规则。</param>
    /// <param name="nowUtc">当前 UTC 时间（用于最小文件年龄过滤）。</param>
    /// <returns>统计结果。</returns>
    public static CleanupFileStats MeasureFolderContents(string path, CleanupFolderRules rules, DateTime nowUtc)
    {
        var root = CleanupPathGuard.ResolveFolderContentsTarget(path);
        return MeasureFolderCore(root, rules, nowUtc);
    }

    /// <summary>删除目录内容（保留目录本身）。</summary>
    /// <param name="path">清单中的目录路径。</param>
    /// <param name="rules">匹配规则。</param>
    /// <param name="nowUtc">当前 UTC 时间。</param>
    /// <param name="onProgress">文件处理进度回调（已处理数、总数）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行结果。</returns>
    public static CleanupDeleteOutcome DeleteFolderContents(
        string path,
        CleanupFolderRules rules,
        DateTime nowUtc,
        Action<int, int>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var root = CleanupPathGuard.ResolveFolderContentsTarget(path);
        return DeleteFolderCore(root, rules, nowUtc, onProgress, cancellationToken);
    }

    /// <summary>只读统计单个文件或目录内通配文件的大小。</summary>
    /// <param name="path">清单中的文件路径（末段可含通配符）。</param>
    /// <param name="rules">匹配规则（include/exclude 会与路径模式共同生效）。</param>
    /// <param name="nowUtc">当前 UTC 时间。</param>
    /// <returns>统计结果。</returns>
    public static CleanupFileStats MeasureFiles(string path, CleanupFolderRules rules, DateTime nowUtc)
    {
        var (directory, pattern) = CleanupPathGuard.ResolveFilePatternTarget(path);
        return MeasureFilesCore(directory, pattern, rules, nowUtc);
    }

    /// <summary>删除单个文件或目录内通配文件（不递归）。</summary>
    /// <param name="path">清单中的文件路径（末段可含通配符）。</param>
    /// <param name="rules">匹配规则。</param>
    /// <param name="nowUtc">当前 UTC 时间。</param>
    /// <param name="onProgress">进度回调。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行结果。</returns>
    public static CleanupDeleteOutcome DeleteFiles(
        string path,
        CleanupFolderRules rules,
        DateTime nowUtc,
        Action<int, int>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var (directory, pattern) = CleanupPathGuard.ResolveFilePatternTarget(path);
        return DeleteFilesCore(directory, pattern, rules, nowUtc, onProgress, cancellationToken);
    }

    /// <summary>列出所有固定磁盘的回收站根目录（$Recycle.Bin）。</summary>
    /// <returns>存在的回收站根目录。</returns>
    public static IReadOnlyList<string> FindRecycleBinRoots()
    {
        var roots = new List<string>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                {
                    continue;
                }

                var root = Path.Combine(drive.RootDirectory.FullName, "$Recycle.Bin");
                if (Directory.Exists(root))
                {
                    roots.Add(root);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 无法访问的磁盘跳过。
            }
        }

        return roots;
    }

    /// <summary>只读统计回收站总大小。</summary>
    /// <param name="recycleRoots">回收站根目录列表。</param>
    /// <param name="nowUtc">当前 UTC 时间。</param>
    /// <returns>统计结果。</returns>
    public static CleanupFileStats MeasureRecycleBin(IReadOnlyList<string> recycleRoots, DateTime nowUtc)
    {
        long bytes = 0;
        var files = 0;
        foreach (var sidDirectory in EnumerateRecycleSidDirectories(recycleRoots))
        {
            var stats = MeasureFolderCore(sidDirectory, CleanupFolderRules.All(recurse: true), nowUtc);
            bytes += stats.Bytes;
            files += stats.Files;
        }

        return new CleanupFileStats(bytes, files);
    }

    /// <summary>删除回收站内容（保留 $Recycle.Bin 与 SID 目录本身）。</summary>
    /// <param name="recycleRoots">回收站根目录列表。</param>
    /// <param name="nowUtc">当前 UTC 时间。</param>
    /// <param name="onProgress">进度回调。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行结果。</returns>
    public static CleanupDeleteOutcome DeleteRecycleBin(
        IReadOnlyList<string> recycleRoots,
        DateTime nowUtc,
        Action<int, int>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        long freed = 0;
        var deleted = 0;
        var skipped = 0;
        var errors = new List<string>();
        foreach (var sidDirectory in EnumerateRecycleSidDirectories(recycleRoots))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var outcome = DeleteFolderCore(
                sidDirectory,
                CleanupFolderRules.All(recurse: true),
                nowUtc,
                onProgress,
                cancellationToken);
            freed += outcome.FreedBytes;
            deleted += outcome.DeletedFiles;
            skipped += outcome.SkippedFiles;
            if (!outcome.Succeeded && !string.IsNullOrEmpty(outcome.Error))
            {
                errors.Add(outcome.Error);
            }
        }

        return errors.Count == 0
            ? new CleanupDeleteOutcome(true, freed, deleted, skipped, null)
            : new CleanupDeleteOutcome(false, freed, deleted, skipped, string.Join("；", errors.Take(3)));
    }

    private static IEnumerable<string> EnumerateRecycleSidDirectories(IReadOnlyList<string> recycleRoots)
    {
        foreach (var recycleRoot in recycleRoots)
        {
            if (!Directory.Exists(recycleRoot))
            {
                continue;
            }

            List<string> children;
            try
            {
                children = Directory.EnumerateDirectories(recycleRoot, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    ReturnSpecialDirectories = false
                }).ToList();
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                continue;
            }

            foreach (var child in children)
            {
                yield return child;
            }
        }
    }

    private static CleanupFileStats MeasureFolderCore(string root, CleanupFolderRules rules, DateTime nowUtc)
    {
        if (!Directory.Exists(root) || IsReparsePoint(root))
        {
            return new CleanupFileStats(0, 0);
        }

        var cutoff = GetCutoff(rules.MinAgeHours, nowUtc);
        long bytes = 0;
        var files = 0;
        foreach (var file in EnumerateMatchedFiles(root, rules))
        {
            try
            {
                var info = new FileInfo(file);
                if (cutoff is not null && info.LastWriteTimeUtc > cutoff.Value)
                {
                    continue;
                }

                bytes += info.Length;
                files++;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or FileNotFoundException)
            {
                // 枚举后消失的文件忽略。
            }
        }

        return new CleanupFileStats(bytes, files);
    }

    private static CleanupDeleteOutcome DeleteFolderCore(
        string root,
        CleanupFolderRules rules,
        DateTime nowUtc,
        Action<int, int>? onProgress,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(root))
        {
            return CleanupDeleteOutcome.Empty;
        }

        if (IsReparsePoint(root))
        {
            return CleanupDeleteOutcome.Failed("目标目录是重解析点，已跳过：" + root);
        }

        List<string> files;
        try
        {
            files = EnumerateMatchedFiles(root, rules).ToList();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return CleanupDeleteOutcome.Failed("枚举目录失败：" + exception.Message);
        }

        var cutoff = GetCutoff(rules.MinAgeHours, nowUtc);
        long freed = 0;
        var deleted = 0;
        var skipped = 0;
        var errors = new List<string>();
        var total = files.Count;
        var processed = 0;
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(file);
                if (cutoff is not null && info.LastWriteTimeUtc > cutoff.Value)
                {
                    skipped++;
                    continue;
                }

                var length = info.Length;
                ClearAttributes(info);
                File.Delete(file);
                deleted++;
                freed += length;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or FileNotFoundException)
            {
                skipped++;
                if (errors.Count < 3)
                {
                    errors.Add(Path.GetFileName(file) + "：" + exception.Message);
                }
            }
            finally
            {
                processed++;
                onProgress?.Invoke(processed, total);
            }
        }

        if (rules.Recurse)
        {
            DeleteEmptyDirectories(root, cancellationToken);
        }

        return new CleanupDeleteOutcome(true, freed, deleted, skipped, null);
    }

    private static void DeleteEmptyDirectories(string root, CancellationToken cancellationToken)
    {
        List<string> directories;
        try
        {
            directories = Directory.EnumerateDirectories(root, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                ReturnSpecialDirectories = false
            }).OrderByDescending(directory => directory.Length).ToList();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return;
        }

        foreach (var directory in directories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var info = new DirectoryInfo(directory);
                ClearAttributes(info);
                Directory.Delete(directory, recursive: false);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                // 非空或被占用时保留。
            }
        }
    }

    private static CleanupFileStats MeasureFilesCore(
        string directory,
        string pattern,
        CleanupFolderRules rules,
        DateTime nowUtc)
    {
        if (!Directory.Exists(directory))
        {
            return new CleanupFileStats(0, 0);
        }

        var cutoff = GetCutoff(rules.MinAgeHours, nowUtc);
        long bytes = 0;
        var files = 0;
        foreach (var file in EnumerateMatchedFilesCore(directory, [pattern], rules.Exclude ?? [], recurse: false))
        {
            try
            {
                var info = new FileInfo(file);
                if (cutoff is not null && info.LastWriteTimeUtc > cutoff.Value)
                {
                    continue;
                }

                bytes += info.Length;
                files++;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or FileNotFoundException)
            {
                // 忽略枚举后消失的文件。
            }
        }

        return new CleanupFileStats(bytes, files);
    }

    private static CleanupDeleteOutcome DeleteFilesCore(
        string directory,
        string pattern,
        CleanupFolderRules rules,
        DateTime nowUtc,
        Action<int, int>? onProgress,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(directory))
        {
            return CleanupDeleteOutcome.Empty;
        }

        List<string> files;
        try
        {
            files = EnumerateMatchedFilesCore(directory, [pattern], rules.Exclude ?? [], recurse: false).ToList();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return CleanupDeleteOutcome.Failed("枚举目录失败：" + exception.Message);
        }

        var cutoff = GetCutoff(rules.MinAgeHours, nowUtc);
        long freed = 0;
        var deleted = 0;
        var skipped = 0;
        var total = files.Count;
        var processed = 0;
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(file);
                if (cutoff is not null && info.LastWriteTimeUtc > cutoff.Value)
                {
                    skipped++;
                    continue;
                }

                var length = info.Length;
                ClearAttributes(info);
                File.Delete(file);
                deleted++;
                freed += length;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or FileNotFoundException)
            {
                skipped++;
            }
            finally
            {
                processed++;
                onProgress?.Invoke(processed, total);
            }
        }

        return new CleanupDeleteOutcome(true, freed, deleted, skipped, null);
    }

    private static IEnumerable<string> EnumerateMatchedFiles(string root, CleanupFolderRules rules)
    {
        var include = rules.Include.Count > 0 ? rules.Include : ["*"];
        return EnumerateMatchedFilesCore(root, include, rules.Exclude ?? [], rules.Recurse);
    }

    private static IEnumerable<string> EnumerateMatchedFilesCore(
        string root,
        IReadOnlyList<string> include,
        IReadOnlyList<string> exclude,
        bool recurse)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recurse,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            ReturnSpecialDirectories = false
        };
        foreach (var file in Directory.EnumerateFiles(root, "*", options))
        {
            var name = Path.GetFileName(file);
            if (!include.Any(pattern => CleanupPathGuard.Matches(pattern, name)))
            {
                continue;
            }

            if (exclude.Any(pattern => CleanupPathGuard.Matches(pattern, name)))
            {
                continue;
            }

            yield return file;
        }
    }

    private static DateTime? GetCutoff(int minAgeHours, DateTime nowUtc)
        => minAgeHours > 0 ? nowUtc.AddHours(-minAgeHours) : null;

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
    }

    private static void ClearAttributes(FileSystemInfo info)
    {
        const FileAttributes ClearMask = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
        var current = info.Attributes;
        if ((current & ClearMask) != 0)
        {
            info.Attributes = current & ~ClearMask;
        }
    }
}
