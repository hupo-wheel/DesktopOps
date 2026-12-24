namespace DesktopOps.Core.Design.Motion;

/// <summary>
/// GNOME AdwSpinner 风格的平滑圆弧计算：匀速连续旋转，圆弧长度按余弦曲线平滑伸缩；
/// 旋转周期与伸缩周期取整倍数关系，保证任意时刻及循环边界角度连续、无跳变。
/// </summary>
public static class AdwSpinnerMath
{
    /// <summary>旋转一周所需秒数。</summary>
    public const double SingleRevolutionSeconds = 1.2;

    /// <summary>圆弧伸长/收缩一次所需秒数。</summary>
    public const double ArcPulseSeconds = 2.0;

    /// <summary>完整循环秒数（同时整除旋转周期与伸缩周期）。</summary>
    public const double TotalLoopSeconds = 60.0;

    private const double MinArcLength = 0.015 * Math.PI;
    private const double MaxArcLength = 0.9 * Math.PI;
    private const double StartAngleOffset = 0.35 * Math.PI;

    /// <summary>按已运行秒数计算圆弧起止角与跨度（弧度）。</summary>
    /// <param name="elapsedSeconds">动画已运行秒数。</param>
    /// <param name="startAngle">圆弧前端角度（顺时针前进方向）。</param>
    /// <param name="endAngle">圆弧尾端角度。</param>
    /// <param name="spanRadians">圆弧跨度（始终为正）。</param>
    public static void ComputeAngles(
        double elapsedSeconds,
        out double startAngle,
        out double endAngle,
        out double spanRadians)
    {
        var wrappedTime = elapsedSeconds % TotalLoopSeconds;
        if (wrappedTime < 0)
        {
            wrappedTime += TotalLoopSeconds;
        }

        var rotation = 2 * Math.PI * wrappedTime / SingleRevolutionSeconds;
        var pulse = 2 * Math.PI * wrappedTime / ArcPulseSeconds;
        var pulse01 = 0.5 - 0.5 * Math.Cos(pulse);
        var span = MinArcLength + (MaxArcLength - MinArcLength) * pulse01;

        // 尾端匀速旋转；前端 = 尾端 + 跨度。伸缩导数绝对值始终小于旋转角速度，前端也保持正向转动。
        endAngle = rotation + StartAngleOffset;
        startAngle = endAngle + span;
        spanRadians = span;
    }
}
