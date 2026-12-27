using System.Runtime.InteropServices;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Optimization;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.App.Services;

/// <summary>Shell 图标角标自愈结果。</summary>
/// <param name="NeededRepair">是否存在指向缺失/损坏 Blank.ico 的配置。</param>
/// <param name="IconWritten">是否补写了透明图标。</param>
/// <param name="DanglingRemoved">是否删除了悬空 Shell Icons 值。</param>
/// <param name="Message">诊断信息。</param>
public sealed record ShellIconRepairResult(
    bool NeededRepair,
    bool IconWritten,
    bool DanglingRemoved,
    string Message);

/// <summary>
/// 启动时自愈 Shell Icons 29/77/179 指向的 %SystemRoot%\Blank.ico：
/// 缺失或损坏则补写透明图标；写入失败才删除悬空值；只通知 Shell，不强制结束 Explorer。
/// </summary>
public sealed class ShellIconOverlayRepairService
{
    private const string ShellIconsKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons";

    private static readonly string[] OverlayValueNames = ["29", "77", "179"];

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

    /// <summary>执行自愈（读取 64 位注册表视图）。</summary>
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
            BlankIconAsset.Load);
    }

    /// <summary>核心可测试逻辑：读取/删除注册表值由回调注入。</summary>
    public static ShellIconRepairResult RepairCore(
        string windowsDirectory,
        Func<string, string?> readValue,
        Action<string> deleteValue,
        Func<byte[]> iconLoader)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(windowsDirectory);
        ArgumentNullException.ThrowIfNull(readValue);
        ArgumentNullException.ThrowIfNull(deleteValue);
        ArgumentNullException.ThrowIfNull(iconLoader);

        var targetPath = Path.Combine(windowsDirectory, "Blank.ico");
        var referenced = OverlayValueNames
            .Select(name => new { Name = name, Value = readValue(name) })
            .Where(item => IsBlankIconReference(item.Value, windowsDirectory))
            .ToList();
        if (referenced.Count == 0)
        {
            return new ShellIconRepairResult(false, false, false, "no dangling Shell Icons reference");
        }

        if (BlankIconAsset.IsValidIcoFile(targetPath))
        {
            return new ShellIconRepairResult(false, false, false, "Blank.ico already valid");
        }

        var written = false;
        string? writeError = null;
        try
        {
            Directory.CreateDirectory(windowsDirectory);
            var bytes = iconLoader();
            if (!BlankIconAsset.IsValidIco(bytes))
            {
                writeError = "embedded blank.ico is invalid";
            }
            else
            {
                var tempPath = targetPath + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllBytes(tempPath, bytes);
                File.Move(tempPath, targetPath, overwrite: true);
                written = BlankIconAsset.IsValidIcoFile(targetPath);
                if (!written)
                {
                    writeError = "Blank.ico verification failed after write";
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            writeError = exception.Message;
        }

        if (written)
        {
            return new ShellIconRepairResult(
                true,
                true,
                false,
                "repaired " + targetPath + " for Shell Icons values: "
                + string.Join(',', referenced.Select(item => item.Name)));
        }

        var removed = 0;
        var deleteErrors = new List<string>();
        foreach (var item in referenced)
        {
            try
            {
                deleteValue(item.Name);
                removed++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                deleteErrors.Add(item.Name + ":" + exception.Message);
            }
        }

        // 图标缓存可能需要下次登录或资源管理器重启才刷新；此处不杀 Explorer，仅记录说明。
        var message = "Blank.ico write failed (" + (writeError ?? "unknown") + "); removed dangling values="
            + removed
            + (deleteErrors.Count > 0 ? "; deleteErrors=" + string.Join('|', deleteErrors) : string.Empty);
        return new ShellIconRepairResult(true, false, removed > 0, message);
    }

    /// <summary>判断注册表值是否指向 windowsDirectory\Blank.ico（支持 %systemroot% 展开形式）。</summary>
    public static bool IsBlankIconReference(string? value, string windowsDirectory)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (string.Equals(trimmed, BlankIconAsset.TargetPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var expanded = Environment.ExpandEnvironmentVariables(trimmed);
        if (!Path.IsPathRooted(expanded))
        {
            return false;
        }

        var expected = Path.Combine(windowsDirectory, "Blank.ico");
        try
        {
            return string.Equals(Path.GetFullPath(expanded), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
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

        try
        {
            var result = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.System),
                        "ie4uinit.exe"),
                    Arguments = ["-show"],
                    Timeout = TimeSpan.FromSeconds(15)
                },
                cancellationToken).ConfigureAwait(false);
            _ = result;
        }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        {
            _ = exception;
        }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
