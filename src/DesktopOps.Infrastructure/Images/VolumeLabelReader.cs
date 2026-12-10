namespace DesktopOps.Infrastructure.Images;

/// <summary>读取卷标的小工具；仅当路径本身是卷根时有效。</summary>
internal static class VolumeLabelReader
{
    /// <summary>尝试读取卷根卷标。</summary>
    /// <param name="root">路径（须为卷根才会返回卷标）。</param>
    /// <returns>卷标；不可读或非卷根时返回 null。</returns>
    public static string? TryRead(string root)
    {
        try
        {
            var fullRoot = Path.GetFullPath(root);
            var pathRoot = Path.GetPathRoot(fullRoot);
            if (pathRoot is null
                || !string.Equals(
                    Path.TrimEndingDirectorySeparator(pathRoot),
                    Path.TrimEndingDirectorySeparator(fullRoot),
                    StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var drive = new DriveInfo(pathRoot);
            var label = drive.IsReady ? drive.VolumeLabel : null;
            return string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
