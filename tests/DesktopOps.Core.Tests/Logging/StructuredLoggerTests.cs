using DesktopOps.Core.Logging;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Logging;

public sealed class StructuredLoggerTests
{
    [Fact]
    public async Task Sends_Entry_To_All_Sinks()
    {
        var first = new InMemoryLogSink();
        var second = new InMemoryLogSink();
        var logger = new StructuredLogger([first, second]);
        var entry = LogEntry.Create(LogLevel.Information, "hello", "step-1");

        await logger.LogAsync(entry);

        first.Snapshot().Should().ContainSingle().Which.Should().Be(entry);
        second.Snapshot().Should().ContainSingle().Which.Should().Be(entry);
    }

    [Fact]
    public async Task Continues_When_A_Sink_Fails()
    {
        var healthy = new InMemoryLogSink();
        var logger = new StructuredLogger([new ThrowingSink(), healthy]);

        await logger.LogAsync(LogEntry.Create(LogLevel.Warning, "still logged"));

        healthy.Snapshot().Should().ContainSingle();
    }

    [Fact]
    public async Task InMemory_Sink_Trims_To_Capacity()
    {
        var sink = new InMemoryLogSink(capacity: 2);

        await sink.WriteAsync(LogEntry.Create(LogLevel.Information, "one"));
        await sink.WriteAsync(LogEntry.Create(LogLevel.Information, "two"));
        await sink.WriteAsync(LogEntry.Create(LogLevel.Information, "three"));

        sink.Snapshot().Select(entry => entry.Message).Should().Equal("two", "three");
    }

    private sealed class ThrowingSink : IStructuredLogSink
    {
        public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken = default)
            => Task.FromException(new IOException("sink unavailable"));
    }
}
