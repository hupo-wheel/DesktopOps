namespace DesktopOps.Infrastructure.Tools.ProfileRelocation;

/// <summary>家目录迁移模式。</summary>
public enum ProfileRelocationMode
{
    /// <summary>在线迁移桌面/文档/下载/图片/音乐/视频等常用文件夹。</summary>
    KnownFolders,

    /// <summary>离线完整迁移用户配置文件并更新 ProfileImagePath（需 WinPE 或其他管理员账户）。</summary>
    FullProfile,

    /// <summary>按上次备份恢复注册表路径。</summary>
    Restore
}

/// <summary>ProfileList 枚举出的本地用户配置文件。</summary>
/// <param name="Sid">用户 SID。</param>
/// <param name="AccountName">账户名（取配置文件目录名）。</param>
/// <param name="ImagePath">当前 ProfileImagePath（已展开环境变量）。</param>
/// <param name="IsCurrentUser">是否为当前登录用户使用的配置文件。</param>
public sealed record ProfileInfo(string Sid, string AccountName, string ImagePath, bool IsCurrentUser);

/// <summary>User Shell Folders 中单个值的原始读取结果。</summary>
/// <param name="ValueName">注册表值名称（如 Desktop / Personal）。</param>
/// <param name="RawValue">未展开环境变量的原始值。</param>
/// <param name="ExpandedPath">展开环境变量后的路径。</param>
/// <param name="Exists">注册表中是否存在该值。</param>
public sealed record KnownFolderState(string ValueName, string? RawValue, string? ExpandedPath, bool Exists);

/// <summary>常用文件夹的展示信息与当前位置。</summary>
/// <param name="ValueName">注册表值名称。</param>
/// <param name="DisplayName">显示名称。</param>
/// <param name="SubFolderName">默认子目录名（如 Desktop）。</param>
/// <param name="CurrentPath">当前有效路径。</param>
/// <param name="ExistsInRegistry">User Shell Folders 是否显式配置。</param>
/// <param name="IsInsideProfile">当前位置是否仍在用户配置文件目录内。</param>
public sealed record KnownFolderInfo(
    string ValueName,
    string DisplayName,
    string SubFolderName,
    string CurrentPath,
    bool ExistsInRegistry,
    bool IsInsideProfile);

/// <summary>单次注册表写操作的执行结果。</summary>
/// <param name="Succeeded">是否成功（reg.exe 退出码为 0 且未超时）。</param>
/// <param name="ExitCode">reg.exe 退出码。</param>
/// <param name="ErrorMessage">失败原因（成功时为空）。</param>
public sealed record RegistryOperationResult(bool Succeeded, int ExitCode, string ErrorMessage);

/// <summary>单个常用文件夹的迁移计划项。</summary>
/// <param name="ValueName">注册表值名称。</param>
/// <param name="DisplayName">显示名称。</param>
/// <param name="SourcePath">原路径。</param>
/// <param name="TargetPath">目标路径。</param>
/// <param name="NeedsCopy">是否需要复制文件（原目录存在且尚未在目标位置）。</param>
/// <param name="AlreadyAtTarget">注册表路径是否已指向目标位置。</param>
/// <param name="SkipReason">不迁移的原因（如位于 OneDrive 云同步目录内）；为空表示正常迁移。</param>
public sealed record KnownFolderMigration(
    string ValueName,
    string DisplayName,
    string SourcePath,
    string TargetPath,
    bool NeedsCopy,
    bool AlreadyAtTarget,
    string? SkipReason = null);

/// <summary>家目录迁移选项。</summary>
/// <param name="Mode">迁移模式。</param>
/// <param name="TargetRoot">目标目录（常用文件夹迁移时为存放各文件夹的根目录；完整迁移时为新的配置文件目录）。</param>
/// <param name="Sid">完整迁移时目标配置文件的 SID。</param>
/// <param name="RemoveSource">迁移成功后是否删除原位置文件。</param>
public sealed record ProfileRelocationOptions(
    ProfileRelocationMode Mode,
    string TargetRoot = "",
    string Sid = "",
    bool RemoveSource = false);

/// <summary>迁移计划（只读生成，不修改系统）。</summary>
/// <param name="Mode">迁移模式。</param>
/// <param name="CanExecute">当前条件下是否允许真实执行。</param>
/// <param name="Summary">计划摘要或阻塞原因。</param>
/// <param name="Steps">逐条执行步骤。</param>
/// <param name="KnownFolders">常用文件夹迁移计划项。</param>
/// <param name="TargetProfile">完整迁移的目标配置文件。</param>
public sealed record ProfileRelocationPlan(
    ProfileRelocationMode Mode,
    bool CanExecute,
    string Summary,
    IReadOnlyList<string> Steps,
    IReadOnlyList<KnownFolderMigration> KnownFolders,
    ProfileInfo? TargetProfile);

