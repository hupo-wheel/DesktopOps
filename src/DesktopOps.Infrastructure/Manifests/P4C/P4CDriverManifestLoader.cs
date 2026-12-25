using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Manifests.P4C;

/// <summary>加载并严格校验 manifests/p4c/drivers.yaml；文件缺省表示未配置驱动，非法项使加载失败（fail-closed）。</summary>
public static partial class P4CDriverManifestLoader
{
    /// <summary>清单文件名。</summary>
    public const string FileName = "drivers.yaml";

    private static readonly HashSet<string> PackageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".msu", ".cab"
    };

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    /// <summary>可选加载清单目录下的 drivers.yaml。</summary>
    /// <param name="rootDirectory">manifests/p4c 目录。</param>
    /// <returns>清单；文件不存在时返回 null。</returns>
    /// <exception cref="P4CManifestException">清单非法。</exception>
    public static P4CDriverManifest? LoadOptional(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        var path = Path.Combine(Path.GetFullPath(rootDirectory), FileName);
        return File.Exists(path) ? LoadFile(path) : null;
    }

    /// <summary>加载并校验清单文件。</summary>
    /// <param name="filePath">drivers.yaml 完整路径。</param>
    /// <returns>清单。</returns>
    /// <exception cref="P4CManifestException">清单非法或缺失。</exception>
    public static P4CDriverManifest Load(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var path = Path.GetFullPath(filePath);
        if (!File.Exists(path))
        {
            throw new P4CManifestException(path, "必需清单文件缺失。");
        }

        return LoadFile(path);
    }

    private static P4CDriverManifest LoadFile(string path)
    {
        P4CDriverManifest? manifest;
        try
        {
            using var reader = File.OpenText(path);
            manifest = Deserializer.Deserialize<P4CDriverManifest>(reader);
        }
        catch (YamlException exception)
        {
            throw new P4CManifestException(
                Path.GetFileName(path),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"YAML 解析失败（行 {exception.Start.Line}）：{exception.Message}"));
        }

        if (manifest is null)
        {
            throw new P4CManifestException(Path.GetFileName(path), "清单内容为空。");
        }

        Validate(manifest, Path.GetFileName(path));
        return manifest;
    }

    private static void Validate(P4CDriverManifest manifest, string file)
    {
        if (manifest.SchemaVersion != 1)
        {
            throw new P4CManifestException(file, "schemaVersion 必须为 1。");
        }

        if (!string.Equals(manifest.Kind, "p4c.drivers", StringComparison.Ordinal))
        {
            throw new P4CManifestException(file, "kind 必须为 p4c.drivers。");
        }

        if (manifest.Metadata is null || string.IsNullOrWhiteSpace(manifest.Metadata.Id))
        {
            throw new P4CManifestException(file, "metadata.id 不能为空。");
        }

        if (!manifest.Metadata.RequiresApproval)
        {
            throw new P4CManifestException(file, "metadata.requiresApproval 必须为 true。");
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in manifest.Directories)
        {
            ValidateEntry(item.Id, item.Path, directory: true, file, ids);
        }

        foreach (var item in manifest.Packages)
        {
            ValidateEntry(item.Id, item.Path, directory: false, file, ids);
        }

        if (manifest.WimIndexSelection?.ExplicitIndex is <= 0)
        {
            throw new P4CManifestException(file, "wimIndexSelection.explicitIndex 必须大于等于 1。");
        }
    }

    private static void ValidateEntry(
        string? id,
        string? path,
        bool directory,
        string file,
        HashSet<string> ids)
    {
        if (string.IsNullOrWhiteSpace(id) || !IdRegex().IsMatch(id))
        {
            throw new P4CManifestException(file, "条目 id 必须为 1-64 位小写字母、数字或短横线：" + id);
        }

        if (!ids.Add(id))
        {
            throw new P4CManifestException(file, "条目 id 重复：" + id);
        }

        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) || path.Contains('"', StringComparison.Ordinal))
        {
            throw new P4CManifestException(file, "条目 path 必须是完整绝对路径（不得包含引号）：" + id);
        }

        if (!directory)
        {
            var extension = Path.GetExtension(path);
            if (!PackageExtensions.Contains(extension))
            {
                throw new P4CManifestException(file, "补丁包只能是 .msu 或 .cab：" + id);
            }
        }
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$")]
    private static partial Regex IdRegex();
}
