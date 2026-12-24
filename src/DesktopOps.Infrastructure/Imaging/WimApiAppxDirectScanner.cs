using System.Runtime.InteropServices;
using System.Xml;

namespace DesktopOps.Infrastructure.Imaging;

/// <summary>WIMGAPI 直读扫描结果：全部清单（用于依赖判定）与 WindowsApps 候选包清单。</summary>
public sealed record AppxDirectScanResult(
    IReadOnlyDictionary<string, AppxManifestInfo> AllManifests,
    IReadOnlyDictionary<string, AppxManifestInfo> WindowsAppsManifests);

/// <summary>直读扫描结果或失败原因（失败时由调用方回退 DISM 挂载路径）。</summary>
public sealed record AppxDirectScanOutcome(AppxDirectScanResult? Result, string? Error);

/// <summary>不经挂载直接从镜像文件读取 AppxManifest 的扫描器。</summary>
public interface IAppxDirectScanner
{
    /// <summary>尝试直接扫描镜像内的 Appx 清单。</summary>
    /// <param name="imagePath">WIM/ESD 绝对路径。</param>
    /// <param name="imageIndex">镜像索引（从 1 开始）。</param>
    /// <param name="workRoot">临时工作目录（供 WIMGAPI 使用）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>扫描成功时带结果；失败时 Result 为 null 并带原因。</returns>
    AppxDirectScanOutcome TryScan(
        string imagePath,
        int imageIndex,
        string workRoot,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 通过 Windows 自带 WIMGAPI 直接枚举并读取镜像中的 AppxManifest.xml，避免 DISM 挂载/卸载开销。
/// 仅读取少量清单文件内容，不写回镜像，也不修改系统服务配置。
/// </summary>
public sealed class WimApiAppxDirectScanner : IAppxDirectScanner
{
    private const uint GenericRead = 0x80000000;
    private const uint OpenExisting = 3;
    private const int FileAttributeDirectory = 0x10;
    private const int FindDataBufferSize = 4096;
    private const int FindDataFileSizeHighOffset = 28;
    private const int FindDataFileSizeLowOffset = 32;
    private const int FindDataFileNameOffset = 44;
    private const int ReadChunkSize = 64 * 1024;
    private const int OverlappedOffset = 16;
    private const int OverlappedSize = 64;
    private const int MaxManifestBytes = 4 * 1024 * 1024;

    private const string WindowsAppsRoot = @"Program Files\WindowsApps";
    private const string SystemAppsRoot = @"Windows\SystemApps";

    /// <inheritdoc />
    public AppxDirectScanOutcome TryScan(
        string imagePath,
        int imageIndex,
        string workRoot,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new AppxDirectScanOutcome(null, "非 Windows 环境不支持 WIMGAPI");
        }

        var wimHandle = IntPtr.Zero;
        var imageHandle = IntPtr.Zero;
        var findBuffer = IntPtr.Zero;
        var readBuffer = IntPtr.Zero;
        var overlapped = IntPtr.Zero;
        try
        {
            wimHandle = NativeMethods.WIMCreateFile(
                imagePath,
                GenericRead,
                OpenExisting,
                0,
                0,
                out _);
            if (IsInvalidHandle(wimHandle))
            {
                return new AppxDirectScanOutcome(
                    null,
                    $"WIMCreateFile 失败（错误码 {Marshal.GetLastWin32Error()}）");
            }

            NativeMethods.WIMSetTemporaryPath(wimHandle, workRoot);
            imageHandle = NativeMethods.WIMLoadImage(wimHandle, (uint)imageIndex);
            if (IsInvalidHandle(imageHandle))
            {
                return new AppxDirectScanOutcome(
                    null,
                    $"WIMLoadImage 失败（错误码 {Marshal.GetLastWin32Error()}）");
            }

            findBuffer = Marshal.AllocHGlobal(FindDataBufferSize);
            readBuffer = Marshal.AllocHGlobal(ReadChunkSize);
            overlapped = Marshal.AllocHGlobal(OverlappedSize);
            ZeroMemory(overlapped, OverlappedSize);

            var allManifests = new Dictionary<string, AppxManifestInfo>(StringComparer.OrdinalIgnoreCase);
            var windowsAppsManifests = new Dictionary<string, AppxManifestInfo>(StringComparer.OrdinalIgnoreCase);

            var windowsAppsFound = ScanRoot(
                imageHandle,
                WindowsAppsRoot,
                findBuffer,
                readBuffer,
                overlapped,
                allManifests,
                windowsAppsManifests,
                cancellationToken,
                out var windowsAppsError);
            if (!windowsAppsFound)
            {
                return new AppxDirectScanOutcome(
                    null,
                    windowsAppsError ?? "镜像内未找到 Program Files\\WindowsApps");
            }

            if (windowsAppsManifests.Count == 0)
            {
                return new AppxDirectScanOutcome(null, "WindowsApps 下未找到可解析的 AppxManifest.xml");
            }

            ScanRoot(
                imageHandle,
                SystemAppsRoot,
                findBuffer,
                readBuffer,
                overlapped,
                allManifests,
                null,
                cancellationToken,
                out _);

            return new AppxDirectScanOutcome(
                new AppxDirectScanResult(allManifests, windowsAppsManifests),
                null);
        }
        finally
        {
            if (overlapped != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(overlapped);
            }

            if (readBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(readBuffer);
            }

            if (findBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(findBuffer);
            }

            if (!IsInvalidHandle(imageHandle))
            {
                NativeMethods.WIMCloseHandle(imageHandle);
            }

            if (!IsInvalidHandle(wimHandle))
            {
                NativeMethods.WIMCloseHandle(wimHandle);
            }
        }
    }

    private static bool ScanRoot(
        IntPtr imageHandle,
        string root,
        IntPtr findBuffer,
        IntPtr readBuffer,
        IntPtr overlapped,
        Dictionary<string, AppxManifestInfo> allManifests,
        Dictionary<string, AppxManifestInfo>? target,
        CancellationToken cancellationToken,
        out string? error)
    {
        error = null;
        var rootExists = false;
        var findHandle = NativeMethods.WIMFindFirstImageFile(imageHandle, root + @"\*", findBuffer);
        if (IsInvalidHandle(findHandle))
        {
            error = $"未找到 {root}（错误码 {Marshal.GetLastWin32Error()}）";
            return false;
        }

        try
        {
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                var attributes = Marshal.ReadInt32(findBuffer);
                if ((attributes & FileAttributeDirectory) == 0)
                {
                    continue;
                }

                var directoryName = Marshal.PtrToStringUni(findBuffer + FindDataFileNameOffset);
                if (string.IsNullOrWhiteSpace(directoryName)
                    || directoryName is "." or "..")
                {
                    continue;
                }

                rootExists = true;
                var manifestPath = root + "\\" + directoryName + "\\AppxManifest.xml";
                var xml = TryReadFile(
                    imageHandle,
                    manifestPath,
                    findBuffer,
                    readBuffer,
                    overlapped,
                    cancellationToken);
                if (xml is null)
                {
                    continue;
                }

                AppxManifestInfo? info;
                try
                {
                    using var stream = new MemoryStream(xml, writable: false);
                    info = AppxManifestScanner.Parse(stream);
                }
                catch (XmlException)
                {
                    continue;
                }

                if (info is null)
                {
                    continue;
                }

                AddManifest(allManifests, info);
                if (target is not null)
                {
                    AddManifest(target, info);
                }
            }
            while (NativeMethods.WIMFindNextImageFile(findHandle, findBuffer));
        }
        finally
        {
            NativeMethods.WIMCloseHandle(findHandle);
        }

        if (!rootExists)
        {
            error = $"未找到 {root} 下的子目录";
            return false;
        }

        return true;
    }

