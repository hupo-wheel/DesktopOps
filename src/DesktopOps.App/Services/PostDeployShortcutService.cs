using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Deployment;

namespace DesktopOps.App.Services;

/// <summary>部署后首登自动启动时创建公共桌面与开始菜单快捷方式。</summary>
public static class PostDeployShortcutService
{
    private const string ShortcutFileName = "DesktopOps Assistant.lnk";
    private const string ShortcutDescription = "DesktopOps Assistant";

    /// <summary>
    /// 创建或覆盖公共桌面与公共开始菜单中的 DesktopOps Assistant 快捷方式。
    /// 目标可执行文件缺失或 COM 调用失败时仅记录警告并继续，不抛出异常。
    /// </summary>
    /// <param name="logger">结构化日志器（可选）。</param>
    /// <returns>成功创建/覆盖的快捷方式数量（0-2）。</returns>
    public static int EnsureShortcuts(IStructuredLogger? logger = null)
    {
        var target = Path.Combine(AppContext.BaseDirectory, PostDeployConstants.AppExecutableName);
        if (!File.Exists(target))
        {
            Log(logger, LogLevel.Warning, "app.postdeploy.shortcuts.skipped", new Dictionary<string, object?>
            {
                ["reason"] = "target-missing",
                ["target"] = target
            });
            return 0;
        }

        var created = 0;
        foreach (var shortcutPath in EnumerateShortcutPaths())
        {
            if (TryCreateShortcut(shortcutPath, target, logger))
            {
                created++;
            }
        }

        return created;
    }

    private static IEnumerable<string> EnumerateShortcutPaths()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktop))
        {
            var publicRoot = Environment.GetEnvironmentVariable("PUBLIC");
            desktop = string.IsNullOrWhiteSpace(publicRoot)
                ? Path.Combine(Path.GetPathRoot(AppContext.BaseDirectory) ?? @"C:\", "Users", "Public", "Desktop")
                : Path.Combine(publicRoot!, "Desktop");
        }

        yield return Path.Combine(desktop, ShortcutFileName);

        var startMenu = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
        if (string.IsNullOrWhiteSpace(startMenu))
        {
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(programData))
            {
                programData = Environment.GetEnvironmentVariable("ProgramData") ?? @"C:\ProgramData";
            }

            startMenu = Path.Combine(programData, "Microsoft", "Windows", "Start Menu");
        }

        yield return Path.Combine(startMenu, "Programs", ShortcutFileName);
    }

    private static bool TryCreateShortcut(string shortcutPath, string target, IStructuredLogger? logger)
    {
        object? shell = null;
        object? shortcut = null;
        try
        {
            var directory = Path.GetDirectoryName(shortcutPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                Log(logger, LogLevel.Warning, "app.postdeploy.shortcut.failed", new Dictionary<string, object?>
                {
                    ["path"] = shortcutPath,
                    ["error"] = "WScript.Shell 不可用"
                });
                return false;
            }

            shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                Log(logger, LogLevel.Warning, "app.postdeploy.shortcut.failed", new Dictionary<string, object?>
                {
                    ["path"] = shortcutPath,
                    ["error"] = "无法创建 WScript.Shell 实例"
                });
                return false;
            }

            shortcut = shellType.InvokeMember(
                "CreateShortcut", BindingFlags.InvokeMethod, null, shell, [shortcutPath], CultureInfo.InvariantCulture);
            if (shortcut is null)
            {
                Log(logger, LogLevel.Warning, "app.postdeploy.shortcut.failed", new Dictionary<string, object?>
                {
                    ["path"] = shortcutPath,
                    ["error"] = "CreateShortcut 返回空"
                });
                return false;
            }

            var shortcutType = shortcut.GetType();
            shortcutType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, [target], CultureInfo.InvariantCulture);
            shortcutType.InvokeMember(
                "WorkingDirectory", BindingFlags.SetProperty, null, shortcut, [AppContext.BaseDirectory], CultureInfo.InvariantCulture);
            shortcutType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, [ShortcutDescription], CultureInfo.InvariantCulture);
            shortcutType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null, CultureInfo.InvariantCulture);

            Log(logger, LogLevel.Information, "app.postdeploy.shortcut.created", new Dictionary<string, object?>
            {
                ["path"] = shortcutPath,
                ["target"] = target
            });
            return true;
        }
        catch (Exception exception)
        {
            Log(logger, LogLevel.Warning, "app.postdeploy.shortcut.failed", new Dictionary<string, object?>
            {
                ["path"] = shortcutPath,
                ["error"] = exception.Message
            });
            return false;
        }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut))
            {
                try
                {
                    Marshal.FinalReleaseComObject(shortcut);
                }
                catch (Exception)
                {
                    // 释放 COM 对象失败不影响结果。
                }
            }

            if (shell is not null && Marshal.IsComObject(shell))
            {
                try
                {
                    Marshal.FinalReleaseComObject(shell);
                }
                catch (Exception)
                {
                    // 释放 COM 对象失败不影响结果。
                }
            }
        }
    }

    private static void Log(IStructuredLogger? logger, LogLevel level, string message, IReadOnlyDictionary<string, object?> properties)
    {
        if (logger is null)
        {
            return;
        }

        try
        {
            _ = logger.LogAsync(LogEntry.Create(level, message, properties: properties), CancellationToken.None);
        }
        catch (Exception)
        {
            // 日志失败不阻断快捷方式创建。
        }
    }
}
