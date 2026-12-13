namespace DesktopOps.Infrastructure.Fonts;

/// <summary>用户级字体注册后端：真实实现写 HKCU 注册表并刷新字体表，测试使用内存替身。</summary>
public interface IUserFontRegistrar
{
    /// <summary>读取注册值指向的字体文件路径；未注册时返回 null。</summary>
    /// <param name="valueName">注册表值名（如 "JetBrainsMono NF (TrueType)"）。</param>
    string? GetRegisteredPath(string valueName);

    /// <summary>写入注册值，使其指向当前用户的字体文件。</summary>
    /// <param name="valueName">注册表值名。</param>
    /// <param name="filePath">字体文件完整路径。</param>
    void SetRegisteredPath(string valueName, string filePath);

    /// <summary>把字体文件加载进当前会话字体表，使进程无需重启即可枚举到。</summary>
    /// <param name="filePath">字体文件完整路径。</param>
    void LoadFontResource(string filePath);

    /// <summary>广播 WM_FONTCHANGE，通知系统与应用刷新字体缓存。</summary>
    void NotifyFontsChanged();
}
