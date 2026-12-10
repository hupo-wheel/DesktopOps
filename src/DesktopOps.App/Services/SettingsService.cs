using DesktopOps.Core.Settings;
using DesktopOps.Infrastructure.Settings;

namespace DesktopOps.App.Services;

/// <summary>向导模式的读写服务；变更立即持久化。</summary>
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
    }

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

    /// <summary>当前界面设计风格。</summary>
    public UiStyle UiStyle
    {
        get => _settings.UiStyle;
        set
        {
            if (_settings.UiStyle == value)
            {
                return;
            }

            _settings.UiStyle = value;
            _store.Save(_settings);
        }
    }
}
