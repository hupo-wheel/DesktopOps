using System.Globalization;
using System.Runtime.InteropServices;
using DesktopOps.Core.Drivers;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>
/// 卷级路径定位器：把目录/文件路径转换为「卷序列号 + 卷内相对路径」，
/// 供首登在盘符漂移后（WinPE 与新系统盘符不保证一致）重新定位驱动目录与决策报告。
/// 卷序列号取自 GetVolumeInformation（与 Win32_LogicalDisk.VolumeSerialNumber 一致，格式化后变化）。
/// </summary>
public static class VolumePathLocator
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationW(
        string rootPathName,
        IntPtr volumeNameBuffer,
        int volumeNameSize,
        out uint volumeSerialNumber,
        out uint maximumComponentLength,
        out uint fileSystemFlags,
        IntPtr fileSystemNameBuffer,
        int fileSystemNameSize);

    /// <summary>为指定本地路径生成定位信息；网络路径/根目录/不可访问时返回 null（调用方回退字面路径）。</summary>
    /// <param name="path">目录或文件路径。</param>
    /// <returns>定位信息或 null。</returns>
    public static PathLocator? TryCreate(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var full = Path.GetFullPath(path.Trim());
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(root) || root.Length < 3 || root[1] != ':')
            {
                return null;
            }

            var rootWithSlash = root.EndsWith('\\') ? root : root + "\\";
            if (!Directory.Exists(rootWithSlash))
            {
                return null;
            }

            if (!GetVolumeInformationW(rootWithSlash, IntPtr.Zero, 0, out var serial, out _, out _, IntPtr.Zero, 0))
            {
                return null;
            }

            var relative = full.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? full[root.Length..].TrimStart('\\')
                : string.Empty;
            if (relative.Length == 0 || relative.Split('\\', '/').Any(segment => segment == ".."))
            {
                return null;
            }

            return new PathLocator(
                full,
                serial.ToString("X8", CultureInfo.InvariantCulture),
                relative);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return null;
        }
    }
}
