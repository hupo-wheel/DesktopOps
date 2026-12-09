using System.Text.Json;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Registry;

namespace DesktopOps.Infrastructure.Manifests;

/// <summary>从 manifests/registry/*.json 加载离线注册表注入项；非法项被跳过。</summary>
public sealed class RegistryManifestStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly string _manifestDirectory;
    private readonly IStructuredLogger? _logger;
    private IReadOnlyList<RegistryValueSpec>? _cache;

    /// <summary>创建注册表清单存储。</summary>
    /// <param name="manifestDirectory">清单目录。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public RegistryManifestStore(string manifestDirectory, IStructuredLogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestDirectory);
        _manifestDirectory = manifestDirectory;
        _logger = logger;
    }

    /// <summary>清单目录。</summary>
    public string ManifestDirectory => _manifestDirectory;

    /// <summary>读取全部注入项；结果缓存。</summary>
    /// <returns>注入项列表。</returns>
    public IReadOnlyList<RegistryValueSpec> LoadAll() => _cache ??= LoadCore();

    private List<RegistryValueSpec> LoadCore()
    {
        var result = new List<RegistryValueSpec>();
        if (!Directory.Exists(_manifestDirectory))
        {
            LogFailure("registry.manifests.missing", _manifestDirectory);
            return result;
        }

        foreach (var file in Directory.EnumerateFiles(_manifestDirectory, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var text = File.ReadAllText(file);
                var manifest = JsonSerializer.Deserialize<ManifestFile>(text, SerializerOptions);
                if (manifest?.Items is null)
                {
                    continue;
                }

                foreach (var dto in manifest.Items)
                {
                    var spec = Map(dto);
                    if (spec is null)
                    {
                        continue;
                    }

                    if (!spec.IsValid(out var error))
                    {
                        LogFailure("registry.manifests.item-invalid", $"{spec.Id}: {error}");
                        continue;
                    }

                    result.Add(spec);
                }
            }
            catch (Exception exception) when (
                exception is IOException
                    or UnauthorizedAccessException
                    or JsonException
                    or NotSupportedException)
            {
                LogFailure("registry.manifests.load-failed", file + ": " + exception.Message);
            }
        }

        return result;
    }

    private static RegistryValueSpec? Map(ItemDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Id)
            || string.IsNullOrWhiteSpace(dto.Hive)
            || string.IsNullOrWhiteSpace(dto.Key)
            || string.IsNullOrWhiteSpace(dto.ValueName)
            || string.IsNullOrWhiteSpace(dto.ValueType))
        {
            return null;
        }

        return new RegistryValueSpec(
            dto.Id.Trim(),
            dto.Enabled ?? true,
            dto.Description?.Trim() ?? string.Empty,
            dto.Risk?.Trim() ?? "Low",
            dto.Hive.Trim().ToUpperInvariant(),
            dto.Key.Trim(),
            dto.ValueName.Trim(),
            dto.ValueType.Trim().ToUpperInvariant(),
            dto.ValueData ?? string.Empty);
    }

    private void LogFailure(string message, string exception)
    {
        var logger = _logger;
        if (logger is null)
        {
            return;
        }

        _ = logger.LogAsync(
            LogEntry.Create(LogLevel.Warning, message, properties: null, exception: exception),
            CancellationToken.None);
    }

    private sealed record ManifestFile(int Version, List<ItemDto>? Items);

    private sealed record ItemDto(
        string? Id,
        bool? Enabled,
        string? Description,
        string? Risk,
        string? Hive,
        string? Key,
        string? ValueName,
        string? ValueType,
        string? ValueData);
}
