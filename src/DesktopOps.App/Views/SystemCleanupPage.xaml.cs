using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>系统清理页：展示预留接口状态与只读扫描/确认执行的安全边界。</summary>
public sealed partial class SystemCleanupPage : Page
{
    private bool _loaded;

    public SystemCleanupPage()
    {
        var services = ((App)Application.Current).Services;
        ViewModel = new SystemCleanupViewModel(services.SystemCleanup, services.Strings);
        InitializeComponent();
        Loaded += OnLoaded;
    }

    public SystemCleanupViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await ViewModel.LoadAsync();
    }
}
