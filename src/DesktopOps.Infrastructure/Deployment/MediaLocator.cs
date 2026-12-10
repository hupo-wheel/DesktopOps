using DesktopOps.Core.Deployment;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>安装介质定位：枚举就绪卷，查找 sources\install.wim 或 sources\install.esd。</summary>
public static class MediaLocator
{
    /// <summary>wim 相对路径。</summary>
    public const string WimRelativePath = "sources\\install.wim";

    /// <summary>esd 相对路径。</summary>
    public const string EsdRelativePath = "sources\\install.esd";

    /// <summary>在指定介质根下定位 install.wim（优先）或 install.esd。</summary>
    /// <param name="root">介质根（如 D: 或 E:\）。</param>
    /// <param name="imagePath">命中的映像完整路径。</param>
    /// <param name="format">映像格式。</param>
    /// <returns>是否命中。</returns>
    public static bool TryLocateAt(string root, out string imagePath, out ImageFileFormat format)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var wim = Path.Combine(root, WimRelativePath);
        if (File.Exists(wim))
        {
            imagePath = wim;
            format = ImageFileFormat.Wim;
            return true;
        }

        var esd = Path.Combine(root, EsdRelativePath);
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

    /// <summary>尝试定位安装介质根。</summary>
    /// <param name="root">介质根（如 D:）。</param>
    /// <param name="format">映像格式。</param>
    /// <returns>是否命中。</returns>
    public static bool TryLocate(out string root, out ImageFileFormat format)
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            string candidateRoot;
            try
            {
                if (!drive.IsReady)
                {
                    continue;
                }

                candidateRoot = drive.RootDirectory.FullName.TrimEnd('\\');
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            if (File.Exists(Path.Combine(candidateRoot, WimRelativePath)))
            {
                root = candidateRoot;
                format = ImageFileFormat.Wim;
                return true;
            }

            if (File.Exists(Path.Combine(candidateRoot, EsdRelativePath)))
            {
                root = candidateRoot;
                format = ImageFileFormat.Esd;
                return true;
            }
        }

        root = string.Empty;
        format = ImageFileFormat.Wim;
        return false;
    }
}
