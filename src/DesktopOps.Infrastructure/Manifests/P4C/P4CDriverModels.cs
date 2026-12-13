namespace DesktopOps.Infrastructure.Manifests.P4C;

/// <summary>离线驱动清单（drivers.yaml）。</summary>
public sealed class P4CDriverManifest
{
    /// <summary>清单版本。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型（p4c.drivers）。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4CMetadata? Metadata { get; set; }

    /// <summary>离线驱动目录（DISM /Add-Driver /Recurse）。</summary>
    public List<P4CDriverDirectoryItem> Directories { get; set; } = [];

    /// <summary>离线补丁包（.msu/.cab）。</summary>
    public List<P4CDriverPackageItem> Packages { get; set; } = [];
}

/// <summary>离线驱动目录条目。</summary>
public sealed class P4CDriverDirectoryItem
{
    /// <summary>标识。</summary>
    public string? Id { get; set; }

    /// <summary>是否启用。</summary>
    public bool Enabled { get; set; }

    /// <summary>目录完整路径（用户自备）。</summary>
    public string? Path { get; set; }

    /// <summary>说明。</summary>
    public string? Note { get; set; }
}

/// <summary>离线补丁包条目。</summary>
public sealed class P4CDriverPackageItem
{
    /// <summary>标识。</summary>
    public string? Id { get; set; }

    /// <summary>是否启用。</summary>
    public bool Enabled { get; set; }

    /// <summary>补丁包完整路径（用户自备）。</summary>
    public string? Path { get; set; }

    /// <summary>说明。</summary>
    public string? Note { get; set; }
}
