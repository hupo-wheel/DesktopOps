using DesktopOps.App.Services;
using FluentAssertions;

namespace DesktopOps.App.Tests;

public sealed class WindowShutdownCoordinatorTests
{
    [Fact]
    public async Task HandleClosing_Cancels_And_Runs_Cleanup_Once_Then_Detaches_And_Closes()
    {
        var coordinator = new WindowShutdownCoordinator(TimeSpan.FromSeconds(2));
        var cancels = 0;
        var shutdowns = 0;
        var detaches = 0;
        var closes = 0;
        var cleanupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = coordinator.HandleClosingAsync(
            () => Interlocked.Increment(ref cancels),
            async _ =>
            {
                Interlocked.Increment(ref shutdowns);
                cleanupStarted.TrySetResult();
                await cleanupGate.Task;
            },
            () => Interlocked.Increment(ref detaches),
            () => Interlocked.Increment(ref closes));
        await cleanupStarted.Task;

        var secondHandled = await coordinator.HandleClosingAsync(
            () => Interlocked.Increment(ref cancels),
            _ => Task.CompletedTask,
            () => Interlocked.Increment(ref detaches),
            () => Interlocked.Increment(ref closes));

        secondHandled.Should().BeTrue();
        cancels.Should().Be(2);
        shutdowns.Should().Be(1);
        detaches.Should().Be(0);
        closes.Should().Be(0);
        coordinator.Phase.Should().Be(ShutdownPhase.ShuttingDown);

        cleanupGate.SetResult();
        (await first).Should().BeTrue();

        shutdowns.Should().Be(1);
        detaches.Should().Be(1);
        closes.Should().Be(1);
        coordinator.Phase.Should().Be(ShutdownPhase.Completed);

        var thirdHandled = await coordinator.HandleClosingAsync(
            () => Interlocked.Increment(ref cancels),
            _ => Task.CompletedTask,
            () => Interlocked.Increment(ref detaches),
            () => Interlocked.Increment(ref closes));
        thirdHandled.Should().BeFalse();
        cancels.Should().Be(2);
        detaches.Should().Be(1);
        closes.Should().Be(1);
    }

    [Fact]
    public async Task HandleClosing_Still_Detaches_And_Closes_When_Cleanup_Throws()
    {
        var coordinator = new WindowShutdownCoordinator(TimeSpan.FromSeconds(2));
        var detaches = 0;
        var closes = 0;

        var handled = await coordinator.HandleClosingAsync(
            () => { },
            _ => throw new InvalidOperationException("boom"),
            () => Interlocked.Increment(ref detaches),
            () => Interlocked.Increment(ref closes));

        handled.Should().BeTrue();
        detaches.Should().Be(1);
        closes.Should().Be(1);
        coordinator.LastResult!.Error.Should().BeOfType<InvalidOperationException>();
        coordinator.LastResult.TimedOut.Should().BeFalse();
    }

    [Fact]
    public async Task HandleClosing_Times_Out_And_Closes_When_Cleanup_Hangs()
    {
        var coordinator = new WindowShutdownCoordinator(TimeSpan.FromMilliseconds(80));
        var closes = 0;
        var cleanupCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handled = await coordinator.HandleClosingAsync(
            () => { },
            async cancellationToken =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    cleanupCanceled.TrySetResult();
                    throw;
                }
            },
            () => { },
            () => Interlocked.Increment(ref closes));

        handled.Should().BeTrue();
        closes.Should().Be(1);
        coordinator.Phase.Should().Be(ShutdownPhase.Completed);
        coordinator.LastResult!.TimedOut.Should().BeTrue();
        await cleanupCanceled.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }
}
