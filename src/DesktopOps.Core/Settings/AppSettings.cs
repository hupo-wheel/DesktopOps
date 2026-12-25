namespace DesktopOps.Core.Settings;

/// <summary>向导的新手/专家显示模式。</summary>
public enum WizardMode
{
    /// <summary>新手模式：只显示必要步骤。</summary>
    Novice = 0,

    /// <summary>专家模式：显示全部配置项与写入位置。</summary>
    Expert = 1
}

/// <summary>可持久化的应用设置。</summary>
public sealed class AppSettings
{
    /// <summary>向导显示模式。</summary>
    public WizardMode WizardMode { get; set; } = WizardMode.Novice;

    /// <summary>wimcache 设置。</summary>
    public WimCacheSettings WimCache { get; set; } = new();

    /// <summary>外观与主题偏好。</summary>
    public AppearanceSettings Appearance { get; set; } = new();

    /// <summary>驱动官方比对/下载开关（默认关闭）。</summary>
    public DriverFeedSettings Drivers { get; set; } = new();
}

/// <summary>驱动来源与下载持久化设置。</summary>
public sealed class DriverFeedSettings
{
    /// <summary>允许厂商/目录官方驱动下载（默认 false）。</summary>
    public bool AllowVendorDriverDownload { get; set; }

    /// <summary>完全离线模式：跳过所有网络比对，只用备份（默认 false）。</summary>
    public bool OfflineMode { get; set; }

    /// <summary>单次下载超时（分钟）。</summary>
    public int DownloadTimeoutMinutes { get; set; } = 10;

    /// <summary>重试次数上限。</summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>下载大小上限（MB）。</summary>
    public int MaxDownloadMegabytes { get; set; } = 512;
}

/// <summary>wimcache 设置。</summary>
public sealed class WimCacheSettings
{
    /// <summary>缓存根目录覆盖；为空时使用发布目录下 wimcache。</summary>
    public string? Root { get; set; }
}
