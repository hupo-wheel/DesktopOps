using DesktopOps.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace DesktopOps.App.Controls;

/// <summary>GNOME 风格加载指示：12 根圆头短条沿圆环渐隐排布并绕中心匀速顺时针旋转，<see cref="IsActive"/> 为 false 时停止并隐藏。</summary>
public sealed partial class GnomeSpinner : UserControl
{
    private const int SegmentCount = 12;
    private const double Size = 24;
    private const double SegmentLength = 6.2;
    private const double SegmentThickness = 2.8;
    private const string BrushResourceKey = "TextFillColorSecondaryBrush";

    /// <summary>是否正在加载。</summary>
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive),
        typeof(bool),
        typeof(GnomeSpinner),
        new PropertyMetadata(false, OnIsActiveChanged));

    private readonly List<Rectangle> _segments = [];
    private Storyboard? _storyboard;

    /// <summary>初始化 GNOME 风格加载圆环。</summary>
    public GnomeSpinner()
    {
        InitializeComponent();
        BuildSegments();
        ActualThemeChanged += (_, _) => RefreshBrush();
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
        var brush = ResolveBrush();
        var radius = Size / 2 - SegmentLength / 2;
        var center = Size / 2;
        for (var i = 0; i < SegmentCount; i++)
        {
            var angle = i * (360.0 / SegmentCount);
            var radians = angle * Math.PI / 180.0;
            var segment = new Rectangle
            {
                Width = SegmentThickness,
                Height = SegmentLength,
                RadiusX = SegmentThickness / 2,
                RadiusY = SegmentThickness / 2,
                Fill = brush,
                Opacity = 0.15 + 0.85 * ((i + 1) / (double)SegmentCount),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform { Angle = angle }
            };
            Canvas.SetLeft(segment, center + radius * Math.Sin(radians) - SegmentThickness / 2);
            Canvas.SetTop(segment, center - radius * Math.Cos(radians) - SegmentLength / 2);
            SegmentsHost.Children.Add(segment);
            _segments.Add(segment);
        }

        var transform = new CompositeTransform { Rotation = 0 };
        SegmentsHost.RenderTransformOrigin = new Point(0.5, 0.5);
        SegmentsHost.RenderTransform = transform;

        var animation = new DoubleAnimation
        {
            From = 0,
            To = 360,
            Duration = new Duration(TimeSpan.FromSeconds(1)),
            RepeatBehavior = RepeatBehavior.Forever,
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(animation, transform);
        Storyboard.SetTargetProperty(animation, "Rotation");
        _storyboard = new Storyboard();
        _storyboard.Children.Add(animation);
    }

    private static Brush? ResolveBrush()
        => Application.Current.Resources[BrushResourceKey] as Brush;

    private void RefreshBrush()
    {
        var brush = ResolveBrush();
        if (brush is null)
        {
            return;
        }

        foreach (var segment in _segments)
        {
            segment.Fill = brush;
        }
    }

    private void UpdateState()
    {
        if (IsActive)
        {
            RefreshBrush();
            Visibility = Visibility.Visible;
            if (MotionPreferences.AnimationsEnabled)
            {
                _storyboard?.Begin();
            }
            else
            {
                _storyboard?.Stop();
            }
        }
        else
        {
            _storyboard?.Stop();
            Visibility = Visibility.Collapsed;
        }
    }
}
