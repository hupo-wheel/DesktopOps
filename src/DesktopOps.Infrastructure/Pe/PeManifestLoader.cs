using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Pe;

/// <summary>加载并严格校验 manifests/pe/*.yaml；非法项使加载失败（fail-closed）。</summary>
public static partial class PeManifestLoader
{
    private static readonly HashSet<string> HookStages = new(StringComparer.Ordinal)
    {
        "beforeBoot", "afterBoot", "beforeDesktop", "afterDesktop", "onBootFinished"
    };

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    /// <summary>加载并校验清单文件。</summary>
    /// <param name="filePath">清单完整路径。</param>
    /// <returns>清单。</returns>
    /// <exception cref="PeManifestException">清单非法或缺失。</exception>
    public static PeManifest Load(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var path = Path.GetFullPath(filePath);
        if (!File.Exists(path))
        {
            throw new PeManifestException(path, "必需清单文件缺失。");
        }

        return LoadFile(path);
    }

    private static PeManifest LoadFile(string path)
    {
        PeManifest? manifest;
        try
        {
            using var reader = File.OpenText(path);
            manifest = Deserializer.Deserialize<PeManifest>(reader);
        }
        catch (YamlException exception)
        {
            throw new PeManifestException(
                Path.GetFileName(path),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"YAML 解析失败（行 {exception.Start.Line}）：{exception.Message}"));
        }

        if (manifest is null)
        {
            throw new PeManifestException(Path.GetFileName(path), "清单内容为空。");
        }

        Validate(manifest, Path.GetFileName(path));
        return manifest;
    }

    private static void Validate(PeManifest manifest, string file)
    {
        if (manifest.SchemaVersion != 1)
        {
            throw new PeManifestException(file, "schemaVersion 必须为 1。");
        }

        if (!string.Equals(manifest.Kind, "pe.source", StringComparison.Ordinal))
        {
            throw new PeManifestException(file, "kind 必须为 pe.source。");
        }

        if (manifest.Metadata is null || string.IsNullOrWhiteSpace(manifest.Metadata.Id))
        {
            throw new PeManifestException(file, "metadata.id 不能为空。");
        }

        if (!IdRegex().IsMatch(manifest.Metadata.Id))
        {
            throw new PeManifestException(file, "metadata.id 必须为 1-64 位小写字母、数字或短横线。");
        }

        if (!manifest.Metadata.RequiresApproval)
        {
            throw new PeManifestException(file, "metadata.requiresApproval 必须为 true。");
        }

        if (manifest.Source is null)
        {
            throw new PeManifestException(file, "source 不能为空。");
        }

        var labelPattern = manifest.Source.VolumeLabelPattern;
        if (string.IsNullOrWhiteSpace(labelPattern))
        {
            throw new PeManifestException(file, "source.volumeLabelPattern 不能为空。");
        }

        try
        {
            _ = new Regex(labelPattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException exception)
        {
            throw new PeManifestException(file, "source.volumeLabelPattern 不是合法正则：" + exception.Message);
        }

        ValidateRelativePaths(manifest.Source.RequiredFiles, "source.requiredFiles", file);
        ValidateRelativePaths(manifest.Source.Extract, "source.extract", file);

        var wim = manifest.Source.Wim;
        if (wim is null || string.IsNullOrWhiteSpace(wim.Path))
        {
            throw new PeManifestException(file, "source.wim.path 不能为空。");
        }

        ValidateRelativePaths([wim.Path], "source.wim.path", file);
        if (wim.MinBytes <= 0)
        {
            throw new PeManifestException(file, "source.wim.minBytes 必须大于 0。");
        }

        if (wim.Index < 1)
        {
            throw new PeManifestException(file, "source.wim.index 必须 ≥ 1。");
        }

        if (manifest.Injection is null)
        {
            throw new PeManifestException(file, "injection 不能为空。");
        }

        if (string.IsNullOrWhiteSpace(manifest.Injection.HookStage)
            || !HookStages.Contains(manifest.Injection.HookStage))
        {
            throw new PeManifestException(
                file,
                "injection.hookStage 必须是 beforeBoot/afterBoot/beforeDesktop/afterDesktop/onBootFinished 之一。");
        }

        if (string.IsNullOrWhiteSpace(manifest.Injection.HookAsset))
        {
            throw new PeManifestException(file, "injection.hookAsset 不能为空。");
        }

        ValidateRelativePaths([manifest.Injection.HookAsset], "injection.hookAsset", file);

        if (string.IsNullOrWhiteSpace(manifest.Injection.PayloadTargetDir))
        {
            throw new PeManifestException(file, "injection.payloadTargetDir 不能为空。");
        }

        ValidateRelativePaths([manifest.Injection.PayloadTargetDir], "injection.payloadTargetDir", file);
    }

    private static void ValidateRelativePaths(IEnumerable<string>? paths, string field, string file)
    {
        if (paths is null)
        {
            throw new PeManifestException(file, field + " 不能为 null。");
        }

        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new PeManifestException(file, field + " 包含空路径。");
            }

            var normalized = path.Replace('\\', '/');
            if (normalized.StartsWith('/') || normalized.Contains(':', StringComparison.Ordinal))
            {
                throw new PeManifestException(file, field + " 必须是相对路径：" + path);
            }

            if (normalized.Split('/').Any(segment => segment == ".."))
            {
                throw new PeManifestException(file, field + " 禁止包含 ..：" + path);
            }
        }
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$")]
    private static partial Regex IdRegex();
}
