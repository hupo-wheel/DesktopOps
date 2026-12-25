using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DesktopOps.Infrastructure.Tools;

/// <summary>主题文件破解探测结果。</summary>
/// <param name="Patched">是否检测到至少一个主题系统文件已被修改（签名无效）。</param>
/// <param name="Detail">逐文件探测摘要。</param>
public sealed record UxThemePatchState(bool Patched, string Detail);

/// <summary>美化小工具所需的系统状态探测器（只读，便于测试替换）。</summary>
public interface IToolSystemProbe
{
    /// <summary>是否检测到 MacType 已安装。</summary>
    bool IsMacTypeInstalled();

    /// <summary>是否检测到 OldNewExplorer 已安装。</summary>
    bool IsOldNewExplorerInstalled();

    /// <summary>探测 uxtheme.dll / themeui.dll / uxinit.dll 是否已被破解（签名无效）。</summary>
    UxThemePatchState GetUxThemePatchState();
}

/// <summary>基于文件系统、卸载注册表项与 WinVerifyTrust 的真实系统探测实现。</summary>
public sealed class WindowsToolSystemProbe : IToolSystemProbe
{
    private static readonly string[] UxThemeFiles = ["uxtheme.dll", "themeui.dll", "uxinit.dll"];

    /// <inheritdoc />
    public bool IsMacTypeInstalled()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        foreach (var root in new[] { programFiles, programFilesX86 })
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var directory = Path.Combine(root, "MacType");
            if (File.Exists(Path.Combine(directory, "MacType.exe"))
                || File.Exists(Path.Combine(directory, "MacTray.exe"))
                || File.Exists(Path.Combine(directory, "MacType.dll")))
            {
                return true;
            }
        }

        return IsUninstallEntryPresent("MacType");
    }

    /// <inheritdoc />
    public bool IsOldNewExplorerInstalled()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windows))
        {
            if (File.Exists(Path.Combine(windows, "OldNewExplorerCfg.exe"))
                || File.Exists(Path.Combine(windows, "OldNewExplorer.dll"))
                || File.Exists(Path.Combine(windows, "OldNewExplorer", "OldNewExplorerCfg.exe")))
            {
                return true;
            }
        }

        return IsUninstallEntryPresent("OldNewExplorer") || IsUninstallEntryPresent("Old New Explorer");
    }

    /// <inheritdoc />
    public UxThemePatchState GetUxThemePatchState()
    {
        var system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (string.IsNullOrWhiteSpace(system32))
        {
            return new UxThemePatchState(false, "无法定位 System32 目录。");
        }

        var details = new List<string>();
        var patchedCount = 0;
        var checkedCount = 0;
        foreach (var fileName in UxThemeFiles)
        {
            var path = Path.Combine(system32, fileName);
            if (!File.Exists(path))
            {
                continue;
            }

            checkedCount++;
            var trusted = IsFileTrusted(path);
            if (!trusted)
            {
                patchedCount++;
            }

            details.Add($"{fileName}: {(trusted ? "未破解" : "patched")}");
        }

        if (checkedCount == 0)
        {
            return new UxThemePatchState(false, "未找到 uxtheme.dll / themeui.dll / uxinit.dll。");
        }

        return new UxThemePatchState(patchedCount > 0, string.Join("；", details));
    }

    private static bool IsUninstallEntryPresent(string nameFragment)
    {
        string[] subKeys =
        [
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        ];
        foreach (var hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
        {
            foreach (var subKey in subKeys)
            {
                try
                {
                    using var root = hive.OpenSubKey(subKey);
                    if (root is null)
                    {
                        continue;
                    }

                    foreach (var childName in root.GetSubKeyNames())
                    {
                        using var child = root.OpenSubKey(childName);
                        if (child?.GetValue("DisplayName") is string displayName
                            && displayName.Contains(nameFragment, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
                catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                {
                    // 单个注册表分支不可读时忽略，继续探测其余位置。
                }
            }
        }

        return false;
    }

    private static readonly Guid WinTrustAction = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    private static bool IsFileTrusted(string path)
        => VerifyEmbeddedSignature(path) || VerifyCatalogSignature(path);

    private static bool VerifyEmbeddedSignature(string path)
    {
        var fileInfo = new WinTrustFileInfo
        {
            StructSize = Marshal.SizeOf<WinTrustFileInfo>(),
            FilePath = path
        };
        var fileInfoPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(fileInfo, fileInfoPointer, false);
            var data = new WinTrustData
            {
                StructSize = Marshal.SizeOf<WinTrustData>(),
                UiChoice = 2,
                UnionChoice = 1,
                File = fileInfoPointer,
                StateAction = 0,
                ProvFlags = 0x00000010
            };
            var action = WinTrustAction;
            return WinVerifyTrust(new IntPtr(-1), ref action, ref data) == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(fileInfoPointer);
        }
    }

    private static bool VerifyCatalogSignature(string path)
    {
        if (!CryptCATAdminAcquireContext2(out var admin, IntPtr.Zero, null, IntPtr.Zero, 0))
        {
            return false;
        }

        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var hashSize = 0;
            if (!CryptCATAdminCalcHashFromFileHandle2(admin, stream.SafeFileHandle, ref hashSize, IntPtr.Zero, 0)
                || hashSize <= 0)
            {
                return false;
            }

            var hashPointer = Marshal.AllocHGlobal(hashSize);
            try
            {
                if (!CryptCATAdminCalcHashFromFileHandle2(admin, stream.SafeFileHandle, ref hashSize, hashPointer, 0))
                {
                    return false;
                }

                var previous = IntPtr.Zero;
                var catalog = CryptCATAdminEnumCatalogFromHash(admin, hashPointer, hashSize, 0, ref previous);
                if (catalog == IntPtr.Zero)
                {
                    return false;
                }

                try
                {
                    var catalogInfo = new CatalogInfo
                    {
                        StructSize = Marshal.SizeOf<CatalogInfo>(),
                        CatalogFile = string.Empty
                    };
                    if (!CryptCATCatalogInfoFromContext(catalog, ref catalogInfo, 0))
                    {
                        return false;
                    }

                    var trustCatalogInfo = new WinTrustCatalogInfo
                    {
                        StructSize = Marshal.SizeOf<WinTrustCatalogInfo>(),
                        CatalogFilePath = catalogInfo.CatalogFile,
                        MemberFilePath = path,
                        CalculatedFileHash = hashPointer,
                        CalculatedFileHashSize = hashSize,
                        CatAdmin = admin
                    };
                    var catalogInfoPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustCatalogInfo>());
                    try
                    {
                        Marshal.StructureToPtr(trustCatalogInfo, catalogInfoPointer, false);
                        var data = new WinTrustData
                        {
                            StructSize = Marshal.SizeOf<WinTrustData>(),
                            UiChoice = 2,
                            UnionChoice = 2,
                            File = catalogInfoPointer,
                            StateAction = 1,
                            ProvFlags = 0x00000010
                        };
                        var action = WinTrustAction;
                        var result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                        data.StateAction = 2;
                        _ = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                        return result == 0;
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(catalogInfoPointer);
                    }
                }
                finally
                {
                    CryptCATAdminReleaseCatalogContext(admin, catalog, 0);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(hashPointer);
            }
        }
        finally
        {
            CryptCATAdminReleaseContext(admin, 0);
        }
    }

    [DllImport("wintrust.dll", ExactSpelling = true, PreserveSig = true, SetLastError = true)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WinTrustData pWVTData);

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminAcquireContext2(
        out IntPtr phCatAdmin,
        IntPtr pgSubsystem,
        [MarshalAs(UnmanagedType.LPWStr)] string? pwszHashAlgorithm,
        IntPtr pStrongHashPolicy,
        int dwFlags);

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(
        IntPtr hCatAdmin,
        SafeFileHandle hFile,
        ref int pcbHash,
        IntPtr pbHash,
        int dwFlags);

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CryptCATAdminEnumCatalogFromHash(
        IntPtr hCatAdmin,
        IntPtr pbHash,
        int cbHash,
        int dwFlags,
        ref IntPtr phPrevCatInfo);

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATCatalogInfoFromContext(
        IntPtr hCatInfo,
        ref CatalogInfo psCatInfo,
        int dwFlags);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr hCatAdmin, IntPtr hCatInfo, int dwFlags);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminReleaseContext(IntPtr hCatAdmin, int dwFlags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public int StructSize;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string FilePath;
        public IntPtr File;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustCatalogInfo
    {
        public int StructSize;
        public int CatalogVersion;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string CatalogFilePath;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? MemberTag;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string MemberFilePath;
        public IntPtr MemberFile;
        public IntPtr CalculatedFileHash;
        public int CalculatedFileHashSize;
        public IntPtr CatalogContext;
        public IntPtr CatAdmin;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CatalogInfo
    {
        public int StructSize;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string CatalogFile;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustData
    {
        public int StructSize;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public int UiChoice;
        public int RevocationChecks;
        public int UnionChoice;
        public IntPtr File;
        public int StateAction;
        public IntPtr StateData;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? UrlReference;
        public int ProvFlags;
        public int UiContext;
        public IntPtr SignatureSettings;
    }
}
