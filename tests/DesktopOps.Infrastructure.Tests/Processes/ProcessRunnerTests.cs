using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Processes;

public sealed class ProcessRunnerTests
{
    private static string CommandInterpreter
        => Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";

    [Fact]
    public async Task Captures_Standard_Output_And_Exit_Code()
    {
        var runner = new ProcessRunner();
        var request = new ProcessRequest
        {
            FileName = CommandInterpreter,
            Arguments = ["/d", "/c", "echo hello"],
            Timeout = TimeSpan.FromSeconds(10)
        };

        var result = await runner.RunAsync(request);

        result.ExitCode.Should().Be(0);
        result.Succeeded.Should().BeTrue();
        result.StandardOutput.Should().Contain("hello");
        result.TimedOut.Should().BeFalse();
    }

    [Fact]
    public async Task Captures_Standard_Error_And_NonZero_Exit_Code()
    {
        var runner = new ProcessRunner();
        var request = new ProcessRequest
        {
            FileName = CommandInterpreter,
            Arguments = ["/d", "/c", "echo oops 1>&2 & exit 4"],
            Timeout = TimeSpan.FromSeconds(10)
        };

        var result = await runner.RunAsync(request);

        result.ExitCode.Should().Be(4);
        result.Succeeded.Should().BeFalse();
        result.StandardError.Should().Contain("oops");
    }

    [Fact]
    public async Task Returns_TimedOut_Result_And_Kills_Process()
    {
        var runner = new ProcessRunner();
        var request = new ProcessRequest
        {
            FileName = CommandInterpreter,
            Arguments = ["/d", "/c", "ping -n 20 127.0.0.1 >nul"],
            Timeout = TimeSpan.FromMilliseconds(250)
        };

        var result = await runner.RunAsync(request);

        result.TimedOut.Should().BeTrue();
        result.Succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task Decodes_Console_Output_Using_Oem_Code_Page()
    {
        var runner = new ProcessRunner();
        var request = new ProcessRequest
        {
            FileName = CommandInterpreter,
            Arguments = ["/d", "/c", "chcp 936>nul & echo 磁盘测试"],
            Timeout = TimeSpan.FromSeconds(10)
        };

        var result = await runner.RunAsync(request);

        result.ExitCode.Should().Be(0);
        result.StandardOutput.Should().Contain("磁盘测试");
    }

    [Fact]
    public async Task Streams_Standard_Output_To_Observer_And_Still_Captures_Result()
    {
        var runner = new ProcessRunner();
        var received = new List<string>();
        var request = new ProcessRequest
        {
            FileName = CommandInterpreter,
            Arguments = ["/d", "/c", "echo first & echo second"],
            Timeout = TimeSpan.FromSeconds(10),
            StandardOutputReceived = received.Add
        };

        var result = await runner.RunAsync(request);

        result.StandardOutput.Should().Contain("first").And.Contain("second");
        string.Concat(received).Should().Contain("first").And.Contain("second");
    }

    [Fact]
    public void CommandLine_Preview_Quotes_Arguments_With_Spaces()
    {
        var request = new ProcessRequest
        {
            FileName = @"C:\Program Files\dism.exe",
            Arguments = [@"/Image:C:\Mount Path", "/Add-Driver"]
        };

        var commandLine = request.ToCommandLine();

        commandLine.Should().Contain(@"""C:\Program Files\dism.exe""");
        commandLine.Should().Contain(@"""/Image:C:\Mount Path""");
        commandLine.Should().Contain("/Add-Driver");
    }

    [Fact]
    public async Task Executes_Batch_Files_With_Arguments_And_Metacharacters()
    {
        var directory = Path.Combine(Path.GetTempPath(), "desktopops-batch-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var scriptPath = Path.Combine(directory, "echo args.cmd");
            File.WriteAllText(
                scriptPath,
                "@echo off\r\necho [%~1]\r\necho %2\r\necho [%~3]\r\nexit /b 7\r\n");
            var runner = new ProcessRunner();
            var request = new ProcessRequest
            {
                FileName = scriptPath,
                Arguments = ["https://example.test/a%20b", "a&b|c", "plain arg"],
                Timeout = TimeSpan.FromSeconds(10)
            };

            var result = await runner.RunAsync(request);

            result.ExitCode.Should().Be(7);
            result.StandardOutput.Should().Contain("[https://example.test/a%20b]");
            result.StandardOutput.Should().Contain("\"a&b|c\"");
            result.StandardOutput.Should().Contain("[plain arg]");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Redacts_Credentials_In_Logged_Command_And_Output()
    {
        var logger = new CapturingLogger();
        var runner = new ProcessRunner(logger);
        var request = new ProcessRequest
        {
            FileName = CommandInterpreter,
            Arguments = ["/d", "/c", "echo https://user:secretpass@example.test/path token=abc123"],
            Timeout = TimeSpan.FromSeconds(10)
        };

        await runner.RunAsync(request);

        var loggedText = string.Join("\n", logger.Entries.SelectMany(entry =>
            (entry.Properties?.Values ?? []).Select(value => value?.ToString())
            .Prepend(entry.Message)
            .Prepend(entry.Exception)));
        loggedText.Should().NotContain("secretpass");
        loggedText.Should().NotContain("abc123");
        loggedText.Should().Contain("<redacted:sha256:").And.Contain("@");
        loggedText.Should().Contain("token=<redacted:sha256:");
        loggedText.Should().NotContain("***@");
    }

    private sealed class CapturingLogger : IStructuredLogger
    {
        public List<LogEntry> Entries { get; } = [];

        public Task LogAsync(LogEntry entry, CancellationToken cancellationToken = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Rejects_Batch_Arguments_Containing_Quotes()
    {
        var runner = new ProcessRunner();
        var request = new ProcessRequest
        {
            FileName = "sample.cmd",
            Arguments = ["has \"quote\""]
        };

        var act = () => runner.RunAsync(request);

        await act.Should().ThrowAsync<ArgumentException>();
    }
}
