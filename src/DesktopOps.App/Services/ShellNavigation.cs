using DesktopOps.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DesktopOps.App.Services;

/// <summary>主窗口根框架导航：供向导内的确认页跳转到执行中心。</summary>
internal static class ShellNavigation
{
    /// <summary>把主窗口内容区切换到执行中心页。</summary>
    /// <returns>是否成功找到根框架并完成导航。</returns>
    public static bool NavigateToDeployCenter()
    {
        if (Application.Current is not App app || app.MainWindow?.Content is not FrameworkElement root)
        {
            return false;
        }

        var frame = root.FindName("ContentFrame") as Frame ?? FindFrame(root);
        if (frame is null)
        {
            return false;
        }

        if (frame.CurrentSourcePageType != typeof(DeployCenterPage))
        {
            frame.Navigate(typeof(DeployCenterPage));
        }

        return true;
    }

    private static Frame? FindFrame(DependencyObject root)
    {
        if (root is Frame { Name: "ContentFrame" } frame)
        {
            return frame;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (FindFrame(VisualTreeHelper.GetChild(root, i)) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
