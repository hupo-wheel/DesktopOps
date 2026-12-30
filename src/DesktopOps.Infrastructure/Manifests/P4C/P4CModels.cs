using YamlDotNet.Serialization;

namespace DesktopOps.Infrastructure.Manifests.P4C;

/// <summary>P4-C 清单集合。</summary>
public sealed class P4CManifestSet
{
    /// <summary>清单根目录。</summary>
    public required string RootDirectory { get; init; }

    /// <summary>部署策略清单（deploy.yaml）。</summary>
    public required P4CDeployManifest Deploy { get; init; }

    /// <summary>可选功能清单（features.yaml）。</summary>
    public required P4CFeaturesManifest Features { get; init; }
}

/// <summary>清单元数据。</summary>
public sealed class P4CMetadata
{
    /// <summary>标识。</summary>
    public string? Id { get; set; }

    /// <summary>显示名。</summary>
    public string? DisplayName { get; set; }

    /// <summary>说明。</summary>
    public string? Description { get; set; }

    /// <summary>是否要求审批。</summary>
    public bool RequiresApproval { get; set; }
}

/// <summary>方案选择段。</summary>
public sealed class P4CModeManifest
{
    /// <summary>默认方案。</summary>
    public string? Default { get; set; }

    /// <summary>允许的方案。</summary>
    public List<string> Allowed { get; set; } = [];
}

/// <summary>分区尺寸策略。</summary>
public sealed class P4CPartitioningManifest
{
    /// <summary>ESP 最小容量（MB）。</summary>
    public int EspMinimumSizeMb { get; set; }

    /// <summary>MSR 容量（MB）。</summary>
    public int MsrSizeMb { get; set; }

    /// <summary>Windows 分区最小容量（GB）。</summary>
    public int WindowsMinimumSizeGb { get; set; }

    /// <summary>恢复分区最小容量（MB）。</summary>
    public int RecoveryMinimumSizeMb { get; set; }

    /// <summary>恢复分区最小可用空间（MB）。</summary>
    public int RecoveryMinimumFreeMb { get; set; }
}

/// <summary>映像路径与转换开关。</summary>
public sealed class P4CImageManifest
{
    /// <summary>install.wim 相对路径。</summary>
    public string? WimRelativePath { get; set; }

    /// <summary>install.esd 相对路径。</summary>
    public string? EsdRelativePath { get; set; }

    /// <summary>sxs 相对路径。</summary>
    public string? SxsRelativePath { get; set; }

    /// <summary>是否允许 esd→wim 转换；未获批前必须为 false。</summary>
    public bool AllowEsdConvert { get; set; }
}

/// <summary>缓存策略。</summary>
public sealed class P4CCacheManifest
{
    /// <summary>缓存目录名（默认位于发布目录下）。</summary>
    public string? DirectoryName { get; set; }

    /// <summary>空间余量百分比。</summary>
    public int SpaceMarginPercent { get; set; }
}

/// <summary>确认与 BCD 授权要求。</summary>
public sealed class P4CConfirmManifest
{
    /// <summary>BCD 覆盖授权模式（固定 signedEnvelopeV1）。</summary>
    public string? BcdApprovalMode { get; set; }

    /// <summary>旧字段识别（仅用于迁移报错，绝不接受）。</summary>
    [YamlMember(Alias = "bcdOverwriteToken")]
    public string? LegacyBcdOverwriteToken { get; set; }

    /// <summary>方案 R 主确认串格式（文档用）。</summary>
    public string? RTokenFormat { get; set; }

    /// <summary>闸门 3 实跑主确认串（须与 stage 四要素推导一致）。</summary>
    public string? RTokenExpected { get; set; }
}

/// <summary>闸门 3 实跑参数段（deploy 阶段缺省值来源）。</summary>
public sealed class P4CStageManifest
{
    /// <summary>VM 共享 UNC 路径。</summary>
    public string? ShareUnc { get; set; }

