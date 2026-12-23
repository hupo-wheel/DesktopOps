using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace DesktopOps.App.Controls;

/// <summary>GNOME 风格进度条：细圆角轨道 + 主题强调色胶囊填充，无确定进度时可滑动的省略号动画。</summary>
public sealed partial class GnomeProgressBar : UserControl
{
    private const double IndeterminateWidth = 96;

    /// <summary>进度值（0-100）。</summary>
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value),
        typeof(double),
        typeof(GnomeProgressBar),
        new PropertyMetadata(0d, OnValueChanged));

    /// <summary>是否处于不确定进度（运行中但暂无具体百分比）。</summary>
    public static readonly DependencyProperty IsIndeterminateProperty = DependencyProperty.Register(
        nameof(IsIndeterminate),
        typeof(bool),
        typeof(GnomeProgressBar),
        new PropertyMetadata(false, OnIndeterminateChanged));

    private Storyboard? _indeterminateStoryboard;

    /// <summary>初始化 GNOME 风格进度条。</summary>
    public GnomeProgressBar()
    {
        InitializeComponent();
    }

    /// <summary>进度值（0-100）。</summary>
    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>是否处于不确定进度。</summary>
    public bool IsIndeterminate
    {
        get => (bool)GetValue(IsIndeterminateProperty);
        set => SetValue(IsIndeterminateProperty, value);
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((GnomeProgressBar)d).UpdateLayoutState();

    private static void OnIndeterminateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((GnomeProgressBar)d).UpdateLayoutState();

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e) => UpdateLayoutState();

    private void UpdateLayoutState()
    {
        var width = Root.ActualWidth;
        if (IsIndeterminate)
        {
            Fill.Width = 0;
            Indeterminate.Visibility = Visibility.Visible;
            StartIndeterminate(width);
            return;
        }

        StopIndeterminate();
        Indeterminate.Visibility = Visibility.Collapsed;
        var ratio = Math.Clamp(Value, 0, 100) / 100;
        Fill.Width = width > 0 ? width * ratio : 0;
    }

    private void StartIndeterminate(double trackWidth)
    {
        StopIndeterminate();
        if (trackWidth <= IndeterminateWidth)
        {
            return;
        }

        var animation = new DoubleAnimation
        {
            From = 0,
            To = trackWidth - IndeterminateWidth,
            Duration = new Duration(TimeSpan.FromMilliseconds(1400)),
            EnableDependentAnimation = true,
            RepeatBehavior = RepeatBehavior.Forever,
            AutoReverse = true
        };
        Storyboard.SetTarget(animation, IndeterminateTransform);
        Storyboard.SetTargetProperty(animation, "X");
        _indeterminateStoryboard = new Storyboard();
        _indeterminateStoryboard.Children.Add(animation);
        _indeterminateStoryboard.Begin();
    }

    private void StopIndeterminate()
    {
        if (_indeterminateStoryboard is not null)
        {
            _indeterminateStoryboard.Stop();
            _indeterminateStoryboard = null;
        }
    }
}
