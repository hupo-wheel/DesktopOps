using System.Globalization;
using System.Text.Json;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Remote;

namespace DesktopOps.Integration.Tests;

/// <summary>记录每次远程调用到证据目录的装饰器。</summary>
public sealed class RecordingRemoteExecutor : IRemoteExecutor
{
    private static readonly AsyncLocal<string?> CurrentCase = new();
    private static readonly JsonSerializerOptions IndentedOptions = new() { WriteIndented = true };

    private readonly IRemoteExecutor _inner;
    private readonly string _directory;
    private readonly object _gate = new();
    private int _counter;

    public RecordingRemoteExecutor(IRemoteExecutor inner, string evidenceDirectory)
    {
        _inner = inner;
        _directory = evidenceDirectory;
        Directory.CreateDirectory(Path.Combine(_directory, "calls"));
    }

    public RemoteTarget Target => _inner.Target;

    public static IDisposable BeginCase(string caseId)
    {
        var previous = CurrentCase.Value;
        CurrentCase.Value = caseId;
        return new CaseRestore(previous);
    }

    public async Task<RemoteResult> RunAsync(
        RemoteRequest request,
        CancellationToken cancellationToken = default)
    {
        var caseId = CurrentCase.Value ?? "unscoped";
        var startedAt = DateTimeOffset.UtcNow;
        var result = await _inner.RunAsync(request, cancellationToken).ConfigureAwait(false);

        var record = new
        {
            time = startedAt,
            caseId,
            name = request.Name,
            target = Target.Host,
            port = Target.Port,
            succeeded = result.Succeeded,
            exitCode = result.ExitCode,
            attempts = result.Attempts,
            durationMs = result.Duration.TotalMilliseconds,
            stdoutLength = result.StandardOutput.Length,
            stderrLength = result.StandardError.Length,
            message = LogRedactor.RedactText(result.Message)
        };
        var sanitizedResult = result with
        {
            Json = LogRedactor.RedactAndTruncate(result.Json, 100_000),
            StandardOutput = LogRedactor.RedactAndTruncate(result.StandardOutput, 4000) ?? string.Empty,
            StandardError = LogRedactor.RedactAndTruncate(result.StandardError, 4000) ?? string.Empty,
            Message = LogRedactor.RedactText(result.Message)
        };

        lock (_gate)
        {
            File.AppendAllText(
                Path.Combine(_directory, "commands.jsonl"),
                JsonSerializer.Serialize(record) + Environment.NewLine);

            var callIndex = Interlocked.Increment(ref _counter);
            var callPath = Path.Combine(
                _directory,
                "calls",
                string.Create(CultureInfo.InvariantCulture, $"{caseId}-{callIndex:D3}.json"));
            File.WriteAllText(
                callPath,
                JsonSerializer.Serialize(
                    new
                    {
                        request = new
                        {
                            request.Name,
                            ScriptText = LogRedactor.RedactText(request.ScriptText)
                        },
                        result = sanitizedResult
                    },
                    IndentedOptions));
        }

        return result;
    }

    private sealed class CaseRestore(string? previous) : IDisposable
    {
        public void Dispose() => CurrentCase.Value = previous;
    }
}
