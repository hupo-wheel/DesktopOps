using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace DesktopOps.App.Services;

/// <summary>为窗口统一挂载应用图标：解包 WinUI 3 无 AppWindow.Icon 投影，走 Win32 WM_SETICON。</summary>
internal static class AppIconService
{
    private const uint ImageIcon = 1;
    private const uint LoadFromFile = 0x0010;
    private const uint DefaultColor = 0;
    private const int WmSetIcon = 0x0080;
    private static readonly IntPtr IconSmall = new(0);
    private static readonly IntPtr IconBig = new(1);

    private static readonly string IconPath =
        Path.Combine(AppContext.BaseDirectory, "Assets", "App", "desktopops.ico");

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageW(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    /// <summary>将应用图标设置到指定窗口；文件缺失时静默跳过，保持默认图标。</summary>
    /// <param name="window">目标窗口。</param>
    public static void Apply(Window window)
    {
        if (!File.Exists(IconPath))
        {
            return;
        }

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        if (hwnd == 0)
        {
            return;
        }

        var small = LoadImageW(IntPtr.Zero, IconPath, ImageIcon, 16, 16, LoadFromFile | DefaultColor);
        var big = LoadImageW(IntPtr.Zero, IconPath, ImageIcon, 32, 32, LoadFromFile | DefaultColor);
        if (small != IntPtr.Zero)
        {
            SendMessageW(hwnd, WmSetIcon, IconSmall, small);
        }

        if (big != IntPtr.Zero)
        {
            SendMessageW(hwnd, WmSetIcon, IconBig, big);
        }
    }
}
