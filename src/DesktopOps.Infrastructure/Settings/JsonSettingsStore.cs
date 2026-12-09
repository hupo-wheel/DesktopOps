using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Settings;

namespace DesktopOps.Infrastructure.Settings;

/// <summary>基于 settings.json 的设置存储；损坏或缺失时回退默认值。</summary>
public sealed class JsonSettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _filePath;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建设置存储。</summary>
    /// <param name="filePath">设置文件路径。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public JsonSettingsStore(string filePath, IStructuredLogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
        _logger = logger;
    }

    /// <summary>设置文件路径。</summary>
    public string FilePath => _filePath;

    /// <summary>读取设置。</summary>
    /// <returns>设置；文件缺失或损坏时返回默认值。</returns>
    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return new AppSettings();
            }

            var text = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize<AppSettings>(text, Options) ?? new AppSettings();
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or JsonException
                or NotSupportedException)
        {
            LogFailure("settings.load.failed", exception.Message);
            return new AppSettings();
        }
    }

    /// <summary>保存设置；失败时仅记录日志，不抛异常。</summary>
    /// <param name="settings">设置。</param>
    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = _filePath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(settings, Options));
            File.Move(tempPath, _filePath, overwrite: true);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or JsonException
                or NotSupportedException)
        {
            LogFailure("settings.save.failed", exception.Message);
        }
    }

    private void LogFailure(string message, string exception)
    {
        var logger = _logger;
        if (logger is null)
        {
            return;
        }

        // 设置读写失败不阻塞界面，日志以即发即忘方式写入。
        _ = logger.LogAsync(
            LogEntry.Create(LogLevel.Warning, message, properties: null, exception: exception),
            CancellationToken.None);
    }
}
