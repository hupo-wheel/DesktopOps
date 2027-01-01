using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>
/// 通过 IOCTL_STORAGE_QUERY_PROPERTY 检测盘符对应的物理磁盘总线类型，
/// 用于排除 USB/SD 等移动存储设备作为介质落位目标。
/// </summary>
public static class StorageBusProbe
{
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    private const uint StorageDeviceProperty = 0;
    private const uint GENERIC_READ = 0x80000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    /// <summary>视为移动/可移除存储的总线类型（PowerShell Get-Disk BusType 字符串）。</summary>
    private static readonly HashSet<string> RemovableBusTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "USB", "SD", "MMC", "PCMCIA", "FIREWIRE", "SSA", "ISCSI"
    };

    /// <summary>判断指定盘符根（如 "G:" 或 "G:\\") 是否位于移动/可移除总线的物理磁盘上。</summary>
    /// <param name="driveRoot">盘符根。</param>
    /// <returns>是移动存储时返回 true；查询失败时返回 false（保守允许）。</returns>
    public static bool IsRemovableBus(string driveRoot)
    {
        var letter = driveRoot.TrimEnd('\\').TrimEnd(':');
        if (letter.Length != 1 || !char.IsAsciiLetter(letter[0]))
        {
            return false;
        }

        var volumePath = $@"\\.\{letter[0]}:";
        using var handle = CreateFileW(volumePath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return false;
        }

        var query = new STORAGE_PROPERTY_QUERY
        {
            PropertyId = StorageDeviceProperty,
            QueryType = 0, // PropertyStandardQuery
        };

        var bufferSize = 512;
        var buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            if (!DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, ref query,
                    (uint)Marshal.SizeOf<STORAGE_PROPERTY_QUERY>(),
                    buffer, (uint)bufferSize, out _, IntPtr.Zero))
            {
                return false;
            }

            var descriptor = Marshal.PtrToStructure<STORAGE_DEVICE_DESCRIPTOR>(buffer);
            if (descriptor.RemovableMedia)
            {
                return true;
            }

            return descriptor.BusType switch
            {
                7 => true,   // BusTypeUsb
                9 => true,   // BusTypeSd
                10 => true,  // BusTypeMmc
                6 => true,   // BusTypePcmcia
                _ => false
            };
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>判断 PowerShell Get-Disk 返回的 BusType 字符串是否属于移动存储。</summary>
    /// <param name="busType">总线类型文本（如 "USB"、"NVMe"）。</param>
    /// <returns>移动/可移除总线时返回 true。</returns>
    public static bool IsRemovableBusType(string? busType)
        => !string.IsNullOrWhiteSpace(busType) && RemovableBusTypes.Contains(busType);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode,
        ref STORAGE_PROPERTY_QUERY lpInBuffer, uint nInBufferSize,
        IntPtr lpOutBuffer, uint nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROPERTY_QUERY
    {
        public uint PropertyId;
        public uint QueryType;
        public uint AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_DEVICE_DESCRIPTOR
    {
        public uint Version;
        public uint Size;
        public byte DeviceType;
        public byte DeviceTypeModifier;
        [MarshalAs(UnmanagedType.U1)]
        public bool RemovableMedia;
        [MarshalAs(UnmanagedType.U1)]
        public bool CommandQueueing;
        public uint VendorIdOffset;
        public uint ProductIdOffset;
        public uint ProductRevisionOffset;
        public uint SerialNumberOffset;
        public uint BusType;
        public uint RawPropertiesLength;
    }
}
