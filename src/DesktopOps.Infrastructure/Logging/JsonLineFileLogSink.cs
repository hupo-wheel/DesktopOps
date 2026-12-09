using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopOps.Core.Logging;

namespace DesktopOps.Infrastructure.Logging;

/// <summary>把结构化日志逐行追加到 JSONL 文件。</summary>
public sealed class JsonLineFileLogSink : IStructuredLogSink, IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _filePath;

    /// <summary>创建 JSONL 文件日志接收器。</summary>
    /// <param name="filePath">日志文件路径。</param>
    public JsonLineFileLogSink(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
    }

    /// <summary>日志文件绝对路径。</summary>
    public string FilePath => _filePath;

    /// <summary>释放写入锁。</summary>
    public void Dispose()
    {
        _gate.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc />
    public async Task WriteAsync(LogEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var json = JsonSerializer.Serialize(entry, SerializerOptions);
        var directory = Path.GetDirectoryName(_filePath);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.AppendAllTextAsync(
                _filePath,
                json + Environment.NewLine,
                Utf8NoBom,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}
