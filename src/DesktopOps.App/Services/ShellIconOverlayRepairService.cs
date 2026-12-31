using System.Runtime.InteropServices;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Optimization;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.App.Services;

/// <summary>Shell 图标角标自愈结果。</summary>
/// <param name="NeededRepair">是否执行了注册表清理/迁移或图标补写。</param>
/// <param name="IconWritten">是否补写了透明图标。</param>
/// <param name="DanglingRemoved">是否删除了悬空 Shell Icons 值。</param>
/// <param name="Message">诊断信息。</param>
public sealed record ShellIconRepairResult(
    bool NeededRepair,
    bool IconWritten,
    bool DanglingRemoved,
    string Message);

/// <summary>
/// 启动时自愈 Shell Icons：29/77 的旧空白图标覆盖直接删除，
/// 179 迁移到修复后的 %SystemRoot%\BlankOverlay.ico；只通知 Shell，不强制结束 Explorer。
/// </summary>
public sealed class ShellIconOverlayRepairService
{
    private const string ShellIconsKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons";

    private readonly IStructuredLogger _logger;
    private readonly IProcessRunner _processRunner;

    /// <summary>创建服务。</summary>
    public ShellIconOverlayRepairService(IStructuredLogger logger, IProcessRunner processRunner)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(processRunner);
        _logger = logger;
        _processRunner = processRunner;
    }

    /// <summary>执行自愈并写结构化日志。</summary>
    public async Task<ShellIconRepairResult> RepairAndLogAsync(CancellationToken cancellationToken)
    {
        var result = Repair();
        await _logger.LogAsync(
            LogEntry.Create(
                result.NeededRepair ? LogLevel.Information : LogLevel.Debug,
                "app.shell_icons.repair",
                properties: new Dictionary<string, object?>
                {
                    ["neededRepair"] = result.NeededRepair,
                    ["iconWritten"] = result.IconWritten,
                    ["danglingRemoved"] = result.DanglingRemoved,
                    ["message"] = result.Message
                }),
            cancellationToken).ConfigureAwait(false);
        if (result.NeededRepair)
        {
            await NotifyShellAsync(cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>执行自愈（读取/写入 64 位注册表视图）。</summary>
    public static ShellIconRepairResult Repair()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new ShellIconRepairResult(false, false, false, "non-windows");
        }

        var windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return RepairCore(
            windowsDirectory,
            name => ReadShellIconValue(name),
            name => DeleteShellIconValue(name),
            BlankIconAsset.Load,
            SetShellIconValue);
    }

    /// <summary>核心可测试逻辑：注册表读写与图标字节由回调注入。</summary>
    public static ShellIconRepairResult RepairCore(
        string windowsDirectory,
        Func<string, string?> readValue,
        Action<string> deleteValue,
        Func<byte[]> iconLoader,
        Action<string, string>? writeValue = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(windowsDirectory);
        ArgumentNullException.ThrowIfNull(readValue);
        ArgumentNullException.ThrowIfNull(deleteValue);
        ArgumentNullException.ThrowIfNull(iconLoader);

        var newTarget = Path.Combine(windowsDirectory, BlankIconAsset.TargetFileName);
        var deleted = new List<string>();
        var notes = new List<string>();
        var iconWritten = false;

        foreach (var name in new[] { "29", "77" })
        {
            var value = readValue(name);
            if (!IsOverlayReference(value, windowsDirectory))
            {
                continue;
            }

            try
            {
                deleteValue(name);
                deleted.Add(name);
            }
            catch (Exception exception) when (IsRecoverable(exception))
            {
                notes.Add("delete " + name + " failed: " + exception.Message);
            }
        }

        var value179 = readValue("179");
        var migrated179 = false;
        if (IsOverlayReference(value179, windowsDirectory))
        {
            var targetReady = BlankIconAsset.IsValidIcoFile(newTarget);
            string? writeError = null;
            if (!targetReady)
            {
                (targetReady, iconWritten, writeError) = TryWriteIcon(newTarget, iconLoader);
            }

            if (targetReady)
            {
                var expanded = value179 is null ? null : Environment.ExpandEnvironmentVariables(value179.Trim());
                var alreadyNew = string.Equals(value179?.Trim(), BlankIconAsset.TargetPath, StringComparison.OrdinalIgnoreCase)
                    || PathsEqual(expanded, newTarget);
                if (!alreadyNew && writeValue is not null)
                {
                    try
                    {
                        writeValue("179", BlankIconAsset.TargetPath);
                        migrated179 = true;
                    }
                    catch (Exception exception) when (IsRecoverable(exception))
                    {
                        notes.Add("migrate 179 failed: " + exception.Message);
                    }
                }
            }
            else
            {
                notes.Add("BlankOverlay.ico write failed: " + (writeError ?? "unknown"));
                try
                {
                    deleteValue("179");
                    deleted.Add("179");
                }
                catch (Exception exception) when (IsRecoverable(exception))
                {
                    notes.Add("delete 179 failed: " + exception.Message);
                }
            }
        }

        var changed = iconWritten || deleted.Count > 0 || migrated179;

        var message = deleted.Count > 0 ? "removed values: " + string.Join(',', deleted) : "no values removed";
        if (iconWritten)
        {
            message += "; wrote " + newTarget;
        }

        if (notes.Count > 0)
        {
            message += "; " + string.Join("; ", notes);
        }

        return new ShellIconRepairResult(changed, iconWritten, deleted.Count > 0, message);
    }

    private static (bool Ready, bool Written, string? Error) TryWriteIcon(string targetPath, Func<byte[]> iconLoader)
    {
        var tempPath = targetPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            var bytes = iconLoader();
            if (!BlankIconAsset.IsValidIco(bytes) || !BlankIconAsset.IsExpectedContent(bytes))
            {
                return (false, false, "embedded blank.ico content mismatch");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, targetPath, overwrite: true);
            return (BlankIconAsset.IsValidIcoFile(targetPath), true, null);
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            return (false, false, exception.Message);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception exception) when (IsRecoverable(exception))
            {
                _ = exception;
            }
        }
    }

    private static bool IsRecoverable(Exception exception)
        => exception is IOException or UnauthorizedAccessException or InvalidOperationException;

    private static bool PathsEqual(string? left, string right)
    {
        if (string.IsNullOrWhiteSpace(left) || !Path.IsPathRooted(left))
        {
            return false;
        }

        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>判断注册表值是否引用新旧 DesktopOps 空白图标路径。</summary>
    public static bool IsBlankIconReference(string? value, string windowsDirectory)
        => IsOverlayReference(value, windowsDirectory);

    private static bool IsOverlayReference(string? value, string windowsDirectory)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (BlankIconAsset.IsTargetPath(value) || BlankIconAsset.IsLegacyTargetPath(value))
        {
            return true;
        }

        var expanded = Environment.ExpandEnvironmentVariables(value.Trim());
        return PathsEqual(expanded, Path.Combine(windowsDirectory, BlankIconAsset.TargetFileName))
            || PathsEqual(expanded, Path.Combine(windowsDirectory, "Blank.ico"));
    }

    private static string? ReadShellIconValue(string name)
    {
        try
        {
            using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(
                Microsoft.Win32.RegistryHive.LocalMachine,
                Microsoft.Win32.RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(ShellIconsKeyPath, writable: false);
            return key?.GetValue(
                name,
                null,
                Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static void SetShellIconValue(string name, string value)
    {
        using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(
            Microsoft.Win32.RegistryHive.LocalMachine,
            Microsoft.Win32.RegistryView.Registry64);
        using var key = baseKey.CreateSubKey(ShellIconsKeyPath, writable: true)
            ?? throw new InvalidOperationException("无法打开 Shell Icons 注册表键。");
        key.SetValue(name, value, Microsoft.Win32.RegistryValueKind.ExpandString);
    }

    private static void DeleteShellIconValue(string name)
    {
        using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(
            Microsoft.Win32.RegistryHive.LocalMachine,
            Microsoft.Win32.RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(ShellIconsKeyPath, writable: true)
            ?? throw new InvalidOperationException("无法打开 Shell Icons 注册表键。");
        if (key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            key.DeleteValue(name, throwOnMissingValue: false);
        }
    }

    private async Task NotifyShellAsync(CancellationToken cancellationToken)
    {
        try
        {
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            _ = exception;
        }

        var ie4uinitPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "ie4uinit.exe");
        foreach (var argument in new[] { "-ClearIconCache", "-show" })
        {
            try
            {
                await _processRunner.RunAsync(
                    new ProcessRequest
                    {
                        FileName = ie4uinitPath,
                        Arguments = [argument],
                        Timeout = TimeSpan.FromSeconds(15)
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
            {
                _ = exception;
            }
        }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
