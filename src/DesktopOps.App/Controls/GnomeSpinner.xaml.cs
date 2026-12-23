using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace DesktopOps.App.Controls;

/// <summary>GNOME 风格加载指示：12 段渐隐短条绕中心匀速旋转，<see cref="IsActive"/> 为 false 时停止并隐藏。</summary>
public sealed partial class GnomeSpinner : UserControl
{
    private const int SegmentCount = 12;
    private const double Size = 24;
    private const double SegmentLength = 6;
    private const double SegmentThickness = 2.4;

    /// <summary>是否正在加载。</summary>
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive),
        typeof(bool),
        typeof(GnomeSpinner),
        new PropertyMetadata(false, OnIsActiveChanged));

    private Storyboard? _storyboard;

    /// <summary>初始化 GNOME 风格加载圆环。</summary>
    public GnomeSpinner()
    {
        InitializeComponent();
        BuildSegments();
        Visibility = Visibility.Collapsed;
    }

    /// <summary>是否正在加载。</summary>
    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    private static void OnIsActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((GnomeSpinner)d).UpdateState();

    private void BuildSegments()
    {
        var brush = Application.Current.Resources["ProgressBarForeground"] as Brush;
        for (var i = 0; i < SegmentCount; i++)
        {
            var segment = new Rectangle
            {
                Width = SegmentThickness,
                Height = SegmentLength,
                RadiusX = SegmentThickness / 2,
                RadiusY = SegmentThickness / 2,
                Fill = brush,
                Opacity = 0.12 + 0.88 * ((i + 1) / (double)SegmentCount),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform { Angle = i * (360.0 / SegmentCount) }
            };
            // 先绕中心旋转定位：宽度沿半径方向，顶部对齐画布中心上方。
            var angle = i * (360.0 / SegmentCount) * Math.PI / 180.0;
            var radius = Size / 2 - SegmentLength / 2;
            var centerX = Size / 2;
            var centerY = Size / 2;
            var x = centerX + radius * Math.Sin(angle) - SegmentThickness / 2;
            var y = centerY - radius * Math.Cos(angle) - SegmentLength / 2;
            Canvas.SetLeft(segment, x);
            Canvas.SetTop(segment, y);
            SegmentsHost.Children.Add(segment);
        }

        var transform = new CompositeTransform { Rotation = 0 };
        SegmentsHost.RenderTransform = transform;

        var animation = new DoubleAnimation
        {
            From = transform.Rotation,
            To = transform.Rotation + 360,
            Duration = new Duration(TimeSpan.FromSeconds(1)),
            RepeatBehavior = RepeatBehavior.Forever,
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(animation, transform);
        Storyboard.SetTargetProperty(animation, "Rotation");
        _storyboard = new Storyboard();
        _storyboard.Children.Add(animation);
    }

    private void UpdateState()
    {
        if (IsActive)
        {
            Visibility = Visibility.Visible;
            _storyboard?.Begin();
        }
        else
        {
            _storyboard?.Stop();
            Visibility = Visibility.Collapsed;
        }
    }
}
