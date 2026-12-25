using System.Globalization;
using System.Text.Json;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Tools.ProfileRelocation;

/// <summary>
/// 家目录迁移核心服务：
/// 1) 在线迁移常用文件夹（桌面/文档/下载/图片/音乐/视频）到其他磁盘并更新 User Shell Folders；
/// 2) 离线完整迁移用户配置文件并更新 ProfileList\ProfileImagePath（需 WinPE 或另一管理员账户）；
/// 3) 按备份恢复注册表路径。
/// 所有注册表写入经 reg.exe、文件复制经 robocopy.exe 并统一走 <see cref="IProcessRunner"/>；
/// 执行前自动备份原始注册表值，计划生成（预演）只读不修改系统。
/// </summary>
public sealed class ProfileRelocationService
{
    private const int RobocopySuccessExitCode = 8;
    private static readonly TimeSpan RobocopyTimeout = TimeSpan.FromHours(6);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly KnownFolderDefinition[] KnownFolderDefinitions =
    [
        new("Desktop", "桌面", "Desktop"),
        new("Personal", "文档", "Documents"),
        new("{374DE290-123F-4565-9164-39C4925E467B}", "下载", "Downloads"),
        new("My Pictures", "图片", "Pictures"),
        new("My Music", "音乐", "Music"),
        new("My Video", "视频", "Videos")
    ];

    private readonly IProcessRunner _processRunner;
    private readonly IProfileRegistry _registry;
    private readonly IProfileFileSystem _fileSystem;
    private readonly string _backupDirectory;

