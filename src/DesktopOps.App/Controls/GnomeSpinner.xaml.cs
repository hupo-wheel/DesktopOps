using System.Diagnostics;
using DesktopOps.Core.Design.Motion;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace DesktopOps.App.Controls;

/// <summary>GNOME AdwSpinner 风格加载指示：淡色圆环轨道加圆头圆弧旋转伸缩，减少动画时仍保持转动。</summary>
public sealed partial class GnomeSpinner : UserControl
{
    private const double Center = 32;
    private const double Radius = 28;

    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive),
        typeof(bool),
        typeof(GnomeSpinner),
        new PropertyMetadata(false, OnIsActiveChanged));

    private readonly Stopwatch _stopwatch = new();
    private double _elapsedBaseSeconds;
    private bool _subscribed;

    public GnomeSpinner()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        UpdateState();
    }

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    private static void OnIsActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((GnomeSpinner)d).UpdateState();

    private void OnLoaded(object sender, RoutedEventArgs e) => UpdateState();

    private void OnUnloaded(object sender, RoutedEventArgs e) => StopRendering();

    private void UpdateState()
    {
        if (IsActive && IsLoaded)
        {
            Visibility = Visibility.Visible;
            StartRendering();
        }
        else
        {
            Visibility = Visibility.Collapsed;
            StopRendering();
        }
    }

    private void StartRendering()
    {
        RenderFrame(_elapsedBaseSeconds);
        _stopwatch.Restart();
        if (!_subscribed)
        {
            CompositionTarget.Rendering += OnRendering;
            _subscribed = true;
        }
    }

    private void StopRendering()
    {
        if (_subscribed)
        {
            CompositionTarget.Rendering -= OnRendering;
            _subscribed = false;
        }

        if (_stopwatch.IsRunning)
        {
            _elapsedBaseSeconds += _stopwatch.Elapsed.TotalSeconds;
            _stopwatch.Reset();
        }
    }

    private void OnRendering(object? sender, object? args)
        => RenderFrame(_elapsedBaseSeconds + _stopwatch.Elapsed.TotalSeconds);

    private void RenderFrame(double elapsedSeconds)
    {
        AdwSpinnerMath.ComputeAngles(elapsedSeconds, out var startAngle, out var endAngle, out _);

        // 圆弧从尾端顺时针画到前端；跨度上限小于 π，所以 IsLargeArc 恒为 false（XAML 默认值）。
        ArcFigure.StartPoint = PointOnCircle(endAngle);
        ArcSegment.Point = PointOnCircle(startAngle);
    }

    private static Point PointOnCircle(double angle)
        => new(Center + Radius * Math.Cos(angle), Center + Radius * Math.Sin(angle));
}
