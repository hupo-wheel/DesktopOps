using DesktopOps.Core.Design.Motion;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Design.Motion;

public sealed class AdwSpinnerMathTests
{
    [Fact]
    public void ArcSpan_StayWithinMinAndMaxBounds_AcrossFullLoop()
    {
        for (var i = 0; i <= 20_000; i++)
        {
            var time = AdwSpinnerMath.TotalLoopSeconds * i / 20_000;
            AdwSpinnerMath.ComputeAngles(time, out _, out _, out var span);

            span.Should().BeInRange(0.01 * Math.PI, 0.9 * Math.PI);
        }
    }

    [Fact]
    public void LoopBoundary_IsSeamless()
    {
        AdwSpinnerMath.ComputeAngles(0, out var startAtZero, out var endAtZero, out _);
        AdwSpinnerMath.ComputeAngles(AdwSpinnerMath.TotalLoopSeconds, out var startAtLoop, out var endAtLoop, out _);

        startAtLoop.Should().BeApproximately(startAtZero, 1e-9);
        endAtLoop.Should().BeApproximately(endAtZero, 1e-9);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(AdwSpinnerMath.SingleRevolutionSeconds)]
    [InlineData(AdwSpinnerMath.ArcPulseSeconds)]
    [InlineData(AdwSpinnerMath.TotalLoopSeconds - 0.00001)]
    [InlineData(AdwSpinnerMath.TotalLoopSeconds)]
    public void Angles_Are_Continuous_At_Period_And_Loop_Boundaries(double time)
    {
        const double delta = 0.00001;
        AdwSpinnerMath.ComputeAngles(time, out var start, out var end, out var span);
        AdwSpinnerMath.ComputeAngles(time + delta, out var nextStart, out var nextEnd, out var nextSpan);

        AngularDelta(start, nextStart).Should().BeLessThan(0.001);
        AngularDelta(end, nextEnd).Should().BeLessThan(0.001);
        Math.Abs(nextSpan - span).Should().BeLessThan(0.001);
    }

    private static double AngularDelta(double a, double b)
        => Math.Abs(Math.IEEERemainder(b - a, 2 * Math.PI));

    [Fact]
    public void ArcSweepsClockwiseWithPositiveSpan()
    {
        AdwSpinnerMath.ComputeAngles(0.4, out var start, out var end, out var span);

        span.Should().BePositive();
        (start - end).Should().BeApproximately(span, 1e-9);
    }
}
