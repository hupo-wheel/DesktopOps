using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DesktopOps.Infrastructure.Tools.FontChanger;

/// <summary>
/// 基于 user32!SystemParametersInfo 的系统界面字体读写实现。
/// 二创说明：本文件移植自 Tatsu-syo/noMeiryoUI（MIT）中的 setFont / setFontAdjusted
/// （program/noMeiryoUI.cpp），使用相同的六类 NONCLIENTMETRICS 字体与图标字体设置思路，
/// 并通过 SPIF_UPDATEINIFILE | SPIF_SENDCHANGE 写入用户配置并广播变更。
/// </summary>
public sealed class SystemFontApi : ISystemFontApi
{
    private const uint SpiGetIconTitleLogFont = 0x001F;
    private const uint SpiSetIconTitleLogFont = 0x0022;
    private const uint SpiGetNonClientMetrics = 0x0029;
    private const uint SpiSetNonClientMetrics = 0x002B;
    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendChange = 0x02;
    private const int DefaultCharset = 1;
    private const byte ClearTypeQuality = 5;

    /// <inheritdoc />
    public SystemFontSnapshot Capture()
    {
        var metrics = GetNonClientMetrics();
        var icon = NewLogFont();
        if (!SystemParametersInfoLogFont(SpiGetIconTitleLogFont, (uint)Marshal.SizeOf<LogFont>(), ref icon, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "读取图标标题字体失败。");
        }

        return new SystemFontSnapshot(ToBytes(metrics), ToBytes(icon));
    }

    /// <inheritdoc />
    public void Apply(string faceName, double pointSize, bool bold)
    {
        var dpi = GetDpi();
        var font = CreateLogFont(faceName, pointSize, bold, dpi);
        var metrics = GetNonClientMetrics();
        metrics.LfCaptionFont = font;
        metrics.LfSmCaptionFont = font;
        metrics.LfStatusFont = font;
        metrics.LfMessageFont = font;
        metrics.LfMenuFont = font;

        var scale = dpi / 96.0;
        metrics.ICaptionHeight = -font.LfHeight + (int)Math.Round(10 * scale);
        if (metrics.IPaddedBorderWidth == 0)
        {
            metrics.IPaddedBorderWidth = 1 + (int)Math.Round(scale);
        }

        SetNonClientMetrics(metrics);
        var icon = font;
        if (!SystemParametersInfoLogFont(
                SpiSetIconTitleLogFont,
                (uint)Marshal.SizeOf<LogFont>(),
                ref icon,
                SpifUpdateIniFile | SpifSendChange))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "设置图标标题字体失败。");
        }
    }

    /// <inheritdoc />
    public void Restore(SystemFontSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var metrics = FromBytes<NonClientMetrics>(snapshot.NonClientMetrics);
        metrics.CbSize = (uint)Marshal.SizeOf<NonClientMetrics>();
        metrics.LfCaptionFont.LfFaceName ??= string.Empty;
        metrics.LfSmCaptionFont.LfFaceName ??= string.Empty;
        metrics.LfStatusFont.LfFaceName ??= string.Empty;
        metrics.LfMessageFont.LfFaceName ??= string.Empty;
        metrics.LfMenuFont.LfFaceName ??= string.Empty;
        SetNonClientMetrics(metrics);

        var icon = FromBytes<LogFont>(snapshot.IconFont);
        icon.LfFaceName ??= string.Empty;
        if (!SystemParametersInfoLogFont(
                SpiSetIconTitleLogFont,
                (uint)Marshal.SizeOf<LogFont>(),
                ref icon,
                SpifUpdateIniFile | SpifSendChange))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "恢复图标标题字体失败。");
        }
    }

    private static NonClientMetrics GetNonClientMetrics()
    {
        var metrics = NewNonClientMetrics();
        if (!SystemParametersInfoMetrics(
                SpiGetNonClientMetrics,
                (uint)Marshal.SizeOf<NonClientMetrics>(),
                ref metrics,
                0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "读取当前系统界面字体失败。");
        }

        return metrics;
    }

    private static void SetNonClientMetrics(NonClientMetrics metrics)
    {
        metrics.CbSize = (uint)Marshal.SizeOf<NonClientMetrics>();
        if (!SystemParametersInfoMetrics(
                SpiSetNonClientMetrics,
                (uint)Marshal.SizeOf<NonClientMetrics>(),
                ref metrics,
                SpifUpdateIniFile | SpifSendChange))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "设置系统界面字体失败（可能需要管理员权限）。");
        }
    }

    private static LogFont CreateLogFont(string faceName, double pointSize, bool bold, int dpi)
    {
        var font = NewLogFont();
        font.LfHeight = -(int)Math.Round(pointSize * dpi / 72.0);
        font.LfWeight = bold ? 700 : 400;
        font.LfCharSet = DefaultCharset;
        font.LfQuality = ClearTypeQuality;
        font.LfFaceName = faceName;
        return font;
    }

    private static NonClientMetrics NewNonClientMetrics()
    {
        var metrics = default(NonClientMetrics);
        metrics.CbSize = (uint)Marshal.SizeOf<NonClientMetrics>();
        metrics.LfCaptionFont = NewLogFont();
        metrics.LfSmCaptionFont = NewLogFont();
        metrics.LfStatusFont = NewLogFont();
        metrics.LfMessageFont = NewLogFont();
        metrics.LfMenuFont = NewLogFont();
        return metrics;
    }

    private static LogFont NewLogFont() => new() { LfFaceName = string.Empty };

    private static int GetDpi()
    {
        try
        {
            return (int)GetDpiForSystem();
        }
        catch (EntryPointNotFoundException)
        {
            return 96;
        }
    }

    private static byte[] ToBytes<T>(T value)
        where T : struct
    {
        var size = Marshal.SizeOf<T>();
        var buffer = new byte[size];
        var pointer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(value, pointer, false);
            Marshal.Copy(pointer, buffer, 0, size);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }

        return buffer;
    }

    private static T FromBytes<T>(byte[] bytes)
        where T : struct
    {
        var size = Marshal.SizeOf<T>();
        if (bytes.Length != size)
        {
            throw new InvalidOperationException($"字体快照尺寸不匹配（期望 {size} 字节，实际 {bytes.Length} 字节）。");
        }

        var pointer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.Copy(bytes, 0, pointer, size);
            return Marshal.PtrToStructure<T>(pointer);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoMetrics(
        uint uiAction,
        uint uiParam,
        ref NonClientMetrics pvParam,
        uint fWinIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoLogFont(
        uint uiAction,
        uint uiParam,
        ref LogFont pvParam,
        uint fWinIni);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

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
    private struct NonClientMetrics
    {
        public uint CbSize;
        public int IBorderWidth;
        public int IScrollWidth;
        public int IScrollHeight;
        public int ICaptionWidth;
        public int ICaptionHeight;
        public LogFont LfCaptionFont;
        public int ISmCaptionWidth;
        public int ISmCaptionHeight;
        public LogFont LfSmCaptionFont;
        public int IMenuWidth;
        public int IMenuHeight;
        public LogFont LfMenuFont;
        public LogFont LfStatusFont;
        public LogFont LfMessageFont;
        public int IPaddedBorderWidth;
    }
}
