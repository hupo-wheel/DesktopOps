using System.IO.Enumeration;

namespace DesktopOps.Infrastructure.Cleanup;

/// <summary>清理路径未通过安全守卫。</summary>
public sealed class CleanupPathException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="message">失败说明。</param>
    public CleanupPathException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// 清理目标路径守卫：展开环境变量后拒绝磁盘根、系统关键目录与其祖先目录，避免清单误配造成大范围删除。
/// </summary>
public static class CleanupPathGuard
{
    private static readonly Lazy<IReadOnlyList<string>> ProtectedRoots = new(BuildProtectedRoots);

    private static readonly Lazy<IReadOnlyList<string>> CriticalSubdirectories = new(BuildCriticalSubdirectories);

    /// <summary>展开环境变量并去除首尾空白。</summary>
    /// <param name="path">原始路径。</param>
    /// <returns>展开后的路径。</returns>
    public static string Expand(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Environment.ExpandEnvironmentVariables(path.Trim());
    }

    /// <summary>校验 folderContents 的目标目录并返回规范化绝对路径。</summary>
    /// <param name="path">清单中的目录路径。</param>
    /// <returns>规范化绝对路径。</returns>
    /// <exception cref="CleanupPathException">路径不安全。</exception>
    public static string ResolveFolderContentsTarget(string path)
    {
        var expanded = Expand(path);
        RejectParentTraversal(expanded);
        if (expanded.IndexOfAny(['*', '?']) >= 0)
        {
            throw new CleanupPathException("目录清理目标不允许包含通配符：" + path);
        }

        var full = Path.GetFullPath(expanded);
        RejectDriveRoot(full);
        RejectProtected(full);
        RejectProtectedAncestor(full);
        return full;
    }

    /// <summary>校验 file 操作的目标（末段允许通配符），返回目录与文件名模式。</summary>
    /// <param name="path">清单中的文件路径。</param>
    /// <returns>规范化目录与文件名模式。</returns>
    /// <exception cref="CleanupPathException">路径不安全。</exception>
    public static (string Directory, string Pattern) ResolveFilePatternTarget(string path)
    {
        var expanded = Expand(path);
        RejectParentTraversal(expanded);
        var trimmed = expanded.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var separator = trimmed.LastIndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
        if (separator <= 0)
        {
            throw new CleanupPathException("文件清理目标必须是完整路径：" + path);
        }

        var directoryPart = trimmed[..separator];
        var pattern = trimmed[(separator + 1)..];
        if (pattern.Length == 0)
        {
            throw new CleanupPathException("文件清理目标缺少文件名：" + path);
        }

        if (directoryPart.EndsWith(':'))
        {
            throw new CleanupPathException("文件清理目标缺少目录：" + path);
        }

        if (directoryPart.IndexOfAny(['*', '?']) >= 0)
        {
            throw new CleanupPathException("文件清理目标只允许文件名部分包含通配符：" + path);
        }

        var directory = Path.GetFullPath(directoryPart);
        RejectDriveRoot(directory);
        if (pattern.IndexOfAny(['*', '?']) >= 0)
        {
            // 通配删除绝不能落在受保护目录（如 %SystemRoot% 或 C:\Users）里。
            RejectProtected(directory);
            RejectProtectedAncestor(directory);
        }
        else
        {
            var target = Path.Combine(directory, pattern);
            RejectDriveRoot(target);
            if (IsProtected(target))
            {
                throw new CleanupPathException("拒绝删除受保护路径：" + target);
            }

            RejectCriticalDirectory(directory);
        }

        return (directory, pattern);
    }

    /// <summary>按名称简单通配匹配（忽略大小写）。</summary>
    /// <param name="pattern">通配模式。</param>
    /// <param name="name">文件名或目录名。</param>
    /// <returns>是否匹配。</returns>
    public static bool Matches(string pattern, string name)
        => FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true);

    private static void RejectParentTraversal(string path)
    {
        var segments = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => segment == ".."))
        {
            throw new CleanupPathException("清理目标不允许包含相对上溯（..）：" + path);
        }
    }

    private static void RejectDriveRoot(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
        {
            throw new CleanupPathException("清理目标缺少磁盘根：" + fullPath);
        }

        if (string.Equals(
            TrimTrailing(fullPath),
            TrimTrailing(root),
            StringComparison.OrdinalIgnoreCase))
        {
            throw new CleanupPathException("拒绝清理磁盘根目录：" + fullPath);
        }
    }

    private static void RejectProtected(string fullPath)
    {
        if (IsProtected(fullPath))
        {
            throw new CleanupPathException("拒绝清理受保护的系统目录：" + fullPath);
        }
    }

    private static bool IsProtected(string fullPath)
    {
        var normalized = TrimTrailing(fullPath);
        return ProtectedRoots.Value.Any(root =>
            string.Equals(normalized, TrimTrailing(root), StringComparison.OrdinalIgnoreCase));
    }

    private static void RejectProtectedAncestor(string fullPath)
    {
        var prefix = TrimTrailing(fullPath) + Path.DirectorySeparatorChar;
        if (ProtectedRoots.Value.Any(root => root.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            throw new CleanupPathException("拒绝清理受保护目录的上级目录：" + fullPath);
        }
    }

    private static void RejectCriticalDirectory(string directory)
    {
        var normalized = TrimTrailing(directory);
        if (CriticalSubdirectories.Value.Any(critical =>
            string.Equals(normalized, TrimTrailing(critical), StringComparison.OrdinalIgnoreCase)))
        {
            throw new CleanupPathException("拒绝清理系统关键目录中的文件：" + directory);
        }
    }

    private static string TrimTrailing(string path)
        => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static List<string> BuildProtectedRoots()
    {
        var candidates = new List<string?>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
            Environment.GetEnvironmentVariable("SystemRoot"),
            Environment.GetEnvironmentVariable("windir"),
            Environment.GetEnvironmentVariable("SystemDrive"),
            Environment.GetEnvironmentVariable("ProgramData"),
            Environment.GetEnvironmentVariable("PUBLIC"),
            Environment.GetEnvironmentVariable("OneDrive")
        };
        return CleanRoots(candidates);
    }

    private static List<string> BuildCriticalSubdirectories()
    {
        var candidates = new List<string?>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),
            Environment.GetFolderPath(Environment.SpecialFolder.Fonts)
        };
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrEmpty(windows))
        {
            candidates.Add(Path.Combine(windows, "WinSxS"));
            candidates.Add(Path.Combine(windows, "Boot"));
            candidates.Add(Path.Combine(windows, "SystemApps"));
        }

        return CleanRoots(candidates);
    }

    private static List<string> CleanRoots(IEnumerable<string?> candidates)
    {
        var roots = new List<string>();
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            try
            {
                var full = TrimTrailing(Path.GetFullPath(candidate));
                if (full.Length > 0 && !roots.Contains(full, StringComparer.OrdinalIgnoreCase))
                {
                    roots.Add(full);
                }
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // 忽略无法解析的环境路径（例如未配置的 OneDrive）。
            }
        }

        return roots;
    }
}
