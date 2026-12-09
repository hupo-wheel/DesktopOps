using DesktopOps.Core.Deployment;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>安装介质定位：枚举就绪卷，查找 sources\install.wim 或 sources\install.esd。</summary>
public static class MediaLocator
{
    /// <summary>wim 相对路径。</summary>
    public const string WimRelativePath = "sources\\install.wim";

    /// <summary>esd 相对路径。</summary>
    public const string EsdRelativePath = "sources\\install.esd";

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
