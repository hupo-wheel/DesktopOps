using DesktopOps.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace DesktopOps.App.Controls;

public sealed partial class GnomeToast : UserControl
{
    private int _version;

    public GnomeToast()
    {
        InitializeComponent();
    }

    public async Task ShowAsync(string message, int durationMs = 2500)
    {
        var version = ++_version;
        MessageText.Text = message;
        ToastRoot.Visibility = Visibility.Visible;
        if (MotionPreferences.AnimationsEnabled)
        {
            await FadeAsync(0, 1, 150);
        }
        else
        {
            ToastRoot.Opacity = 1;
        }

        await Task.Delay(durationMs);
        if (version != _version)
        {
            return;
        }

        if (MotionPreferences.AnimationsEnabled)
        {
            await FadeAsync(1, 0, 200);
        }
        else
        {
            ToastRoot.Opacity = 0;
        }

        if (version == _version)
        {
            ToastRoot.Visibility = Visibility.Collapsed;
        }
    }

    private Task FadeAsync(double from, double to, int milliseconds)
    {
        var completion = new TaskCompletionSource();
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(milliseconds))
        };
        Storyboard.SetTarget(animation, ToastRoot);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Completed += (_, _) => completion.TrySetResult();
        storyboard.Begin();
        return completion.Task;
    }
}
