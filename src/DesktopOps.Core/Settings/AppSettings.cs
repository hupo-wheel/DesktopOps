namespace DesktopOps.Core.Settings;

/// <summary>向导的新手/专家显示模式。</summary>
public enum WizardMode
{
    /// <summary>新手模式：只显示必要步骤。</summary>
    Novice = 0,

    /// <summary>专家模式：显示全部配置项与写入位置。</summary>
    Expert = 1
}

/// <summary>应用界面设计风格。</summary>
public enum UiStyle
{
    /// <summary>GNOME / Adwaita 风格。</summary>
    Gnome = 0,

    /// <summary>Material Design 3 风格。</summary>
    Material = 1
}

/// <summary>可持久化的应用设置。</summary>
public sealed class AppSettings
{
    /// <summary>向导显示模式。</summary>
    public WizardMode WizardMode { get; set; } = WizardMode.Novice;

    /// <summary>界面设计风格。</summary>
    public UiStyle UiStyle { get; set; } = UiStyle.Gnome;

    /// <summary>wimcache 设置。</summary>
    public WimCacheSettings WimCache { get; set; } = new();
}

/// <summary>wimcache 设置。</summary>
public sealed class WimCacheSettings
{
    /// <summary>缓存根目录覆盖；为空时使用发布目录下 wimcache。</summary>
    public string? Root { get; set; }
}
