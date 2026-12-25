using System.Security;
using Microsoft.Win32;

namespace DesktopOps.Infrastructure.Cleanup;

/// <summary>ShellNew 残留探测结果。</summary>
/// <param name="Succeeded">是否探测成功。</param>
/// <param name="OrphanCount">失去文件关联的 ShellNew 子键数量。</param>
/// <param name="Error">失败原因（成功时为 null）。</param>
public sealed record CleanupRegistryProbeResult(bool Succeeded, int OrphanCount, string? Error);

/// <summary>ShellNew 残留删除结果。</summary>
/// <param name="Succeeded">是否执行成功。</param>
/// <param name="DeletedCount">已删除的 ShellNew 子键数量。</param>
/// <param name="Error">失败原因（成功时为 null）。</param>
public sealed record CleanupRegistryDeleteResult(bool Succeeded, int DeletedCount, string? Error);

/// <summary>
/// 注册表类清理：清理“右键新建”菜单中失去文件关联的 ShellNew 残留项。
/// 仅当扩展名键缺少默认 ProgID 且没有 OpenWithProgids 时删除其 ShellNew 子键，不删除扩展名键本身。
/// </summary>
public static class CleanupRegistryEngine
{
    /// <summary>只读探测 ShellNew 残留数量。</summary>
    /// <param name="hive">注册表根（HKLM / HKCU）。</param>
    /// <param name="rootKey">起始子键（通常为 Software\Classes）。</param>
    /// <returns>探测结果。</returns>
    public static CleanupRegistryProbeResult ProbeShellNewOrphans(RegistryHive hive, string rootKey)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var root = baseKey.OpenSubKey(rootKey);
            if (root is null)
            {
                return new CleanupRegistryProbeResult(true, 0, null);
            }

            var count = 0;
            foreach (var extension in root.GetSubKeyNames())
            {
                if (!extension.StartsWith('.'))
                {
                    continue;
                }

                using var extensionKey = root.OpenSubKey(extension);
                if (extensionKey is null || !IsOrphan(extensionKey))
                {
                    continue;
                }

                count++;
            }

            return new CleanupRegistryProbeResult(true, count, null);
        }
        catch (Exception exception) when (
            exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            return new CleanupRegistryProbeResult(false, 0, "读取注册表失败：" + exception.Message);
        }
    }

    /// <summary>删除 ShellNew 残留子键。</summary>
    /// <param name="hive">注册表根（HKLM / HKCU）。</param>
    /// <param name="rootKey">起始子键（通常为 Software\Classes）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>删除结果。</returns>
    public static CleanupRegistryDeleteResult DeleteShellNewOrphans(
        RegistryHive hive,
        string rootKey,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var root = baseKey.OpenSubKey(rootKey, writable: true);
            if (root is null)
            {
                return new CleanupRegistryDeleteResult(true, 0, null);
            }

            var deleted = 0;
            foreach (var extension in root.GetSubKeyNames().ToList())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!extension.StartsWith('.'))
                {
                    continue;
                }

                using var extensionKey = root.OpenSubKey(extension, writable: true);
                if (extensionKey is null || !IsOrphan(extensionKey))
                {
                    continue;
                }

                extensionKey.DeleteSubKeyTree("ShellNew", throwOnMissingSubKey: false);
                deleted++;
            }

            return new CleanupRegistryDeleteResult(true, deleted, null);
        }
        catch (Exception exception) when (
            exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            return new CleanupRegistryDeleteResult(false, 0, "清理注册表失败：" + exception.Message);
        }
    }

    private static bool IsOrphan(RegistryKey extensionKey)
    {
        using var shellNew = extensionKey.OpenSubKey("ShellNew");
        if (shellNew is null)
        {
            return false;
        }

        var defaultValue = extensionKey.GetValue(null) as string;
        if (!string.IsNullOrWhiteSpace(defaultValue))
        {
            return false;
        }

        using var openWith = extensionKey.OpenSubKey("OpenWithProgids");
        return openWith is null || openWith.GetValueNames().Length == 0;
    }
}