    /// <summary>共享映射盘符（如 Z:）。</summary>
    public string? ShareLetter { get; set; }

    /// <summary>Windows 部署盘符（如 W:）。</summary>
    public string? WindowsLetter { get; set; }

    /// <summary>ESP 盘符（如 S:）。</summary>
    public string? EspLetter { get; set; }

    /// <summary>格式化卷标（diskpart 限制最长 11 字符）。</summary>
    public string? WindowsLabel { get; set; }

    /// <summary>主确认串卷标判别串。</summary>
    public string? Discriminator { get; set; }

    /// <summary>install 映像索引。</summary>
    public int? Index { get; set; }

    /// <summary>目标磁盘与分区。</summary>
    public P4CTargetManifest? Target { get; set; }

    /// <summary>源介质指纹。</summary>
    public P4CMediaManifest? Media { get; set; }
}

/// <summary>目标磁盘与分区。</summary>
public sealed class P4CTargetManifest
{
    /// <summary>磁盘序号。</summary>
    public int? Disk { get; set; }

    /// <summary>Windows 分区号。</summary>
    public int? WindowsPartition { get; set; }

    /// <summary>ESP 分区号。</summary>
    public int? EspPartition { get; set; }

    /// <summary>Windows 分区容量（GB，参与主确认串推导）。</summary>
    public int? WindowsSizeGb { get; set; }
}

/// <summary>源介质指纹（闸门 3 实跑 ISO）。</summary>
public sealed class P4CMediaManifest
{
    /// <summary>ISO 文件名（不含路径）。</summary>
    public string? FileName { get; set; }

    /// <summary>SHA-256（64 位小写十六进制）。</summary>
    public string? Sha256 { get; set; }

    /// <summary>文件大小（字节）。</summary>
    public long? SizeBytes { get; set; }

    /// <summary>目标 editions 说明。</summary>
    public string? Edition { get; set; }
}

/// <summary>部署策略清单。</summary>
public sealed class P4CDeployManifest
{
    /// <summary>清单版本。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4CMetadata? Metadata { get; set; }

    /// <summary>方案段。</summary>
    public P4CModeManifest? Mode { get; set; }

    /// <summary>分区段。</summary>
    public P4CPartitioningManifest? Partitioning { get; set; }

    /// <summary>映像段。</summary>
    public P4CImageManifest? Image { get; set; }

    /// <summary>缓存段。</summary>
    public P4CCacheManifest? Cache { get; set; }

    /// <summary>确认串段。</summary>
    public P4CConfirmManifest? Confirm { get; set; }

    /// <summary>闸门 3 实跑参数段。</summary>
    public P4CStageManifest? Stage { get; set; }
}

/// <summary>可选功能清单。</summary>
public sealed class P4CFeaturesManifest
{
    /// <summary>清单版本。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public P4CMetadata? Metadata { get; set; }

    /// <summary>功能列表。</summary>
    public List<P4CFeatureItem> Features { get; set; } = [];
}

/// <summary>单个可选功能。</summary>
public sealed class P4CFeatureItem
{
    /// <summary>功能名。</summary>
    public string? Name { get; set; }

    /// <summary>离线源类型（仅支持 sxs）。</summary>
    public string? Source { get; set; }

    /// <summary>缺源时是否阻断；P4-C 必须为 false。</summary>
    public bool BlockOnMissing { get; set; }

    /// <summary>是否允许联网；P4-C 必须为 false。</summary>
    public bool AllowOnline { get; set; }
}

/// <summary>P4-C 清单非法。</summary>
public sealed class P4CManifestException : Exception
{
    /// <summary>创建清单异常。</summary>
    /// <param name="file">清单文件。</param>
    /// <param name="message">说明。</param>
    public P4CManifestException(string file, string message)
        : base(file + "：" + message)
    {
        File = file;
    }

    /// <summary>清单文件。</summary>
    public string File { get; }
}
