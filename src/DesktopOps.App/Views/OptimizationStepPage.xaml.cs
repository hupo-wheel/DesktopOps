using DesktopOps.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>向导第 8 步：系统优化三阶段分组多选。</summary>
public sealed partial class OptimizationStepPage : Page
{
    /// <summary>初始化第 8 步页面。</summary>
    public OptimizationStepPage()
    {
        var services = ((App)Application.Current).Services;
        ViewModel = new OptimizationStepViewModel(services.Wizard);
        InitializeComponent();
    }

    /// <summary>第 8 步显示模型。</summary>
    public OptimizationStepViewModel ViewModel { get; }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (Frame?.CanGoBack == true)
        {
            Frame.GoBack();
        }
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CanGoNext)
        {
            Frame?.Navigate(typeof(ReviewExportPage));
        }
    }

    private void OnCatalogSelectAllClick(object sender, RoutedEventArgs e)
        => ViewModel.SelectAllCatalogItems();

    private void OnCatalogClearClick(object sender, RoutedEventArgs e)
        => ViewModel.ClearCatalogSelection();
}
