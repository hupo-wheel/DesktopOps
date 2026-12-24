using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Images;

/// <summary>OEM 整机厂商清单加载/校验失败。</summary>
public sealed class OemSystemBuilderException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="manifestFile">清单文件名。</param>
    /// <param name="message">失败说明。</param>
    public OemSystemBuilderException(string manifestFile, string message)
        : base(string.IsNullOrEmpty(manifestFile) ? message : $"{manifestFile}: {message}")
        => ManifestFile = manifestFile;

    /// <summary>出错的清单文件。</summary>
    public string ManifestFile { get; }
}

/// <summary>OEM 整机厂商判定清单（manifests/oem/oem-system-builders.yaml）。</summary>
public sealed class OemSystemBuilderManifest
{
    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 oem.system-builders。</summary>
    public string? Kind { get; set; }

    /// <summary>整机厂商条目。</summary>
    public List<OemSystemBuilderEntry> Builders { get; set; } = [];
}

/// <summary>单个 OEM 整机厂商条目。</summary>
public sealed class OemSystemBuilderEntry
{
    /// <summary>厂商标识。</summary>
    public string? Id { get; set; }

    /// <summary>显示名称。</summary>
    public string? DisplayName { get; set; }

    /// <summary>整机制造商（SMBIOS SystemManufacturer）匹配关键字（忽略大小写包含）。</summary>
    public List<string> Match { get; set; } = [];
}

/// <summary>加载并校验 OEM 整机厂商判定清单（fail-closed）。</summary>
public static class OemSystemBuilderLoader
{
    /// <summary>清单类型标识。</summary>
    public const string ExpectedKind = "oem.system-builders";

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    /// <summary>加载清单；文件缺失或格式非法时抛出异常。</summary>
    /// <param name="path">清单路径。</param>
    /// <returns>已校验清单。</returns>
    public static OemSystemBuilderManifest Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new OemSystemBuilderException(path, "清单文件不存在。");
        }

        return Parse(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <summary>尝试加载清单；失败时返回 null（由调用方降级为仅按固件 OEM 标记判定）。</summary>
    /// <param name="path">清单路径。</param>
    /// <returns>已校验清单或 null。</returns>
    public static OemSystemBuilderManifest? TryLoad(string path)
    {
        try
        {
            return Load(path);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or OemSystemBuilderException
                or YamlException)
        {
            return null;
        }
    }

    /// <summary>解析并校验清单文本。</summary>
    /// <param name="text">YAML 文本。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    /// <returns>已校验清单。</returns>
    public static OemSystemBuilderManifest Parse(string text, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(text);
        OemSystemBuilderManifest? manifest;
        try
        {
            manifest = Deserializer.Deserialize<OemSystemBuilderManifest>(text);
        }
        catch (YamlException exception)
        {
            throw new OemSystemBuilderException(
                fileLabel,
                $"YAML 解析失败（行 {exception.Start.Line}）：{exception.Message}");
        }

        if (manifest is null)
        {
            throw new OemSystemBuilderException(fileLabel, "清单内容为空。");
        }

        Require(manifest.SchemaVersion == 1, fileLabel, "schemaVersion 必须为 1。");
        Require(
            string.Equals(manifest.Kind, ExpectedKind, StringComparison.Ordinal),
            fileLabel,
            "kind 必须为 " + ExpectedKind);
        Require(manifest.Builders.Count > 0, fileLabel, "builders 不能为空。");
        foreach (var builder in manifest.Builders)
        {
            Require(!string.IsNullOrWhiteSpace(builder.Id), fileLabel, "厂商 id 不能为空。");
            Require(builder.Match.Count > 0, fileLabel, "厂商 match 不能为空：" + builder.Id);
            foreach (var keyword in builder.Match)
            {
                Require(!string.IsNullOrWhiteSpace(keyword), fileLabel, "厂商 match 关键字不能为空：" + builder.Id);
            }
        }

        return manifest;
    }

    private static void Require(bool condition, string fileLabel, string message)
    {
        if (!condition)
        {
            throw new OemSystemBuilderException(fileLabel, message);
        }
    }
}

/// <summary>OEM 主板判定结果。</summary>
/// <param name="IsOem">是否为 OEM 主板。</param>
/// <param name="Evidence">判定依据说明。</param>
public sealed record OemBoardAssessment(bool IsOem, string Evidence);

/// <summary>OEM 主板判定（纯函数）：虚拟机 → 非 OEM；固件含 SLIC/MSDM → OEM；整机厂商命中清单 → OEM；其余按零售/DIY 非 OEM。</summary>
public static class OemBoardClassifier
{
    /// <summary>判定本机是否为 OEM 主板。</summary>
    /// <param name="platform">硬件平台信息（探测失败时为 null）。</param>
    /// <param name="hasSlic">固件是否含 SLIC 表。</param>
    /// <param name="hasMsdm">固件是否含 MSDM 表。</param>
    /// <param name="manifest">OEM 整机厂商清单（可为 null）。</param>
    /// <returns>判定结果。</returns>
    public static OemBoardAssessment Classify(
        HardwarePlatformInfo? platform,
        bool hasSlic,
        bool hasMsdm,
        OemSystemBuilderManifest? manifest)
    {
        if (platform?.IsVirtualMachine == true)
        {
            return new OemBoardAssessment(false, "虚拟机环境");
        }

        if (hasSlic || hasMsdm)
        {
            var evidence = (hasSlic, hasMsdm) switch
            {
                (true, true) => "固件含 SLIC 与 MSDM OEM 标记",
                (true, false) => "固件含 SLIC OEM 证书",
                _ => "固件含 MSDM OEM 密钥"
            };
            return new OemBoardAssessment(true, evidence);
        }

        if (platform is null)
        {
            return new OemBoardAssessment(false, "主板探测失败，按非 OEM 处理");
        }

        if (manifest is not null && !string.IsNullOrWhiteSpace(platform.SystemManufacturer))
        {
            var manufacturer = platform.SystemManufacturer.Trim();
            foreach (var builder in manifest.Builders)
            {
                if (builder.Match.Any(keyword =>
                    manufacturer.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
                {
                    return new OemBoardAssessment(
                        true,
                        "整机厂商：" + (string.IsNullOrWhiteSpace(builder.DisplayName) ? builder.Id : builder.DisplayName));
                }
            }
        }

        return new OemBoardAssessment(false, "未命中 OEM 整机厂商且无固件 OEM 标记（按零售/DIY 处理）");
    }
}
