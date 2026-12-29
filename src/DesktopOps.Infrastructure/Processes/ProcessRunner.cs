using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using DesktopOps.Core.Logging;

namespace DesktopOps.Infrastructure.Processes;

/// <summary>基于 <see cref="Process"/> 的异步进程执行器。</summary>
public sealed class ProcessRunner : IProcessRunner
{
    private static readonly Regex UrlCredentialRegex = new(
        @"(?<=://)[^/\s:@]+:[^/\s@]+@",
        RegexOptions.Compiled);

    private static readonly Regex SecretValueRegex = new(
        @"(?i)\b(password|passwd|pwd|token|secret|api[_-]?key|authorization)(\s*[=:]\s*)([^\s;,]+)",
        RegexOptions.Compiled);

    private readonly IStructuredLogger? _logger;

    /// <summary>创建进程执行器。</summary>
    /// <param name="logger">结构化日志器（可选）。</param>
    public ProcessRunner(IStructuredLogger? logger = null)
    {
        _logger = logger;
    }

    /// <summary>系统 OEM 代码页（zh-CN 为 936）；子进程控制台工具按此编码输出。</summary>
    private static Encoding GetOemEncoding()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding((int)GetOEMCP());
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
        catch (NotSupportedException)
        {
            return Encoding.UTF8;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    /// <inheritdoc />
    public async Task<ProcessResult> RunAsync(
        ProcessRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.FileName))
        {
            throw new ArgumentException("可执行文件不能为空。", nameof(request));
        }

        if (request.Timeout is { } timeout && timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "超时必须大于 0。");
        }

        cancellationToken.ThrowIfCancellationRequested();

        var commandLine = request.ToCommandLine();
        var loggedCommandLine = RedactForLog(commandLine);
        var startedAt = Stopwatch.GetTimestamp();
        await LogAsync(LogLevel.Information, "process.started", new Dictionary<string, object?>
        {
            ["command"] = loggedCommandLine,
            ["workingDirectory"] = request.WorkingDirectory
        }).ConfigureAwait(false);

        var outputEncoding = request.OutputEncoding ?? GetOemEncoding();
        var isBatchFile = IsWindowsBatchFile(request.FileName);
        var startInfo = new ProcessStartInfo(isBatchFile ? GetCommandInterpreter() : request.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = outputEncoding,
            StandardErrorEncoding = outputEncoding
        };

        if (!string.IsNullOrWhiteSpace(request.WorkingDirectory))
        {
            startInfo.WorkingDirectory = request.WorkingDirectory;
        }

        if (isBatchFile)
        {
            // CreateProcess 不能直接执行 .cmd/.bat；经 cmd.exe 解释，参数仍逐个加引号与转义，不接受引号/换行注入。
            startInfo.Arguments = BuildBatchArguments(request.FileName, request.Arguments);
        }
        else
        {
            foreach (var argument in request.Arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
        }

        if (request.Environment is not null)
        {
            foreach (var pair in request.Environment)
            {
                startInfo.Environment[pair.Key] = pair.Value;
            }
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"进程未能启动：{(commandLine)}");
        }

        var standardOutputTask = ReadStandardOutputAsync(process.StandardOutput, request.StandardOutputReceived);
        var standardErrorTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var timeoutCts = request.Timeout is { } value ? new CancellationTokenSource(value) : null;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeoutCts?.Token ?? CancellationToken.None);

        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = timeoutCts?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested;
            TryKill(process);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            if (!timedOut)
            {
                throw;
            }
        }

        var standardOutput = await standardOutputTask.ConfigureAwait(false);
        var standardError = await standardErrorTask.ConfigureAwait(false);
        var result = new ProcessResult(
            process.ExitCode,
            standardOutput,
            standardError,
            Stopwatch.GetElapsedTime(startedAt),
            timedOut);

        var completedProperties = new Dictionary<string, object?>
        {
            ["command"] = loggedCommandLine,
            ["exitCode"] = result.ExitCode,
            ["durationMs"] = result.Duration.TotalMilliseconds,
            ["timedOut"] = result.TimedOut
        };
        if (!string.IsNullOrWhiteSpace(standardOutput))
        {
            completedProperties["output"] = ClipEcho(RedactForLog(standardOutput), 2000);
        }

        if (!string.IsNullOrWhiteSpace(standardError))
        {
            completedProperties["errorOutput"] = ClipEcho(RedactForLog(standardError), 1000);
        }

        await LogAsync(
            result.Succeeded ? LogLevel.Information : LogLevel.Warning,
            "process.completed",
            completedProperties).ConfigureAwait(false);

        return result;
    }

    private static async Task<string> ReadStandardOutputAsync(StreamReader reader, Action<string>? observer)
    {
        var builder = new StringBuilder();
        var buffer = new char[2048];
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
            if (read == 0)
            {
                return builder.ToString();
            }

            var chunk = new string(buffer, 0, read);
            builder.Append(chunk);
            if (observer is null)
            {
                continue;
            }

            try
            {
                observer(chunk);
            }
            catch (Exception)
            {
                // 进度观察不得影响进程输出捕获或退出码。
            }
        }
    }

    /// <summary>对日志文本做基础脱敏：URL userinfo 与常见键值凭据。</summary>
    public static string RedactForLog(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var redacted = UrlCredentialRegex.Replace(text, "***@");
        return SecretValueRegex.Replace(redacted, "$1$2***");
    }

    private static bool IsWindowsBatchFile(string fileName)
        => fileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

    private static string GetCommandInterpreter()
    {
        var comspec = Environment.GetEnvironmentVariable("ComSpec");
        return string.IsNullOrWhiteSpace(comspec) ? "cmd.exe" : comspec;
    }

    private static string BuildBatchArguments(string batchPath, IReadOnlyList<string> arguments)
    {
        var builder = new StringBuilder();
        builder.Append(QuoteBatchToken(batchPath));
        foreach (var argument in arguments)
        {
            builder.Append(' ').Append(QuoteBatchToken(argument));
        }

        // /s 去掉最外层引号，剩余 "批处理" "参数1" ... 交给批处理；/v:off 禁止延迟展开。
        return "/d /s /v:off /c \"" + builder + "\"";
    }

    private static string QuoteBatchToken(string value)
    {
        if (value.IndexOfAny(['"', '\r', '\n', '\0']) >= 0)
        {
            throw new ArgumentException("批处理路径或参数不能包含双引号、换行符或空字符。", nameof(value));
        }

        // cmd 在双引号内仍处理 ^ 与 %：先转义 ^，再转义 %，保证字面量原样传入。
        var escaped = value
            .Replace("^", "^^", StringComparison.Ordinal)
            .Replace("%", "^%", StringComparison.Ordinal);
        return "\"" + escaped + "\"";
    }

    private static string ClipEcho(string text, int maxChars)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= maxChars ? trimmed : trimmed[..maxChars] + "…";
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
        catch (NotSupportedException)
        {
        }
    }

    private Task LogAsync(
        LogLevel level,
        string message,
        IReadOnlyDictionary<string, object?>? properties = null,
        string? exception = null)
        => _logger?.LogAsync(
            LogEntry.Create(level, message, null, properties, exception),
            CancellationToken.None) ?? Task.CompletedTask;
}
