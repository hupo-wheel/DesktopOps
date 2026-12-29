using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Oem;

/// <summary>加载并严格校验 manifests/oem/oem-brands.yaml；任何非法项都使加载失败（fail-closed）。</summary>
public static partial class OemBrandLoader
{
    /// <summary>清单类型标识。</summary>
    public const string ExpectedKind = "oem.brands";

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    /// <summary>加载清单文件。</summary>
    /// <param name="path">oem-brands.yaml 的完整路径。</param>
    /// <returns>已校验清单。</returns>
    public static OemBrandManifest Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new OemBrandException(path, "清单文件不存在。");
        }

        return Parse(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <summary>解析并校验清单文本。</summary>
    /// <param name="text">YAML 文本。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    /// <returns>已校验清单。</returns>
    public static OemBrandManifest Parse(string text, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(text);
        OemBrandManifest? manifest;
        try
        {
            manifest = Deserializer.Deserialize<OemBrandManifest>(text);
        }
        catch (YamlException exception)
        {
            throw new OemBrandException(
                fileLabel,
                $"YAML 解析失败（行 {exception.Start.Line}）：{exception.Message}");
        }

        if (manifest is null)
        {
            throw new OemBrandException(fileLabel, "清单内容为空。");
        }

        Require(manifest.SchemaVersion == 1, fileLabel, "schemaVersion 必须为 1。");
        Require(
            string.Equals(manifest.Kind, ExpectedKind, StringComparison.Ordinal),
            fileLabel,
            "kind 必须为 " + ExpectedKind);
        Require(manifest.Metadata is not null, fileLabel, "metadata 不能为空。");
        Require(IsId(manifest.Metadata!.Id), fileLabel, "metadata.id 非法。");
        Require(!string.IsNullOrWhiteSpace(manifest.Metadata.DisplayName), fileLabel, "metadata.displayName 不能为空。");
        Require(!string.IsNullOrWhiteSpace(manifest.Metadata.Description), fileLabel, "metadata.description 不能为空。");
        Require(!string.IsNullOrWhiteSpace(manifest.Metadata.Attribution), fileLabel, "metadata.attribution 不能为空。");
        Require(manifest.Brands.Count > 0, fileLabel, "brands 不能为空。");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var brand in manifest.Brands)
        {
            Require(IsId(brand.Id), fileLabel, "品牌 id 非法：" + brand.Id);
            Require(ids.Add(brand.Id!), fileLabel, "品牌 id 重复：" + brand.Id);
            Require(brand.Match.Count > 0, fileLabel, "品牌 match 不能为空：" + brand.Id);
            foreach (var keyword in brand.Match)
            {
                Require(!string.IsNullOrWhiteSpace(keyword), fileLabel, "品牌 match 关键字不能为空：" + brand.Id);
                RequireNoControlChars(keyword, fileLabel, "品牌 match 关键字：" + brand.Id);
            }

            Require(!string.IsNullOrWhiteSpace(brand.Manufacturer), fileLabel, "品牌 manufacturer 不能为空：" + brand.Id);
            RequireNoControlChars(brand.Manufacturer, fileLabel, "品牌 manufacturer：" + brand.Id);
            ValidateOptionalText(brand.SupportUrl, "supportUrl", fileLabel, brand.Id!);
            ValidateOptionalText(brand.SupportHours, "supportHours", fileLabel, brand.Id!);
            ValidateOptionalText(brand.SupportPhone, "supportPhone", fileLabel, brand.Id!);
            if (brand.SupportUrl is not null)
            {
                Require(
                    brand.SupportUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || brand.SupportUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase),
                    fileLabel,
                    "品牌 supportUrl 必须以 http:// 或 https:// 开头：" + brand.Id);
            }

            if (brand.Logo is not null)
            {
                Require(
                    LogoPathRegex().IsMatch(brand.Logo)
                    && brand.Logo.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase),
                    fileLabel,
                    "品牌 logo 必须为 assets/oem 下的相对 .bmp 路径：" + brand.Id);
            }
        }

        return manifest;
    }

    private static void ValidateOptionalText(string? value, string field, string file, string brandId)
    {
        if (value is null)
        {
            return;
        }

        Require(!string.IsNullOrWhiteSpace(value), file, "品牌 " + field + " 不能为空白：" + brandId);
        RequireNoControlChars(value, file, "品牌 " + field + "：" + brandId);
    }

    private static void RequireNoControlChars(string? value, string file, string what)
    {
        if (value is null)
        {
            return;
        }

        foreach (var ch in value)
        {
            Require(!char.IsControl(ch), file, what + " 含控制字符。");
        }
    }

    private static void Require(bool condition, string file, string message)
    {
        if (!condition)
        {
            throw new OemBrandException(file, message);
        }
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}$")]
    private static partial Regex IdRegex();

    [GeneratedRegex("^[a-z0-9][a-z0-9/._-]{0,127}$")]
    private static partial Regex LogoPathRegex();

    private static bool IsId(string? value) => value is not null && IdRegex().IsMatch(value);
}
