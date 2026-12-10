namespace DesktopOps.Core.Deployment;

/// <summary>P4-C 部署策略硬下限与固定要求。</summary>
public static class P4CDeployPolicy
{
    /// <summary>ESP 容量硬下限（MB）。</summary>
    public const int EspMinimumSizeMb = 200;

    /// <summary>MSR 容量（MB）。</summary>
    public const int MsrSizeMb = 16;

    /// <summary>Windows 分区容量硬下限（GB）。</summary>
    public const int WindowsMinimumSizeGb = 20;

    /// <summary>恢复分区容量硬下限（MB）。</summary>
    public const int RecoveryMinimumSizeMb = 990;

    /// <summary>恢复分区最小可用空间（MB）。</summary>
    public const int RecoveryMinimumFreeMb = 250;

    /// <summary>方案 R 主确认串格式（文档用）。</summary>
    public const string RTokenFormat = DeployConfirmTokens.RTokenFormat;

    /// <summary>BCD 覆盖确认串。</summary>
    public const string BcdOverwriteToken = DeployConfirmTokens.BcdOverwriteToken;

    /// <summary>方案 R 专属 diskpart 模板文件名。</summary>
    public const string PlanRDiskpartTemplate = "esp-reuse-uefi.tpl";

    /// <summary>闸门 3 盘符分配 diskpart 模板文件名（仅 assign，不改分区）。</summary>
    public const string AssignLettersDiskpartTemplate = "assign-letters.tpl";

    /// <summary>闸门 3 布局复测 diskpart 模板文件名（只读 select/detail）。</summary>
    public const string VerifyLayoutDiskpartTemplate = "verify-layout.tpl";

    /// <summary>Legacy（MBR/BIOS）盘符分配 diskpart 模板文件名（无 ESP）。</summary>
    public const string LegacyAssignLettersDiskpartTemplate = "assign-letters-legacy.tpl";

    /// <summary>Legacy（MBR/BIOS）布局复测 diskpart 模板文件名（只读 select/detail）。</summary>
    public const string LegacyVerifyLayoutDiskpartTemplate = "verify-layout-legacy.tpl";

    /// <summary>Legacy（MBR/BIOS）格式化模板文件名（保留 MBR 布局，格式化并标记活动分区）。</summary>
    public const string LegacyDiskpartTemplate = "mbr-active-format.tpl";
}
