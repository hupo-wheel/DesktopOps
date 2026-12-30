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

    [Fact]
    public async Task Redacts_Credentials_At_Pipeline_For_All_Sinks()
    {
        var first = new InMemoryLogSink();
        var second = new InMemoryLogSink();
        var logger = new StructuredLogger([first, second]);
        var entry = LogEntry.Create(
            LogLevel.Warning,
            "<Password>P@ssw0rd!</Password> {\"token\":\"tok-xyz\"} https://alice:url-pass@example.test",
            properties: new Dictionary<string, object?> { ["password"] = "prop-secret" },
            exception: "--password bare-secret");

        await logger.LogAsync(entry);

        foreach (var sink in new[] { first, second })
        {
            var stored = sink.Snapshot().Should().ContainSingle().Which;
            var serialized = System.Text.Json.JsonSerializer.Serialize(stored);
            serialized.Should().NotContain("P@ssw0rd!").And.NotContain("tok-xyz")
                .And.NotContain("url-pass").And.NotContain("prop-secret").And.NotContain("bare-secret");
            stored.Message.Should().Contain("<redacted:sha256:").And.Contain("<redacted:sha256:").And.Contain("@");
            stored.Message.Should().NotContain("***@");
            stored.Properties!["password"]!.ToString().Should().StartWith("<redacted:sha256:");
        }
    }

    private sealed class ThrowingSink : IStructuredLogSink
    {
        public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken = default)
            => Task.FromException(new IOException("sink unavailable"));
    }
}