    private static byte[]? TryReadFile(
        IntPtr imageHandle,
        string imagePath,
        IntPtr findBuffer,
        IntPtr readBuffer,
        IntPtr overlapped,
        CancellationToken cancellationToken)
    {
        var findHandle = NativeMethods.WIMFindFirstImageFile(imageHandle, imagePath, findBuffer);
        if (IsInvalidHandle(findHandle))
        {
            return null;
        }

        long size;
        try
        {
            var high = (uint)Marshal.ReadInt32(findBuffer + FindDataFileSizeHighOffset);
            var low = (uint)Marshal.ReadInt32(findBuffer + FindDataFileSizeLowOffset);
            size = ((long)high << 32) | low;
        }
        finally
        {
            NativeMethods.WIMCloseHandle(findHandle);
        }

        if (size <= 0 || size > MaxManifestBytes)
        {
            return null;
        }

        var fileHandle = NativeMethods.WIMCreateImageFile(imageHandle, imagePath, GenericRead, OpenExisting, 0);
        if (IsInvalidHandle(fileHandle))
        {
            return null;
        }

        try
        {
            ZeroMemory(overlapped, OverlappedSize);
            var data = new byte[(int)size];
            long offset = 0;
            while (offset < size)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var request = (uint)Math.Min(ReadChunkSize, size - offset);
                Marshal.WriteInt32(overlapped + OverlappedOffset, unchecked((int)(offset & 0xFFFFFFFF)));
                Marshal.WriteInt32(overlapped + OverlappedOffset + 4, (int)(offset >> 32));
                var ok = NativeMethods.WIMReadImageFile(fileHandle, readBuffer, request, out var read, overlapped);
                if (!ok || read == 0)
                {
                    return null;
                }

                Marshal.Copy(readBuffer, data, (int)offset, (int)read);
                offset += read;
            }

            return offset == size ? data : null;
        }
        finally
        {
            NativeMethods.WIMCloseHandle(fileHandle);
        }
    }

    private static void AddManifest(Dictionary<string, AppxManifestInfo> manifests, AppxManifestInfo info)
    {
        if (!manifests.TryGetValue(info.Name, out var existing)
            || (existing.IsResourcePackage && !info.IsResourcePackage)
            || (existing.IsResourcePackage == info.IsResourcePackage
                && CompareVersion(info.Version, existing.Version) > 0))
        {
            manifests[info.Name] = info;
        }
    }

    private static int CompareVersion(string? left, string? right)
    {
        if (Version.TryParse(left, out var leftVersion) && Version.TryParse(right, out var rightVersion))
        {
            return leftVersion.CompareTo(rightVersion);
        }

        return string.CompareOrdinal(left, right);
    }

    private static void ZeroMemory(IntPtr pointer, int length)
    {
        for (var index = 0; index < length; index++)
        {
            Marshal.WriteByte(pointer, index, 0);
        }
    }

    private static bool IsInvalidHandle(IntPtr handle)
        => handle == IntPtr.Zero || handle == new IntPtr(-1);

    private static class NativeMethods
    {
        [DllImport("wimgapi.dll", EntryPoint = "WIMCreateFile", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr WIMCreateFile(
            string path,
            uint desiredAccess,
            uint creationDisposition,
            uint flagsAndAttributes,
            uint compressionType,
            out uint creationResult);

        [DllImport("wimgapi.dll", EntryPoint = "WIMSetTemporaryPath", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WIMSetTemporaryPath(IntPtr wimHandle, string path);

        [DllImport("wimgapi.dll", EntryPoint = "WIMLoadImage", SetLastError = true)]
        public static extern IntPtr WIMLoadImage(IntPtr wimHandle, uint imageIndex);

        [DllImport("wimgapi.dll", EntryPoint = "WIMFindFirstImageFile", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr WIMFindFirstImageFile(IntPtr imageHandle, string filePath, IntPtr findData);

        [DllImport("wimgapi.dll", EntryPoint = "WIMFindNextImageFile", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WIMFindNextImageFile(IntPtr findHandle, IntPtr findData);

        [DllImport("wimgapi.dll", EntryPoint = "WIMCreateImageFile", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr WIMCreateImageFile(
            IntPtr imageHandle,
            string filePath,
            uint desiredAccess,
            uint creationDisposition,
            uint flagsAndAttributes);

        [DllImport("wimgapi.dll", EntryPoint = "WIMReadImageFile", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WIMReadImageFile(
            IntPtr imageFileHandle,
            IntPtr buffer,
            uint bytesToRead,
            out uint bytesRead,
            IntPtr overlapped);

        [DllImport("wimgapi.dll", EntryPoint = "WIMCloseHandle", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WIMCloseHandle(IntPtr handle);
    }
}
