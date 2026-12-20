using DesktopOps.Core.Deployment;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>安装介质定位：枚举就绪卷，查找 sources\install.wim 或 sources\install.esd。</summary>
public static class MediaLocator
{
    /// <summary>wim 相对路径。</summary>
    public const string WimRelativePath = "sources\\install.wim";

    /// <summary>esd 相对路径。</summary>
    public const string EsdRelativePath = "sources\\install.esd";

    /// <summary>约定的辅助介质目录名（介质落位到 &lt;盘符&gt;\DesktopOpsMedia\sources\install.wim|esd）。</summary>
    public const string MediaDirectoryName = "DesktopOpsMedia";

    /// <summary>在指定介质根下定位 install.wim（优先）或 install.esd。</summary>
    /// <param name="root">介质根（如 D: 或 E:\）。</param>
    /// <param name="imagePath">命中的映像完整路径。</param>
    /// <param name="format">映像格式。</param>
    /// <returns>是否命中。</returns>
    public static bool TryLocateAt(string root, out string imagePath, out ImageFileFormat format)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var normalized = root.TrimEnd('\\');
        var wim = normalized + "\\" + WimRelativePath;
        if (File.Exists(wim))
        {
            imagePath = wim;
            format = ImageFileFormat.Wim;
            return true;
        }

        var esd = normalized + "\\" + EsdRelativePath;
        if (File.Exists(esd))
        {
            imagePath = esd;
            format = ImageFileFormat.Esd;
            return true;
        }

        imagePath = string.Empty;
        format = ImageFileFormat.Wim;
        return false;
    }

    /// <summary>枚举就绪卷根（如 D:）。</summary>
    /// <returns>卷根列表。</returns>
    public static IReadOnlyList<string> EnumerateReadyRoots()
    {
        var roots = new List<string>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady)
                {
                    continue;
                }

                roots.Add(drive.RootDirectory.FullName.TrimEnd('\\'));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return roots;
    }

    /// <summary>尝试定位安装介质根（先卷根 sources，再卷根下 DesktopOpsMedia）。</summary>
    /// <param name="root">介质根（如 D: 或 D:\DesktopOpsMedia）。</param>
    /// <param name="format">映像格式。</param>
    /// <returns>是否命中。</returns>
    public static bool TryLocate(out string root, out ImageFileFormat format)
        => TryLocate(EnumerateReadyRoots(), out root, out format);

    /// <summary>在候选卷根中定位安装介质（先查卷根 sources，再查 &lt;卷根&gt;\DesktopOpsMedia；供单测注入候选）。</summary>
    /// <param name="candidateRoots">候选卷根列表。</param>
    /// <param name="root">命中的介质根。</param>
    /// <param name="format">映像格式。</param>
    /// <returns>是否命中。</returns>
    public static bool TryLocate(IEnumerable<string> candidateRoots, out string root, out ImageFileFormat format)
    {
        ArgumentNullException.ThrowIfNull(candidateRoots);
        foreach (var candidate in candidateRoots)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            var candidateRoot = candidate.TrimEnd('\\');
            if (TryLocateAt(candidateRoot, out _, out format))
            {
                root = candidateRoot;
                return true;
            }

            var secondary = candidateRoot + "\\" + MediaDirectoryName;
            if (TryLocateAt(secondary, out _, out format))
            {
                root = secondary;
                return true;
            }
        }

        root = string.Empty;
        format = ImageFileFormat.Wim;
        return false;
    }
}
