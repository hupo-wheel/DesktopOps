using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DesktopOps.Infrastructure.Fonts;

/// <summary>基于 HKCU 字体注册表与 gdi32 的用户级字体注册器（与资源管理器“为当前用户安装字体”等价）。</summary>
public sealed class UserFontRegistrar : IUserFontRegistrar
{
    /// <summary>当前用户字体注册表路径。</summary>
    public const string FontsRegistryPath = @"Software\Microsoft\Windows NT\CurrentVersion\Fonts";

    private const uint HwndBroadcast = 0xFFFF;
    private const uint WmFontChange = 0x001D;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint FontChangeTimeoutMs = 1000;

    /// <inheritdoc />
    public string? GetRegisteredPath(string valueName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(valueName);
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(FontsRegistryPath);
        return key?.GetValue(valueName) as string;
    }

    /// <inheritdoc />
    public void SetRegisteredPath(string valueName, string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(valueName);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(FontsRegistryPath, writable: true);
        if (key is null)
        {
            throw new InvalidOperationException("无法打开当前用户字体注册表键。");
        }

        key.SetValue(valueName, filePath, RegistryValueKind.String);
    }

    /// <inheritdoc />
    public void LoadFontResource(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        // 返回值是加载成功的字体数（0 表示失败）；失败由注册表条目兜底，下次登录由字体缓存加载。
        _ = AddFontResourceW(filePath);
    }

    /// <inheritdoc />
    public void NotifyFontsChanged()
    {
        SendMessageTimeout(
            new IntPtr(HwndBroadcast),
            WmFontChange,
            UIntPtr.Zero,
            IntPtr.Zero,
            SmtoAbortIfHung,
            FontChangeTimeoutMs,
            out _);
    }

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int AddFontResourceW(string fileName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint msg,
        UIntPtr wParam,
        IntPtr lParam,
        uint flags,
        uint timeout,
        out UIntPtr result);
}
