using System.Text.Json;
using DesktopOps.Core.Remote;
using DesktopOps.Infrastructure.Configuration.P4B;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Configuration.P4B;

public sealed class EvidenceRemoteExecutorTests
{
    [Fact]
    public async Task Redacts_Secrets_Before_Truncating_And_Persisting_Evidence()
    {
        var temp = Path.Combine(Path.GetTempPath(), "dops-evidence-" + Guid.NewGuid().ToString("N"));
        try
        {
            var standardOutput = new string('a', 3940) + " password=\"" + new string('s', 100) + "\"";
            var inner = new StubExecutor(new RemoteResult(
                Succeeded: false,
                ExitCode: 1,
                Json: "{\"password\":\"json-secret\",\"url\":\"https://u:pass@host/x\"}",
                StandardOutput: standardOutput,
                StandardError: "token=stderr-secret",
                Duration: TimeSpan.FromMilliseconds(5),
                Attempts: 1,
                Message: "--password message-secret"));
            using var executor = new EvidenceRemoteExecutor(inner, temp);

            await executor.RunAsync(new RemoteRequest("secret-test", "echo token=script-secret"));

            var commands = await File.ReadAllTextAsync(Path.Combine(temp, "commands.jsonl"));
            var callFiles = Directory.GetFiles(Path.Combine(temp, "calls"), "*.json");
            callFiles.Should().ContainSingle();
            var call = await File.ReadAllTextAsync(callFiles[0]);
            foreach (var stored in new[] { commands, call })
            {
                stored.Should().NotContain("json-secret")
                    .And.NotContain("pass@")
                    .And.NotContain("stderr-secret")
                    .And.NotContain("message-secret")
                    .And.NotContain("ssss")
                    .And.NotContain("script-secret");
                stored.Should().Contain("redacted:sha256:");
            }
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                Directory.Delete(temp, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Concurrent_Calls_Write_Valid_Serialized_Evidence()
    {
        var temp = Path.Combine(Path.GetTempPath(), "dops-evidence-" + Guid.NewGuid().ToString("N"));
        try
        {
            var inner = new StubExecutor(new RemoteResult(
                true,
                0,
                "{}",
                "ok",
                string.Empty,
                TimeSpan.FromMilliseconds(1),
                1));
            using var executor = new EvidenceRemoteExecutor(inner, temp);

            await Task.WhenAll(Enumerable.Range(0, 8).Select(index =>
                executor.RunAsync(new RemoteRequest("parallel-" + index, "echo ok"))));

            var lines = (await File.ReadAllLinesAsync(Path.Combine(temp, "commands.jsonl")))
                .Where(line => line.Length > 0)
                .ToArray();
            lines.Should().HaveCount(8);
            foreach (var line in lines)
            {
                using var document = JsonDocument.Parse(line);
                document.RootElement.GetProperty("name").GetString().Should().StartWith("parallel-");
            }
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                Directory.Delete(temp, recursive: true);
            }
        }
    }

    private sealed class StubExecutor(RemoteResult result) : IRemoteExecutor
    {
        public RemoteTarget Target { get; } = new("127.0.0.1", 5985);

        public Task<RemoteResult> RunAsync(RemoteRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(result);
    }
}
