using DesktopOps.Infrastructure.Imaging;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Imaging;

public sealed class SharedAppxImageProbeTests
{
    [Fact]
    public async Task ProbeAsync_Concurrent_Calls_For_Same_Image_Share_Single_Underlying_Probe()
    {
        using var workspace = new TestWorkspace();
        var image = workspace.CreateFile("install.wim", "fixture");
        var gate = new TaskCompletionSource<AppxProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inner = new FakeProbe(_ => gate.Task);
        var probe = new SharedAppxImageProbe(inner);

        var first = probe.ProbeAsync(image, 1, "abc");
        var second = probe.ProbeAsync(image, 1, "abc");
        second.Should().BeSameAs(first);
        inner.Calls.Should().Be(1);

        var success = new AppxProbeResult(true, null, [], false, DateTimeOffset.UtcNow);
        gate.SetResult(success);
        var results = await Task.WhenAll(first, second);

        results.Should().OnlyContain(result => result.Succeeded);
        inner.Calls.Should().Be(1);
        probe.TryGetCompleted(image, 1, "abc", out var cached).Should().BeTrue();
        cached.Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task ProbeAsync_After_Success_Returns_Memory_Cache_Without_Calling_Underlying_Again()
    {
        using var workspace = new TestWorkspace();
        var image = workspace.CreateFile("install.wim", "fixture");
        var inner = new FakeProbe(_ => Task.FromResult(
            new AppxProbeResult(true, null, [], false, DateTimeOffset.UtcNow)));
        var probe = new SharedAppxImageProbe(inner);

        var first = await probe.ProbeAsync(image, 2, "sha");
        var second = await probe.ProbeAsync(image, 2, "sha");

        first.Succeeded.Should().BeTrue();
        second.Succeeded.Should().BeTrue();
        inner.Calls.Should().Be(1);
    }

    [Fact]
    public async Task ProbeAsync_Failure_Is_Not_Cached_And_Can_Be_Retried()
    {
        using var workspace = new TestWorkspace();
        var image = workspace.CreateFile("install.wim", "fixture");
        var inner = new FakeProbe(call => Task.FromResult(call == 1
            ? AppxProbeResult.Failed("boom")
            : new AppxProbeResult(true, null, [], false, DateTimeOffset.UtcNow)));
        var probe = new SharedAppxImageProbe(inner);

        var first = await probe.ProbeAsync(image, 1, "sha");
        var second = await probe.ProbeAsync(image, 1, "sha");

        first.Succeeded.Should().BeFalse();
        second.Succeeded.Should().BeTrue();
        inner.Calls.Should().Be(2);
        probe.TryGetCompleted(image, 1, "sha", out _).Should().BeTrue();
    }

    [Fact]
    public async Task ProbeAsync_Different_Index_Does_Not_Share_Result()
    {
        using var workspace = new TestWorkspace();
        var image = workspace.CreateFile("install.wim", "fixture");
        var inner = new FakeProbe(_ => Task.FromResult(
            new AppxProbeResult(true, null, [], false, DateTimeOffset.UtcNow)));
        var probe = new SharedAppxImageProbe(inner);

        await probe.ProbeAsync(image, 1, "sha");
        await probe.ProbeAsync(image, 2, "sha");

        inner.Calls.Should().Be(2);
    }

    private sealed class FakeProbe : IAppxImageProbe
    {
        private readonly Func<int, Task<AppxProbeResult>> _handler;

        public FakeProbe(Func<int, Task<AppxProbeResult>> handler) => _handler = handler;

        public int Calls { get; private set; }

        public Task<AppxProbeResult> ProbeAsync(
            string imagePath,
            int imageIndex,
            string? cacheKey,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return _handler(Calls);
        }
    }
}