    /// <summary>创建家目录迁移服务。</summary>
    /// <param name="processRunner">进程执行器（reg.exe / robocopy.exe）。</param>
    /// <param name="registry">注册表访问抽象。</param>
    /// <param name="fileSystem">文件系统访问抽象。</param>
    /// <param name="backupDirectory">注册表备份目录。</param>
    public ProfileRelocationService(
        IProcessRunner processRunner,
        IProfileRegistry registry,
        IProfileFileSystem fileSystem,
        string backupDirectory)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        ArgumentException.ThrowIfNullOrWhiteSpace(backupDirectory);
        _backupDirectory = Path.GetFullPath(backupDirectory);
    }

    /// <summary>迁移备份 JSON 路径。</summary>
    public string BackupPath => Path.Combine(_backupDirectory, "profile-relocation-backup.json");

    /// <summary>读取当前家目录状态与常用文件夹位置（只读）。</summary>
    public ProfileRelocationInspection Inspect()
    {
        var profilePath = NormalizePath(_registry.GetCurrentProfilePath());
        var profiles = _registry.ListProfiles();
        var currentSid = profiles.FirstOrDefault(profile => profile.IsCurrentUser)?.Sid;
        var knownFolders = ReadKnownFolderInfos(profilePath);
        var (backup, _) = TryLoadBackup();
        var hasBackup = backup is not null && (backup.KnownFolders.Count > 0 || backup.FullProfiles.Count > 0);
        var backupMessage = hasBackup
            ? $"上次迁移备份：{backup!.UpdatedAtUtc}（常用文件夹 {backup.KnownFolders.Count} 项，完整配置文件 {backup.FullProfiles.Count} 项），可随时恢复注册表路径"
            : "尚未进行过迁移（无备份）";
        return new ProfileRelocationInspection(
            _registry.GetCurrentUserName(),
            profilePath,
            currentSid,
            profiles,
            knownFolders,
            hasBackup,
            backupMessage);
    }

    /// <summary>生成迁移计划（只读，不修改系统）。</summary>
    public ProfileRelocationPlan BuildPlan(ProfileRelocationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Mode switch
        {
            ProfileRelocationMode.KnownFolders => BuildKnownFoldersPlan(options),
            ProfileRelocationMode.FullProfile => BuildFullProfilePlan(options),
            ProfileRelocationMode.Restore => BuildRestorePlan(),
            _ => Blocked(options.Mode, "未知的迁移模式：" + options.Mode)
        };
    }

    /// <summary>执行或预演家目录迁移。</summary>
    public async Task<ProfileRelocationResult> ExecuteAsync(
        ProfileRelocationOptions options,
        bool dryRun,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        var plan = BuildPlan(options);
        if (dryRun)
        {
            progress?.Report(1);
            return new ProfileRelocationResult(true, true, BuildDryRunMessage(plan));
        }

        if (!plan.CanExecute)
        {
            return new ProfileRelocationResult(false, false, plan.Summary);
        }

        try
        {
            return options.Mode switch
            {
                ProfileRelocationMode.KnownFolders => await ExecuteKnownFoldersAsync(plan, options, progress, cancellationToken).ConfigureAwait(false),
                ProfileRelocationMode.FullProfile => await ExecuteFullProfileAsync(plan, options, progress, cancellationToken).ConfigureAwait(false),
                ProfileRelocationMode.Restore => await ExecuteRestoreAsync(progress, cancellationToken).ConfigureAwait(false),
                _ => new ProfileRelocationResult(false, false, "未知的迁移模式：" + options.Mode)
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return new ProfileRelocationResult(false, false, "家目录迁移失败：" + exception.Message);
        }
    }

    private ProfileRelocationPlan BuildKnownFoldersPlan(ProfileRelocationOptions options)
    {
        var profilePath = NormalizePath(_registry.GetCurrentProfilePath());
        if (string.IsNullOrWhiteSpace(options.TargetRoot))
        {
            return Blocked(ProfileRelocationMode.KnownFolders, $"未指定目标目录（例如 D:\\Users\\{_registry.GetCurrentUserName()}）。");
        }

        var error = ValidateTarget(options.TargetRoot, [profilePath]);
        if (error is not null)
        {
            return Blocked(ProfileRelocationMode.KnownFolders, error);
        }

        var targetRoot = NormalizePath(options.TargetRoot);
        var knownFolders = ReadKnownFolderInfos(profilePath);
        var items = new List<KnownFolderMigration>(knownFolders.Count);
        foreach (var folder in knownFolders)
        {
            var target = NormalizePath(Path.Combine(targetRoot, folder.SubFolderName));
            var alreadyAtTarget = PathsEqual(folder.CurrentPath, target);
            var cloudVariable = alreadyAtTarget ? null : FindCloudSyncVariable(folder.CurrentPath);
            var skipReason = cloudVariable is null
                ? null
                : $"当前位置位于 {cloudVariable} 云同步目录内，已跳过（避免破坏云同步）";
            var needsCopy = !alreadyAtTarget && skipReason is null && _fileSystem.DirectoryExists(folder.CurrentPath);
            items.Add(new KnownFolderMigration(
                folder.ValueName,
                folder.DisplayName,
                folder.CurrentPath,
                target,
                needsCopy,
                alreadyAtTarget,
                skipReason));
        }

        var pending = items.Where(item => !item.AlreadyAtTarget && item.SkipReason is null).ToList();
        if (pending.Count == 0)
        {
            var skipped = items.Where(item => item.SkipReason is not null).ToList();
            var noOpSummary = skipped.Count == 0
                ? $"常用文件夹已全部位于目标目录 {targetRoot}，无需重复迁移。"
                : $"没有需要迁移的常用文件夹（{string.Join("、", skipped.Select(item => item.DisplayName))} 位于云同步目录，已跳过）。";
            var noOpSteps = skipped.Count == 0
                ? new List<string> { "常用文件夹注册表路径均已指向目标目录，无需操作。" }
                : skipped.Select(item => $"{item.DisplayName}：{item.SkipReason}").ToList();
            return new ProfileRelocationPlan(
                ProfileRelocationMode.KnownFolders,
                true,
                noOpSummary,
                noOpSteps,
                items,
                null);
        }

        var steps = new List<string> { $"备份当前常用文件夹注册表值到 {BackupPath}。" };
        foreach (var item in pending)
        {
            steps.Add(item.NeedsCopy
                ? $"将 {item.DisplayName}（{item.SourcePath}）复制到 {item.TargetPath}（robocopy，成功后才改注册表）。"
                : $"创建目标目录 {item.TargetPath} 并更新注册表（原目录不存在，仅改路径）。");
            steps.Add($"修改 HKCU\\...\\User Shell Folders 的 {item.ValueName} 为 {item.TargetPath}（REG_EXPAND_SZ）并回读校验。");
        }

        if (options.RemoveSource)
        {
            steps.Add("注册表更新完成后清理原位置已成功复制的文件（被占用的文件会保留并提示）。");
        }

        var skippedItems = items.Where(item => item.SkipReason is not null).ToList();
        if (skippedItems.Count > 0)
        {
            steps.Add("跳过：" + string.Join("；", skippedItems.Select(item => $"{item.DisplayName} {item.SkipReason}")) + "。");
        }

        steps.Add("迁移完成后注销重新登录或重启 Explorer 使新路径生效。");
        var summary = $"将把 {pending.Count} 个常用文件夹迁移到 {targetRoot}（先复制后改注册表；原位置文件{(options.RemoveSource ? "迁移后清理" : "保留")}）；可在线执行，但需注销或重启 Explorer 生效。";
        return new ProfileRelocationPlan(ProfileRelocationMode.KnownFolders, true, summary, steps, items, null);
    }

    private ProfileRelocationPlan BuildFullProfilePlan(ProfileRelocationOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Sid))
        {
            return Blocked(ProfileRelocationMode.FullProfile, "未指定要迁移的用户配置文件 SID；请从检测到的配置文件列表中选择。");
        }

        var profiles = _registry.ListProfiles();
        var profile = profiles.FirstOrDefault(item => string.Equals(item.Sid, options.Sid.Trim(), StringComparison.OrdinalIgnoreCase));
        if (profile is null)
        {
            return Blocked(ProfileRelocationMode.FullProfile, "ProfileList 中不存在 SID：" + options.Sid);
        }

        if (profile.IsCurrentUser)
        {
            return Blocked(
                ProfileRelocationMode.FullProfile,
                $"不能在线迁移当前正在使用的配置文件（{profile.AccountName}）：请登录其他管理员账户或在 WinPE 中运行本工具；当前账户可改用“仅迁移常用文件夹”。");
        }

        if (string.IsNullOrWhiteSpace(options.TargetRoot))
        {
            return Blocked(ProfileRelocationMode.FullProfile, $"未指定目标目录（例如 D:\\Users\\{profile.AccountName}）。");
        }

        var currentProfilePath = NormalizePath(_registry.GetCurrentProfilePath());
        var error = ValidateTarget(options.TargetRoot, [currentProfilePath, profile.ImagePath]);
        if (error is not null)
        {
            return Blocked(ProfileRelocationMode.FullProfile, error);
        }

        var source = NormalizePath(profile.ImagePath);
        var target = NormalizePath(options.TargetRoot);
        if (PathsEqual(source, target))
        {
            return new ProfileRelocationPlan(
                ProfileRelocationMode.FullProfile,
                true,
                $"用户 {profile.AccountName} 的 ProfileImagePath 已指向 {target}，无需重复迁移。",
                ["ProfileImagePath 已指向目标位置，无需操作。"],
                [],
                profile);
        }

        if (!_fileSystem.DirectoryExists(source))
        {
            return Blocked(ProfileRelocationMode.FullProfile, "找不到原配置文件目录：" + source);
        }

        if (_fileSystem.DirectoryExists(target) && !_fileSystem.IsDirectoryEmpty(target))
        {
            return Blocked(ProfileRelocationMode.FullProfile, "目标目录已存在且非空（为避免覆盖数据已中止）：" + target);
        }

        var steps = new List<string>
        {
            $"导出 HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\ProfileList\\{profile.Sid} 到备份目录（回滚用）。",
            $"将配置文件 {source} 复制到 {target}（robocopy，不覆盖原目录）。",
            $"备份原 ProfileImagePath（{profile.ImagePath}）到 {BackupPath}。",
            $"修改 ProfileImagePath 为 {target}（REG_EXPAND_SZ）并回读校验。"
        };
        if (options.RemoveSource)
        {
            steps.Add("更新成功后删除原配置文件目录（高风险，默认不删除）。");
        }

        steps.Add("下次该用户登录将从新位置加载配置文件。");
        var summary = $"将把用户 {profile.AccountName}（SID {profile.Sid}）的完整配置文件从 {source} 迁移到 {target}；请确保该用户已注销。原目录{(options.RemoveSource ? "迁移后删除" : "保留作为备份")}。";
        return new ProfileRelocationPlan(
            ProfileRelocationMode.FullProfile,
            true,
            summary,
            steps,
            [],
            profile);
    }

    private ProfileRelocationPlan BuildRestorePlan()
    {
        var (backup, error) = TryLoadBackup();
        if (backup is null)
        {
            return Blocked(ProfileRelocationMode.Restore, error ?? "没有可恢复的迁移备份（尚未通过本工具迁移过家目录）。");
        }

        var steps = new List<string>();
        foreach (var entry in backup.KnownFolders)
        {
            steps.Add(entry.OriginalExists && entry.OriginalValue is not null
                ? $"恢复 User Shell Folders 的 {entry.ValueName} 为 {entry.OriginalValue}。"
                : $"删除 User Shell Folders 的 {entry.ValueName}（迁移前原本不存在）。");
        }

        foreach (var entry in backup.FullProfiles)
        {
            steps.Add($"恢复 ProfileList\\{entry.Sid} 的 ProfileImagePath 为 {entry.OriginalImagePath}（备份 .reg：{entry.RegExportPath}）。");
        }

        if (steps.Count == 0)
        {
            return Blocked(ProfileRelocationMode.Restore, "备份文件中没有可恢复的迁移记录。");
        }

        steps.Add("仅恢复注册表路径，已迁移的文件不会自动移回原位置。");
        var summary = $"将从备份 {BackupPath} 恢复注册表路径（常用文件夹 {backup.KnownFolders.Count} 项，完整配置文件 {backup.FullProfiles.Count} 项）。";
        return new ProfileRelocationPlan(ProfileRelocationMode.Restore, true, summary, steps, [], null);
    }

    private async Task<ProfileRelocationResult> ExecuteKnownFoldersAsync(
        ProfileRelocationPlan plan,
        ProfileRelocationOptions options,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var pending = plan.KnownFolders
            .Where(item => !item.AlreadyAtTarget && item.SkipReason is null)
            .ToList();
        if (pending.Count == 0)
        {
            progress?.Report(1);
            return new ProfileRelocationResult(true, false, plan.Summary);
        }

        var backup = LoadOrCreateBackup();
        foreach (var item in pending)
        {
            var entry = backup.KnownFolders.FirstOrDefault(
                existing => string.Equals(existing.ValueName, item.ValueName, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                var state = _registry.ReadUserShellFolder(item.ValueName);
                backup.KnownFolders.Add(new KnownFolderBackupEntry
                {
                    ValueName = item.ValueName,
                    OriginalValue = state.RawValue,
                    OriginalExists = state.Exists,
                    SourcePath = item.SourcePath,
                    TargetPath = item.TargetPath
                });
            }
            else
            {
                entry.TargetPath = item.TargetPath;
            }
        }

        SaveBackup(backup);

        var details = new List<string>();
        var total = pending.Count * 3;
        var done = 0;
        foreach (var item in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _fileSystem.CreateDirectory(item.TargetPath);
            progress?.Report(++done / (double)total);

            if (item.NeedsCopy)
            {
                var copy = await RunRobocopyAsync(item.SourcePath, item.TargetPath, move: false, cancellationToken).ConfigureAwait(false);
                if (!copy.Succeeded)
                {
                    return new ProfileRelocationResult(
                        false,
                        false,
                        $"复制 {item.DisplayName} 失败（{copy.Error}）：{item.SourcePath} → {item.TargetPath}。已中止，该文件夹注册表未改动；请检查磁盘空间与文件占用后重试；已完成项可用“恢复上次迁移”还原。\n已完成：{FormatDetails(details)}");
                }
            }

            progress?.Report(++done / (double)total);
            var write = await _registry.SetUserShellFolderAsync(item.ValueName, item.TargetPath, cancellationToken).ConfigureAwait(false);
            if (!write.Succeeded)
            {
                return new ProfileRelocationResult(
                    false,
                    false,
                    $"更新注册表 {item.ValueName} 失败（{write.ErrorMessage}）；{item.DisplayName} 已复制到 {item.TargetPath}，但路径未切换。\n已完成：{FormatDetails(details)}");
            }

            var verify = _registry.ReadUserShellFolder(item.ValueName);
            if (!verify.Exists || string.IsNullOrWhiteSpace(verify.ExpandedPath) || !PathsEqual(verify.ExpandedPath, item.TargetPath))
            {
                return new ProfileRelocationResult(
                    false,
                    false,
                    $"注册表回读校验失败：{item.ValueName} 期望 {item.TargetPath}，实际 {verify.ExpandedPath ?? "（空）"}。\n已完成：{FormatDetails(details)}");
            }

            if (options.RemoveSource && item.NeedsCopy)
            {
                var purge = await RunRobocopyAsync(item.SourcePath, item.TargetPath, move: true, cancellationToken).ConfigureAwait(false);
                details.Add(purge.Succeeded
                    ? $"{item.DisplayName} → {item.TargetPath}（原位置已清理）"
                    : $"{item.DisplayName} → {item.TargetPath}（原位置仍有文件未删除：{purge.Error}）");
            }
            else
            {
                details.Add($"{item.DisplayName} → {item.TargetPath}");
            }

            progress?.Report(++done / (double)total);
        }

        SaveBackup(backup);
        progress?.Report(1);
        var kept = options.RemoveSource
            ? "原位置文件已尝试清理（被占用的文件会保留）"
            : "原位置文件已保留作为备份";
        return new ProfileRelocationResult(
            true,
            false,
            $"已迁移 {pending.Count} 个常用文件夹到 {NormalizePath(options.TargetRoot)}：\n{FormatDetails(details)}\n{kept}；请注销重新登录或重启 Explorer 使新路径生效。如需撤销，可再次运行并选择“恢复上次迁移”。");
    }

    private async Task<ProfileRelocationResult> ExecuteFullProfileAsync(
        ProfileRelocationPlan plan,
        ProfileRelocationOptions options,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var profile = plan.TargetProfile ?? throw new InvalidOperationException("完整迁移计划缺少目标配置文件。");
        var source = NormalizePath(profile.ImagePath);
        var target = NormalizePath(options.TargetRoot);
        if (PathsEqual(source, target))
        {
            progress?.Report(1);
            return new ProfileRelocationResult(true, false, plan.Summary);
        }

        var backup = LoadOrCreateBackup();
        var existing = backup.FullProfiles.FirstOrDefault(
            entry => string.Equals(entry.Sid, profile.Sid, StringComparison.OrdinalIgnoreCase));
        var originalImagePath = existing?.OriginalImagePath ?? profile.ImagePath;
        var total = options.RemoveSource ? 6 : 5;
        var done = 0;

        _fileSystem.CreateDirectory(_backupDirectory);
        var exportPath = Path.Combine(
            _backupDirectory,
            string.Create(CultureInfo.InvariantCulture, $"ProfileList-{profile.Sid}-{DateTime.Now:yyyyMMdd-HHmmss}.reg"));
        var export = await _registry.ExportProfileListKeyAsync(profile.Sid, exportPath, cancellationToken).ConfigureAwait(false);
        if (!export.Succeeded)
        {
            return new ProfileRelocationResult(false, false, $"导出 ProfileList 注册表备份失败（{export.ErrorMessage}），已中止，未做任何修改。");
        }

        progress?.Report(++done / (double)total);
        var parent = Path.GetDirectoryName(target);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            _fileSystem.CreateDirectory(parent);
        }

        var copy = await RunRobocopyAsync(source, target, move: false, cancellationToken).ConfigureAwait(false);
        if (!copy.Succeeded)
        {
            return new ProfileRelocationResult(
                false,
                false,
                $"复制配置文件失败（{copy.Error}）：{source} → {target}。注册表未修改，已中止；请检查目标磁盘空间与文件占用后重试。");
        }

        progress?.Report(++done / (double)total);
        if (existing is null)
        {
            backup.FullProfiles.Add(new FullProfileBackupEntry
            {
                Sid = profile.Sid,
                OriginalImagePath = originalImagePath,
                NewImagePath = target,
                RegExportPath = exportPath,
                UpdatedAtUtc = Now()
            });
        }
        else
        {
            existing.OriginalImagePath = originalImagePath;
            existing.NewImagePath = target;
            existing.RegExportPath = exportPath;
            existing.UpdatedAtUtc = Now();
        }

        SaveBackup(backup);
        progress?.Report(++done / (double)total);

        var write = await _registry.SetProfileImagePathAsync(profile.Sid, target, cancellationToken).ConfigureAwait(false);
        if (!write.Succeeded)
        {
            return new ProfileRelocationResult(
                false,
                false,
                $"更新 ProfileImagePath 失败（{write.ErrorMessage}）；配置文件副本位于 {target}，原配置与注册表未切换。");
        }

        progress?.Report(++done / (double)total);
        var verify = _registry.ListProfiles().FirstOrDefault(
            item => string.Equals(item.Sid, profile.Sid, StringComparison.OrdinalIgnoreCase));
        if (verify is null || !PathsEqual(verify.ImagePath, target))
        {
            var rollback = await _registry.SetProfileImagePathAsync(profile.Sid, originalImagePath, cancellationToken).ConfigureAwait(false);
            return new ProfileRelocationResult(
                false,
                false,
                $"ProfileImagePath 回读校验失败（实际：{verify?.ImagePath ?? "（未找到）"}，期望：{target}）；"
                + (rollback.Succeeded ? "已恢复原 ProfileImagePath。" : $"恢复原 ProfileImagePath 也失败（{rollback.ErrorMessage}），请手动导入备份：{exportPath}"));
        }

        var purgeNote = "原配置文件目录保留作为备份";
        if (options.RemoveSource)
        {
            var purge = await RunRobocopyAsync(source, target, move: true, cancellationToken).ConfigureAwait(false);
            purgeNote = purge.Succeeded
                ? "原配置文件目录已删除"
                : $"原配置文件目录未能完全删除（{purge.Error}），可能仍有文件被占用，请注销相关用户后手动清理：{source}";
        }

        progress?.Report(1);
        return new ProfileRelocationResult(
            true,
            false,
            $"已将用户 {profile.AccountName}（SID {profile.Sid}）的配置文件从 {source} 迁移到 {target}，并更新 ProfileImagePath。\n"
            + $"{purgeNote}；注册表备份：{exportPath}。\n"
            + "下次该用户登录将从新位置加载配置文件。如需撤销：在界面选择“恢复上次迁移”，或导入上述 .reg 备份。");
    }

    private async Task<ProfileRelocationResult> ExecuteRestoreAsync(
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var (backup, error) = TryLoadBackup();
        if (backup is null)
        {
            return new ProfileRelocationResult(false, false, error ?? "没有可恢复的迁移备份。");
        }

        var details = new List<string>();
        var failures = new List<string>();
        var total = Math.Max(1, backup.KnownFolders.Count + backup.FullProfiles.Count);
        var done = 0;

        foreach (var entry in backup.KnownFolders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = entry.OriginalExists && entry.OriginalValue is not null
                ? await _registry.SetUserShellFolderAsync(entry.ValueName, entry.OriginalValue, cancellationToken).ConfigureAwait(false)
                : await _registry.DeleteUserShellFolderAsync(entry.ValueName, cancellationToken).ConfigureAwait(false);
            if (result.Succeeded)
            {
                details.Add($"{entry.ValueName} → {(entry.OriginalExists ? entry.OriginalValue : "（删除，恢复为未配置）")}");
            }
            else
            {
                failures.Add($"{entry.ValueName}: {result.ErrorMessage}");
            }

            progress?.Report(++done / (double)total);
        }

        foreach (var entry in backup.FullProfiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await _registry.SetProfileImagePathAsync(entry.Sid, entry.OriginalImagePath, cancellationToken).ConfigureAwait(false);
            if (result.Succeeded)
            {
                details.Add($"ProfileList\\{entry.Sid}\\ProfileImagePath → {entry.OriginalImagePath}");
            }
            else
            {
                failures.Add($"ProfileList\\{entry.Sid}: {result.ErrorMessage}");
            }

            progress?.Report(++done / (double)total);
        }

        progress?.Report(1);
        if (failures.Count > 0)
        {
            return new ProfileRelocationResult(
                false,
                false,
                "部分注册表项恢复失败：\n" + string.Join("\n", failures)
                + (details.Count > 0 ? "\n已恢复：\n" + FormatDetails(details) : string.Empty)
                + "\n完整备份文件：" + BackupPath);
        }

        return new ProfileRelocationResult(
            true,
            false,
            "已恢复迁移前的注册表路径：\n" + FormatDetails(details)
            + "\n注意：已迁移的文件不会自动移回原位置；请注销重新登录或重启 Explorer 使路径生效。");
    }

    private async Task<RobocopyResult> RunRobocopyAsync(
        string source,
        string target,
        bool move,
        CancellationToken cancellationToken)
    {
        var arguments = new List<string>
        {
            source,
            target,
            "/E",
            "/COPY:DAT",
            "/DCOPY:T",
            "/XJ",
            "/R:1",
            "/W:1",
            "/NFL",
            "/NDL",
            "/NP",
            "/NJH",
            "/NJS"
        };
        if (move)
        {
            arguments.Add("/MOVE");
        }

        var result = await _processRunner.RunAsync(
            new ProcessRequest
            {
                FileName = "robocopy.exe",
                Arguments = arguments,
                Timeout = RobocopyTimeout
            },
            cancellationToken).ConfigureAwait(false);
        if (result.TimedOut)
        {
            return new RobocopyResult(false, "robocopy 执行超时");
        }

        if (result.ExitCode < 0 || result.ExitCode >= RobocopySuccessExitCode)
        {
            var detail = string.IsNullOrWhiteSpace(result.StandardError) ? string.Empty : "：" + result.StandardError.Trim();
            return new RobocopyResult(false, string.Create(CultureInfo.InvariantCulture, $"robocopy 退出码 {result.ExitCode}{detail}"));
        }

        return new RobocopyResult(true, string.Empty);
    }

    private string? ValidateTarget(string target, IReadOnlyList<string> protectedPaths)
    {
        if (!Path.IsPathFullyQualified(target))
        {
            return "目标目录必须是绝对路径（例如 D:\\Users\\用户名）：" + target;
        }

        if (target.StartsWith(@"\\", StringComparison.Ordinal) || target.StartsWith("//", StringComparison.Ordinal))
        {
            return "目标目录不支持 UNC/网络路径：" + target;
        }

        string full;
        try
        {
            full = Path.GetFullPath(target);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "目标目录非法：" + target;
        }

        var root = Path.GetPathRoot(full);
        if (string.IsNullOrWhiteSpace(root))
        {
            return "无法识别目标磁盘：" + target;
        }

        if (!_fileSystem.IsDriveReady(root))
        {
            return "目标磁盘不可用或未就绪：" + root;
        }

        if (string.Equals(NormalizePath(full), NormalizePath(root), StringComparison.OrdinalIgnoreCase))
        {
            return "目标目录不能直接是磁盘根目录：" + full;
        }

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var protectedPath in protectedPaths.Append(windows))
        {
            if (string.IsNullOrWhiteSpace(protectedPath))
            {
                continue;
            }

            if (IsSameOrUnder(full, protectedPath))
            {
                return "目标目录不能位于受保护目录（当前用户家目录或系统目录）内：" + full;
            }

            if (IsSameOrUnder(protectedPath, full))
            {
                return "目标目录不能包含受保护目录（当前用户家目录或系统目录）：" + full;
            }
        }

        return null;
    }

    private string BuildDryRunMessage(ProfileRelocationPlan plan)
    {
        if (plan.CanExecute)
        {
            var steps = string.Join("\n", plan.Steps.Select((step, index) => $"{index + 1}. {step}"));
            return "预演：" + plan.Summary + "\n" + steps + "\n未实际复制文件或修改注册表。";
        }

        var inspection = Inspect();
        var lines = new List<string>
        {
            "预演（未实际执行）：" + plan.Summary,
            $"当前用户：{inspection.UserName}，配置文件：{inspection.ProfilePath}",
            "常用文件夹：" + string.Join("、", inspection.KnownFolders.Select(folder => $"{folder.DisplayName}={folder.CurrentPath}")),
            inspection.BackupMessage,
            "用法：在界面点击“迁移家目录”选择目标目录；或在命令行传入 --action known-folders|full-profile|restore --target <目标目录> [--sid <SID>] [--removeSource true]。"
        };
        return string.Join("\n", lines);
    }

    private List<KnownFolderInfo> ReadKnownFolderInfos(string profilePath)
    {
        var list = new List<KnownFolderInfo>(KnownFolderDefinitions.Length);
        foreach (var definition in KnownFolderDefinitions)
        {
            var state = _registry.ReadUserShellFolder(definition.ValueName);
            var path = state.Exists && !string.IsNullOrWhiteSpace(state.ExpandedPath)
                ? NormalizePath(state.ExpandedPath)
                : NormalizePath(Path.Combine(profilePath, definition.SubFolderName));
            list.Add(new KnownFolderInfo(
                definition.ValueName,
                definition.DisplayName,
                definition.SubFolderName,
                path,
                state.Exists,
                IsSameOrUnder(path, profilePath)));
        }

        return list;
    }

    private ProfileRelocationBackupDocument LoadOrCreateBackup()
    {
        if (!File.Exists(BackupPath))
        {
            var now = Now();
            return new ProfileRelocationBackupDocument { CreatedAtUtc = now, UpdatedAtUtc = now };
        }

        var (document, error) = TryLoadBackup();
        if (document is null)
        {
            // 备份损坏时不覆盖原文件，直接中止以避免丢失可恢复信息
            throw new InvalidOperationException(error ?? "迁移备份文件不可用：" + BackupPath);
        }

        return document;
    }

    private void SaveBackup(ProfileRelocationBackupDocument document)
    {
        var directory = Path.GetDirectoryName(BackupPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        document.UpdatedAtUtc = Now();
        var temporary = BackupPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(document, JsonOptions));
        File.Move(temporary, BackupPath, overwrite: true);
    }

    private (ProfileRelocationBackupDocument? Document, string? Error) TryLoadBackup()
    {
        if (!File.Exists(BackupPath))
        {
            return (null, "没有可恢复的迁移备份（尚未通过本工具迁移过家目录）。");
        }

        try
        {
            var document = JsonSerializer.Deserialize<ProfileRelocationBackupDocument>(File.ReadAllText(BackupPath), JsonOptions);
            return document is null
                ? (null, "迁移备份文件内容为空或已损坏：" + BackupPath)
                : (document, null);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return (null, "迁移备份文件无法读取：" + exception.Message);
        }
    }

    private static string? FindCloudSyncVariable(string path)
    {
        foreach (var variable in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            var root = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(root) && IsSameOrUnder(path, root))
            {
                return variable;
            }
        }

        return null;
    }

    private static ProfileRelocationPlan Blocked(ProfileRelocationMode mode, string message)
        => new(mode, false, message, [], [], null);

    private static string FormatDetails(List<string> details)
        => details.Count == 0 ? "（无）" : string.Join("\n", details);

    private static string Now() => DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

    private static string NormalizePath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path.Trim());
            var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.EndsWith(':') ? trimmed + Path.DirectorySeparatorChar : trimmed;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim();
        }
    }

    private static bool PathsEqual(string left, string right)
        => string.Equals(NormalizePath(left), NormalizePath(right), StringComparison.OrdinalIgnoreCase);

    private static bool IsSameOrUnder(string candidate, string root)
    {
        var normalizedCandidate = NormalizePath(candidate);
        var normalizedRoot = NormalizePath(root);
        if (string.Equals(normalizedCandidate, normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var prefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;
        return normalizedCandidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record KnownFolderDefinition(string ValueName, string DisplayName, string SubFolderName);

    private sealed record RobocopyResult(bool Succeeded, string Error);
}
