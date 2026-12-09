using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DesktopOps.Core.Remote;

namespace DesktopOps.Infrastructure.Configuration.P4B;

/// <summary>一次远程调用的证据记录。</summary>
public sealed class P4BCallRecord
{
    /// <summary>脚本名称。</summary>
    public string? Name { get; set; }

    /// <summary>目标主机。</summary>
    public string? Target { get; set; }

    /// <summary>脚本 SHA256（命令摘要，避免记录全文）。</summary>
    public string? ScriptSha256 { get; set; }

    /// <summary>脚本长度（字符）。</summary>
    public int ScriptLength { get; set; }

    /// <summary>开始时间（UTC）。</summary>
    public DateTimeOffset StartedAtUtc { get; set; }

    /// <summary>耗时毫秒。</summary>
    public double DurationMs { get; set; }

    /// <summary>退出码。</summary>
    public int ExitCode { get; set; }

    /// <summary>尝试次数。</summary>
    public int Attempts { get; set; }

    /// <summary>是否成功。</summary>
    public bool Succeeded { get; set; }

    /// <summary>失败说明。</summary>
    public string? Message { get; set; }

    /// <summary>标准输出摘要。</summary>
    public string? StandardOutput { get; set; }

    /// <summary>标准错误摘要。</summary>
    public string? StandardError { get; set; }

    /// <summary>目标机返回的 JSON。</summary>
    public string? Json { get; set; }
}

/// <summary>生产证据录制器：每次远程调用落盘 calls/*.json 与 commands.jsonl。</summary>
public sealed class EvidenceRemoteExecutor : IRemoteExecutor
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly IRemoteExecutor _inner;
    private readonly string _callsDirectory;
    private readonly string _commandsPath;
    private int _sequence;

    /// <summary>创建录制器。</summary>
    /// <param name="inner">底层执行器。</param>
    /// <param name="evidenceDirectory">证据目录。</param>
    public EvidenceRemoteExecutor(IRemoteExecutor inner, string evidenceDirectory)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentException.ThrowIfNullOrWhiteSpace(evidenceDirectory);
        _inner = inner;
        var root = Path.GetFullPath(evidenceDirectory);
        _callsDirectory = Path.Combine(root, "calls");
        _commandsPath = Path.Combine(root, "commands.jsonl");
        Directory.CreateDirectory(_callsDirectory);
    }

    /// <inheritdoc />
    public RemoteTarget Target => _inner.Target;

    /// <inheritdoc />
    public async Task<RemoteResult> RunAsync(
        RemoteRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var startedAt = DateTimeOffset.UtcNow;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await _inner.RunAsync(request, cancellationToken).ConfigureAwait(false);
        watch.Stop();

        var record = new P4BCallRecord
        {
            Name = request.Name,
            Target = _inner.Target.Host + ":" + _inner.Target.Port,
            ScriptSha256 = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(request.ScriptText))).ToLowerInvariant(),
            ScriptLength = request.ScriptText.Length,
            StartedAtUtc = startedAt,
            DurationMs = watch.Elapsed.TotalMilliseconds,
            ExitCode = result.ExitCode,
            Attempts = result.Attempts,
            Succeeded = result.Succeeded,
            Message = result.Message,
            StandardOutput = Truncate(result.StandardOutput, 4000),
            StandardError = Truncate(result.StandardError, 4000),
            Json = result.Json
        };

        var sequence = Interlocked.Increment(ref _sequence);
        var baseName = Sanitize(request.Name) + "-" + sequence.ToString("000", CultureInfo.InvariantCulture);
        var json = JsonSerializer.Serialize(record, Options);
        await File.WriteAllTextAsync(
            Path.Combine(_callsDirectory, baseName + ".json"),
            json,
            Utf8NoBom,
            CancellationToken.None).ConfigureAwait(false);
        await File.AppendAllTextAsync(
            _commandsPath,
            JsonSerializer.Serialize(record, CompactOptions) + Environment.NewLine,
            Utf8NoBom,
            CancellationToken.None).ConfigureAwait(false);
        return result;
    }

    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static string Sanitize(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            builder.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_');
        }

        return builder.Length == 0 ? "call" : builder.ToString();
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}
