using System.Globalization;

namespace DesktopOps.App.Services;

/// <summary>界面显示用的格式化辅助。</summary>
public static class DisplayFormat
{
    /// <summary>把字节数格式化为 GB/MB/KB。</summary>
    /// <param name="bytes">字节数。</param>
    /// <returns>显示文本。</returns>
    public static string Bytes(long bytes)
    {
        const double Gib = 1024d * 1024d * 1024d;
        const double Mib = 1024d * 1024d;
        const double Kib = 1024d;

        if (bytes >= Gib)
        {
            return string.Format(CultureInfo.CurrentCulture, "{0:F2} GB", bytes / Gib);
        }

        if (bytes >= Mib)
        {
            return string.Format(CultureInfo.CurrentCulture, "{0:F1} MB", bytes / Mib);
        }

        if (bytes >= Kib)
        {
            return string.Format(CultureInfo.CurrentCulture, "{0:F0} KB", bytes / Kib);
        }

        return string.Format(CultureInfo.CurrentCulture, "{0} B", bytes);
    }
}
