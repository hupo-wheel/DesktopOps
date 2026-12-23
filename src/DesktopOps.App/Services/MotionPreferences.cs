using Windows.UI.ViewManagement;

namespace DesktopOps.App.Services;

/// <summary>读取系统“显示动画”开关，供过渡与加载指示在减弱动效环境下退化。</summary>
public static class MotionPreferences
{
    private static bool? _animationsEnabled;

    public static bool AnimationsEnabled
    {
        get
        {
            if (_animationsEnabled is { } cached)
            {
                return cached;
            }

            try
            {
                _animationsEnabled = new UISettings().AnimationsEnabled;
            }
            catch (Exception)
            {
                _animationsEnabled = true;
            }

            return _animationsEnabled.Value;
        }
    }
}
