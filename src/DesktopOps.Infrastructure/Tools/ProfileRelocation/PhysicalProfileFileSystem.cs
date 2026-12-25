namespace DesktopOps.Infrastructure.Tools.ProfileRelocation;

/// <summary>基于真实文件系统的家目录迁移辅助实现。</summary>
public sealed class PhysicalProfileFileSystem : IProfileFileSystem
{
    /// <inheritdoc />
    public bool DirectoryExists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public bool IsDirectoryEmpty(string path)
    {
        try
        {
            return !Directory.Exists(path) || !Directory.EnumerateFileSystemEntries(path).Any();
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public bool IsDriveReady(string driveRoot)
    {
        if (string.IsNullOrWhiteSpace(driveRoot))
        {
            return false;
        }

        try
        {
            var normalized = driveRoot.TrimEnd('\\');
            var match = DriveInfo.GetDrives().FirstOrDefault(drive =>
                string.Equals(drive.Name.TrimEnd('\\'), normalized, StringComparison.OrdinalIgnoreCase));
            return match is not null && match.IsReady;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
}
