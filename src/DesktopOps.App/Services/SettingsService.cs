using DesktopOps.Core.Settings;
using DesktopOps.Infrastructure.Settings;

namespace DesktopOps.App.Services;

/// <summary>应用设置的读写服务；变更立即持久化。</summary>
public sealed class SettingsService
{
    private readonly JsonSettingsStore _store;
    private readonly AppSettings _settings;

    /// <summary>创建设置服务并加载现有设置。</summary>
    /// <param name="store">设置存储。</param>
    public SettingsService(JsonSettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _settings = store.Load();
        if (_settings.Appearance is null)
        {
            _settings.Appearance = new AppearanceSettings();
        }

        if (_settings.Drivers is null)
        {
            _settings.Drivers = new DriverFeedSettings();
        }
    }

    /// <summary>驱动官方来源下载开关（只读引用；修改后通过 UpdateDrivers 持久化）。</summary>
    public DriverFeedSettings Drivers => _settings.Drivers;

    public void UpdateDrivers(Action<DriverFeedSettings> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        mutate(_settings.Drivers);
        _store.Save(_settings);
    }

    /// <summary>外观偏好变更后触发。</summary>
    public event Action? AppearanceChanged;

    /// <summary>当前向导模式。</summary>
    public WizardMode WizardMode
    {
        get => _settings.WizardMode;
        set
        {
            if (_settings.WizardMode == value)
            {
                return;
            }

            _settings.WizardMode = value;
            _store.Save(_settings);
        }
    }

    /// <summary>当前外观偏好（只读使用；修改请调用 <see cref="UpdateAppearance"/>）。</summary>
    public AppearanceSettings Appearance => _settings.Appearance;

    /// <summary>修改并持久化外观偏好；有变化时触发 <see cref="AppearanceChanged"/>。</summary>
    /// <param name="mutate">修改动作。</param>
    public void UpdateAppearance(Action<AppearanceSettings> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        var before = (
            _settings.Appearance.ThemeMode,
            _settings.Appearance.PaletteSource,
            _settings.Appearance.CustomSeedArgb,
            _settings.Appearance.SchemeVariant,
            _settings.Appearance.ContrastLevel);
        mutate(_settings.Appearance);
        var after = (
            _settings.Appearance.ThemeMode,
            _settings.Appearance.PaletteSource,
            _settings.Appearance.CustomSeedArgb,
            _settings.Appearance.SchemeVariant,
            _settings.Appearance.ContrastLevel);
        if (before == after)
        {
            return;
        }

        _store.Save(_settings);
        AppearanceChanged?.Invoke();
    }
}
