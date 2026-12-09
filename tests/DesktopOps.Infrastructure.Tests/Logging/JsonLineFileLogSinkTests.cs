using System.Text.Json;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Logging;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Logging;

public sealed class JsonLineFileLogSinkTests
{
    [Fact]
    public async Task Writes_One_Json_Object_Per_Line()
    {
        using var workspace = new TestWorkspace();
        var logPath = Path.Combine(workspace.Root, "logs", "desktopops.jsonl");
        using var sink = new JsonLineFileLogSink(logPath);
        var properties = new Dictionary<string, object?> { ["stepIndex"] = 2, ["dryRun"] = true };

        await sink.WriteAsync(LogEntry.Create(LogLevel.Information, "first", "step-1", properties));
        await sink.WriteAsync(LogEntry.Create(LogLevel.Warning, "second"));

        var bytes = await File.ReadAllBytesAsync(logPath);
        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        hasBom.Should().BeFalse();

        var lines = await File.ReadAllLinesAsync(logPath);
        lines.Should().HaveCount(2);

        using var first = JsonDocument.Parse(lines[0]);
        first.RootElement.GetProperty("level").GetString().Should().Be("Information");
        first.RootElement.GetProperty("message").GetString().Should().Be("first");
        first.RootElement.GetProperty("stepId").GetString().Should().Be("step-1");
        first.RootElement.GetProperty("properties").GetProperty("dryRun").GetBoolean().Should().BeTrue();

        using var second = JsonDocument.Parse(lines[1]);
        second.RootElement.GetProperty("level").GetString().Should().Be("Warning");
        second.RootElement.GetProperty("message").GetString().Should().Be("second");
    }
}