/// <summary>家目录状态总览（状态探测与界面预填使用）。</summary>
/// <param name="UserName">当前用户名。</param>
/// <param name="ProfilePath">当前用户配置文件路径。</param>
/// <param name="CurrentSid">当前用户 SID（未识别时为空）。</param>
/// <param name="Profiles">检测到的本地用户配置文件。</param>
/// <param name="KnownFolders">常用文件夹当前位置。</param>
/// <param name="HasBackup">是否存在上次迁移的备份。</param>
/// <param name="BackupMessage">备份状态说明。</param>
public sealed record ProfileRelocationInspection(
    string UserName,
    string ProfilePath,
    string? CurrentSid,
    IReadOnlyList<ProfileInfo> Profiles,
    IReadOnlyList<KnownFolderInfo> KnownFolders,
    bool HasBackup,
    string BackupMessage);

/// <summary>一次迁移的执行结果。</summary>
/// <param name="Succeeded">是否成功。</param>
/// <param name="DryRun">是否为预演结果。</param>
/// <param name="Message">结果说明。</param>
public sealed record ProfileRelocationResult(bool Succeeded, bool DryRun, string Message);

/// <summary>常用文件夹迁移备份项。</summary>
public sealed class KnownFolderBackupEntry
{
    /// <summary>注册表值名称。</summary>
    public string ValueName { get; set; } = string.Empty;

    /// <summary>迁移前的原始注册表值（未展开环境变量）。</summary>
    public string? OriginalValue { get; set; }

    /// <summary>迁移前该值是否存在。</summary>
    public bool OriginalExists { get; set; }

    /// <summary>迁移前展开后的路径。</summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>迁移后的目标路径。</summary>
    public string TargetPath { get; set; } = string.Empty;
}

/// <summary>完整配置文件迁移备份项。</summary>
public sealed class FullProfileBackupEntry
{
    /// <summary>目标用户 SID。</summary>
    public string Sid { get; set; } = string.Empty;

    /// <summary>迁移前的 ProfileImagePath。</summary>
    public string OriginalImagePath { get; set; } = string.Empty;

    /// <summary>迁移后的 ProfileImagePath。</summary>
    public string NewImagePath { get; set; } = string.Empty;

    /// <summary>ProfileList 键导出文件路径（回滚用）。</summary>
    public string RegExportPath { get; set; } = string.Empty;

    /// <summary>更新时间（UTC，ISO 8601）。</summary>
    public string UpdatedAtUtc { get; set; } = string.Empty;
}

/// <summary>家目录迁移备份文件模型（保存在 ProgramData\DesktopOps\tools\profile-relocation）。</summary>
public sealed class ProfileRelocationBackupDocument
{
    /// <summary>首次创建时间（UTC，ISO 8601）。</summary>
    public string CreatedAtUtc { get; set; } = string.Empty;

    /// <summary>最后更新时间（UTC，ISO 8601）。</summary>
    public string UpdatedAtUtc { get; set; } = string.Empty;

    /// <summary>常用文件夹原始注册表值（首次记录后不再覆盖）。</summary>
    public List<KnownFolderBackupEntry> KnownFolders { get; set; } = [];

    /// <summary>完整配置文件迁移备份（按 SID 保留首次原始值）。</summary>
    public List<FullProfileBackupEntry> FullProfiles { get; set; } = [];
}

/// <summary>家目录迁移所需注册表访问抽象（真实实现走 Windows 注册表 + reg.exe，便于测试替换）。</summary>
public interface IProfileRegistry
{
    /// <summary>当前用户名。</summary>
    string GetCurrentUserName();

    /// <summary>当前用户配置文件路径。</summary>
    string GetCurrentProfilePath();

    /// <summary>枚举 ProfileList 下的本地用户配置文件。</summary>
    IReadOnlyList<ProfileInfo> ListProfiles();

    /// <summary>读取 HKCU User Shell Folders 下的指定值。</summary>
    KnownFolderState ReadUserShellFolder(string valueName);

    /// <summary>写入 HKCU User Shell Folders 的指定值（REG_EXPAND_SZ）。</summary>
    Task<RegistryOperationResult> SetUserShellFolderAsync(string valueName, string value, CancellationToken cancellationToken);

    /// <summary>删除 HKCU User Shell Folders 的指定值（恢复“原本不存在”时使用）。</summary>
    Task<RegistryOperationResult> DeleteUserShellFolderAsync(string valueName, CancellationToken cancellationToken);

    /// <summary>写入 ProfileList\&lt;SID&gt;\ProfileImagePath（REG_EXPAND_SZ）。</summary>
    Task<RegistryOperationResult> SetProfileImagePathAsync(string sid, string value, CancellationToken cancellationToken);

    /// <summary>导出 ProfileList\&lt;SID&gt; 键到 .reg 文件（回滚用）。</summary>
    Task<RegistryOperationResult> ExportProfileListKeyAsync(string sid, string filePath, CancellationToken cancellationToken);
}

/// <summary>家目录迁移所需文件系统访问抽象（便于测试替换）。</summary>
public interface IProfileFileSystem
{
    /// <summary>目录是否存在。</summary>
    bool DirectoryExists(string path);

    /// <summary>目录是否存在且为空（目录不存在时视为空）。</summary>
    bool IsDirectoryEmpty(string path);

    /// <summary>驱动根目录是否就绪。</summary>
    bool IsDriveReady(string driveRoot);

    /// <summary>创建目录（已存在时不报错）。</summary>
    void CreateDirectory(string path);
}
