using System.Globalization;
using System.Security;
using DesktopOps.Infrastructure.Processes;
using Microsoft.Win32;

namespace DesktopOps.Infrastructure.Tools.ProfileRelocation;

/// <summary>
/// 真实注册表访问：读取走只读 Registry API，写入/导出走 reg.exe（经 <see cref="IProcessRunner"/>，
/// 可 mock、有日志、有退出码）。
/// </summary>
public sealed class WindowsProfileRegistry : IProfileRegistry
{
    /// <summary>ProfileList 注册表路径。</summary>
    public const string ProfileListKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

    /// <summary>User Shell Folders 注册表路径（HKCU）。</summary>
    public const string UserShellFoldersKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";

    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(1);
    private readonly IProcessRunner _runner;

    /// <summary>创建注册表访问实现。</summary>
    /// <param name="runner">进程执行器（用于 reg.exe）。</param>
    public WindowsProfileRegistry(IProcessRunner runner)
        => _runner = runner ?? throw new ArgumentNullException(nameof(runner));

    /// <inheritdoc />
    public string GetCurrentUserName() => Environment.UserName;

    /// <inheritdoc />
    public string GetCurrentProfilePath() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <inheritdoc />
    public IReadOnlyList<ProfileInfo> ListProfiles()
    {
        var currentProfile = GetCurrentProfilePath();
        var profiles = new List<ProfileInfo>();
        try
        {
            using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(ProfileListKeyPath);
            if (root is null)
            {
                return [];
            }

            foreach (var sid in root.GetSubKeyNames())
            {
                if (!sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? imagePath;
                using (var key = root.OpenSubKey(sid))
                {
                    imagePath = key?.GetValue("ProfileImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                }

                if (string.IsNullOrWhiteSpace(imagePath))
                {
                    continue;
                }

                var expanded = Environment.ExpandEnvironmentVariables(imagePath).TrimEnd('\\');
                var accountName = Path.GetFileName(expanded);
                if (string.IsNullOrWhiteSpace(accountName))
                {
                    accountName = sid;
                }

                var isCurrent = string.Equals(
                    expanded.TrimEnd('\\'),
                    currentProfile.TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase);
                profiles.Add(new ProfileInfo(sid, accountName, expanded, isCurrent));
            }
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            return [];
        }

        return profiles
            .OrderBy(profile => profile.IsCurrentUser ? 0 : 1)
            .ThenBy(profile => profile.AccountName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <inheritdoc />
    public KnownFolderState ReadUserShellFolder(string valueName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(valueName);
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(UserShellFoldersKeyPath);
            var raw = key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (raw is null)
            {
                return new KnownFolderState(valueName, null, null, false);
            }

            return new KnownFolderState(valueName, raw, Environment.ExpandEnvironmentVariables(raw), true);
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            return new KnownFolderState(valueName, null, null, false);
        }
    }

    /// <inheritdoc />
    public Task<RegistryOperationResult> SetUserShellFolderAsync(
        string valueName,
        string value,
        CancellationToken cancellationToken)
        => RunRegAsync(
            ["add", @"HKCU\" + UserShellFoldersKeyPath, "/v", valueName, "/t", "REG_EXPAND_SZ", "/d", value, "/f"],
            cancellationToken);

    /// <inheritdoc />
    public Task<RegistryOperationResult> DeleteUserShellFolderAsync(string valueName, CancellationToken cancellationToken)
        => RunRegAsync(
            ["delete", @"HKCU\" + UserShellFoldersKeyPath, "/v", valueName, "/f"],
            cancellationToken);

    /// <inheritdoc />
    public Task<RegistryOperationResult> SetProfileImagePathAsync(
        string sid,
        string value,
        CancellationToken cancellationToken)
        => RunRegAsync(
            [
                "add",
                @"HKLM\" + ProfileListKeyPath + "\\" + sid,
                "/v",
                "ProfileImagePath",
                "/t",
                "REG_EXPAND_SZ",
                "/d",
                value,
                "/f"
            ],
            cancellationToken);

    /// <inheritdoc />
    public Task<RegistryOperationResult> ExportProfileListKeyAsync(
        string sid,
        string filePath,
        CancellationToken cancellationToken)
        => RunRegAsync(
            ["export", @"HKLM\" + ProfileListKeyPath + "\\" + sid, filePath, "/y"],
            cancellationToken);

    private async Task<RegistryOperationResult> RunRegAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var result = await _runner.RunAsync(
            new ProcessRequest
            {
                FileName = "reg.exe",
                Arguments = arguments,
                Timeout = CommandTimeout
            },
            cancellationToken).ConfigureAwait(false);
        if (result.TimedOut)
        {
            return new RegistryOperationResult(false, result.ExitCode, "reg.exe 执行超时");
        }

        if (result.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(result.StandardError)
                ? string.Create(CultureInfo.InvariantCulture, $"reg.exe 退出码 {result.ExitCode}")
                : result.StandardError.Trim();
            return new RegistryOperationResult(false, result.ExitCode, detail);
        }

        return new RegistryOperationResult(true, 0, string.Empty);
    }
}
