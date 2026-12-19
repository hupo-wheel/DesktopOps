using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopOps.Infrastructure.Pe.Injection;

/// <summary>注入清单（inject.manifest.json）的 JSON 存取（camelCase，枚举字符串，UTF-8 无 BOM）。</summary>
public static class InjectArtifactStore
{
    /// <summary>注入清单文件名。</summary>
    public const string ManifestFileName = "inject.manifest.json";

    internal static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>把注入清单写入目录。</summary>
    /// <param name="directory">目标目录。</param>
    /// <param name="manifest">注入清单。</param>
    /// <returns>清单文件完整路径。</returns>
    public static string SaveManifest(string directory, InjectManifest manifest)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(manifest);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, ManifestFileName);
        File.WriteAllText(path, JsonSerializer.Serialize(manifest, JsonOptions), Utf8NoBom);
        return path;
    }

    /// <summary>读取注入清单。</summary>
    /// <param name="directory">目标目录。</param>
    /// <param name="error">失败说明。</param>
    /// <returns>清单；不存在或失败时为 null。</returns>
    public static InjectManifest? TryLoadManifest(string directory, out string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var path = Path.Combine(directory, ManifestFileName);
        if (!File.Exists(path))
        {
            error = null;
            return null;
        }

        try
        {
            var manifest = JsonSerializer.Deserialize<InjectManifest>(File.ReadAllText(path), JsonOptions);
            if (manifest is null)
            {
                error = "注入清单内容为空：" + path;
                return null;
            }

            error = null;
            return manifest;
        }
        catch (JsonException exception)
        {
            error = "注入清单 JSON 解析失败：" + exception.Message;
            return null;
        }
        catch (IOException exception)
        {
            error = "注入清单读取失败：" + exception.Message;
            return null;
        }
        catch (UnauthorizedAccessException exception)
        {
            error = "注入清单读取被拒绝：" + exception.Message;
            return null;
        }
    }
}
