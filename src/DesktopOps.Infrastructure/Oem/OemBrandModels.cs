namespace DesktopOps.Infrastructure.Oem;

/// <summary>OEM 品牌清单加载或校验失败。</summary>
public sealed class OemBrandException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="manifestFile">出错的清单文件。</param>
    /// <param name="message">失败说明。</param>
    public OemBrandException(string manifestFile, string message)
        : base(string.IsNullOrEmpty(manifestFile) ? message : $"{manifestFile}: {message}")
        => ManifestFile = manifestFile;

    /// <summary>出错的清单文件。</summary>
    public string ManifestFile { get; }
}

/// <summary>OEM 品牌注入清单（manifests/oem/oem-brands.yaml）。</summary>
public sealed class OemBrandManifest
{
    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 oem.brands。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public OemBrandMetadata? Metadata { get; set; }

    /// <summary>品牌条目（按匹配优先级排列，先命中先得）。</summary>
    public List<OemBrand> Brands { get; set; } = [];
}

/// <summary>OEM 清单元数据。</summary>
public sealed class OemBrandMetadata
{
    /// <summary>清单标识。</summary>
    public string? Id { get; set; }

    /// <summary>显示名称。</summary>
    public string? DisplayName { get; set; }

    /// <summary>说明。</summary>
    public string? Description { get; set; }

    /// <summary>参考来源与授权说明。</summary>
    public string? Attribution { get; set; }
}

/// <summary>单个品牌：SMBIOS 关键字匹配 + OEMInformation 写入值。</summary>
public sealed class OemBrand
{
    /// <summary>品牌标识（同时用作 assets/oem 下的目录名）。</summary>
    public string? Id { get; set; }

    /// <summary>SMBIOS 厂商/主板厂商/产品名匹配关键字（忽略大小写包含匹配）。</summary>
    public List<string> Match { get; set; } = [];

    /// <summary>OEMInformation\\Manufacturer 显示名称。</summary>
    public string? Manufacturer { get; set; }

    /// <summary>OEMInformation\\SupportURL（可选）。</summary>
    public string? SupportUrl { get; set; }

    /// <summary>OEMInformation\\SupportHours（可选）。</summary>
    public string? SupportHours { get; set; }

    /// <summary>OEMInformation\\SupportPhone（可选）。</summary>
    public string? SupportPhone { get; set; }

    /// <summary>用户自备位图相对路径（assets/oem/ 下，如 lenovo/logo.bmp；可选，必须为 .bmp）。</summary>
    public string? Logo { get; set; }
}
