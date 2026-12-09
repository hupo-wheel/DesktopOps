using System.Text.Json;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Network;
using DesktopOps.Core.Unattend;

namespace DesktopOps.Infrastructure.Manifests;

/// <summary>从 manifests/dns-presets.json 加载 DNS 预设；失败时返回空集合。</summary>
public sealed class DnsPresetStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly string _manifestPath;
    private readonly IStructuredLogger? _logger;
    private IReadOnlyList<DnsPreset>? _cache;

    /// <summary>创建预设存储。</summary>
    /// <param name="manifestPath">清单文件路径。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public DnsPresetStore(string manifestPath, IStructuredLogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        _manifestPath = manifestPath;
        _logger = logger;
    }

    /// <summary>清单路径。</summary>
    public string ManifestPath => _manifestPath;

    /// <summary>读取预设；结果缓存。</summary>
    /// <returns>预设列表；文件缺失或校验失败时为空。</returns>
    public IReadOnlyList<DnsPreset> GetPresets() => _cache ??= LoadCore();

    private List<DnsPreset> LoadCore()
    {
        if (!File.Exists(_manifestPath))
        {
            LogFailure("dns.presets.missing", _manifestPath);
            return [];
        }

        try
        {
            var text = File.ReadAllText(_manifestPath);
            var file = JsonSerializer.Deserialize<PresetFile>(text, SerializerOptions);
            if (file?.Presets is null || file.Presets.Count == 0)
            {
                LogFailure("dns.presets.invalid", "empty preset list");
                return [];
            }

            var presets = new List<DnsPreset>(file.Presets.Count);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dto in file.Presets)
            {
                if (!TryMap(dto, ids, out var preset, out var error))
                {
                    LogFailure("dns.presets.invalid", error ?? "invalid preset");
                    return [];
                }

                presets.Add(preset!);
            }

            return presets;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or JsonException
                or NotSupportedException)
        {
            LogFailure("dns.presets.load-failed", exception.Message);
            return [];
        }
    }

    private static bool TryMap(
        PresetDto dto,
        HashSet<string> ids,
        out DnsPreset? preset,
        out string? error)
    {
        preset = null;
        if (string.IsNullOrWhiteSpace(dto.Id) || string.IsNullOrWhiteSpace(dto.DisplayName))
        {
            error = "id and displayName are required";
            return false;
        }

        if (!ids.Add(dto.Id))
        {
            error = "duplicate preset id " + dto.Id;
            return false;
        }

        var modeText = dto.Mode?.Trim().ToLowerInvariant();
        var mode = modeText switch
        {
            "automatic" => DnsPresetMode.Automatic,
            "static" => DnsPresetMode.Static,
            _ => (DnsPresetMode?)null
        };
        if (mode is null)
        {
            error = "unsupported mode for preset " + dto.Id;
            return false;
        }

        if (mode == DnsPresetMode.Automatic)
        {
            if (!string.IsNullOrWhiteSpace(dto.Primary) || !string.IsNullOrWhiteSpace(dto.Secondary))
            {
                error = "automatic preset must not carry addresses: " + dto.Id;
                return false;
            }
        }
        else
        {
            if (!NetworkAddressing.TryParseIPv4(dto.Primary, out _))
            {
                error = "invalid primary DNS for preset " + dto.Id;
                return false;
            }

            if (!string.IsNullOrWhiteSpace(dto.Secondary)
                && !NetworkAddressing.TryParseIPv4(dto.Secondary, out _))
            {
                error = "invalid secondary DNS for preset " + dto.Id;
                return false;
            }
        }

        preset = new DnsPreset(
            dto.Id.Trim(),
            dto.DisplayName.Trim(),
            dto.Description?.Trim() ?? string.Empty,
            mode.Value,
            string.IsNullOrWhiteSpace(dto.Primary) ? null : dto.Primary.Trim(),
            string.IsNullOrWhiteSpace(dto.Secondary) ? null : dto.Secondary.Trim());
        error = null;
        return true;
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

    private sealed record PresetFile(int Version, List<PresetDto>? Presets);

    private sealed record PresetDto(
        string? Id,
        string? DisplayName,
        string? Description,
        string? Mode,
        string? Primary,
        string? Secondary);
}
