using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Core.Cleanup;

namespace DesktopOps.App.ViewModels;

/// <summary>系统清理页的预留状态显示模型。</summary>
public sealed partial class SystemCleanupViewModel : ObservableObject
{
    private readonly ISystemCleanupService _cleanup;

    public SystemCleanupViewModel(ISystemCleanupService cleanup, StringResources strings)
    {
        _cleanup = cleanup;
        StatusText = strings.Get("Cleanup.StatusInitial");
    }

    [ObservableProperty]
    public partial string StatusText { get; set; }

    /// <summary>查询当前清理引擎状态（占位实现只读返回未接入说明）。</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var result = await _cleanup.ScanAsync(cancellationToken);
        StatusText = result.Message;
    }
}
