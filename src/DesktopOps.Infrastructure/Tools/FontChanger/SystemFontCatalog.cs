using System.Globalization;
using System.Runtime.InteropServices;

namespace DesktopOps.Infrastructure.Tools.FontChanger;

/// <summary>只读枚举当前系统已安装的字体家族，用于字体选择下拉框（避免用户手输字体名）。</summary>
public static class SystemFontCatalog
{
    /// <summary>枚举当前用户可见的系统字体家族（去重、排除 @ 竖排字体、按当前区域排序）。</summary>
    /// <returns>字体家族名称列表；枚举失败时返回空列表。</returns>
    public static IReadOnlyList<string> GetInstalledFontFamilies()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero)
        {
            return [];
        }

        try
        {
            var logFont = new LogFont
            {
                LfCharSet = 1,
                LfFaceName = string.Empty
            };
            EnumFontFamExProc callback = (ref EnumLogFontEx font, IntPtr metric, uint fontType, IntPtr lParam) =>
            {
                var name = font.ElfLogFont.LfFaceName;
                if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith('@'))
                {
                    names.Add(name.Trim());
                }

                return 1;
            };
            _ = EnumFontFamiliesExW(hdc, ref logFont, callback, IntPtr.Zero, 0);
            GC.KeepAlive(callback);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return [];
        }
        finally
        {
            _ = ReleaseDC(IntPtr.Zero, hdc);
        }

        var list = names.ToList();
        list.Sort(StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true));
        return list;
    }

    private delegate int EnumFontFamExProc(ref EnumLogFontEx lpelfe, IntPtr lpntme, uint fontType, IntPtr lParam);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern int EnumFontFamiliesExW(
        IntPtr hdc,
        ref LogFont lpLogfont,
        EnumFontFamExProc lpProc,
        IntPtr lParam,
        uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LogFont
    {
        public int LfHeight;
        public int LfWidth;
        public int LfEscapement;
        public int LfOrientation;
        public int LfWeight;
        public byte LfItalic;
        public byte LfUnderline;
        public byte LfStrikeOut;
        public byte LfCharSet;
        public byte LfOutPrecision;
        public byte LfClipPrecision;
        public byte LfQuality;
        public byte LfPitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string LfFaceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct EnumLogFontEx
    {
        public LogFont ElfLogFont;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string ElfFullName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string ElfStyle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string ElfScript;
    }
}
