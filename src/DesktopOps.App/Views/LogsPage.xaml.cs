using System.Collections.Specialized;
using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace DesktopOps.App.Views;

/// <summary>实时日志页：显示结构化日志并支持自动滚动。</summary>
public sealed partial class LogsPage : Page
{
    private bool _isAttached;

    /// <summary>初始化日志页。</summary>
    public LogsPage()
    {
        var services = ((App)Application.Current).Services;
        ViewModel = new LogsPageViewModel(services.LogStore, services.Paths.LogDirectory);
        InitializeComponent();
    }

    /// <summary>日志页显示模型。</summary>
    public LogsPageViewModel ViewModel { get; }

    /// <inheritdoc />
    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (!_isAttached)
        {
            _isAttached = true;
            ViewModel.Attach();
            ViewModel.Items.CollectionChanged += OnItemsChanged;
        }

        ScrollToLatest();
    }

    /// <inheritdoc />
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        if (_isAttached)
        {
            _isAttached = false;
            ViewModel.Items.CollectionChanged -= OnItemsChanged;
            ViewModel.Detach();
        }

        base.OnNavigatedFrom(e);
    }

    private void OnAutoScrollToggled(object sender, RoutedEventArgs e)
    {
        if (ViewModel.AutoScroll)
        {
            ScrollToLatest();
        }
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (ViewModel.AutoScroll
            && args.Action == NotifyCollectionChangedAction.Add)
        {
            DispatcherQueue.TryEnqueue(ScrollToLatest);
        }
    }

    private void ScrollToLatest()
    {
        if (ViewModel.Items.Count > 0)
        {
            LogList.ScrollIntoView(ViewModel.Items[^1]);
        }
    }
}
