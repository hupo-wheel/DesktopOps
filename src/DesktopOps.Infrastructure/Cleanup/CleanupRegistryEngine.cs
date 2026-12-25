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

/// <summary>“此电脑”第三方命名空间快捷方式探测结果。</summary>
/// <param name="Succeeded">是否探测成功。</param>
/// <param name="EntryCount">第三方入口数量。</param>
/// <param name="Error">失败原因（成功时为 null）。</param>
public sealed record CleanupThisPcLinksProbeResult(bool Succeeded, int EntryCount, string? Error);

/// <summary>“此电脑”第三方命名空间快捷方式清理结果。</summary>
/// <param name="Succeeded">是否执行成功。</param>
/// <param name="DeletedCount">已删除的第三方入口数量。</param>
/// <param name="DeletedEntries">已删除入口的名称列表。</param>
/// <param name="Error">失败原因（成功时为 null）。</param>
public sealed record CleanupThisPcLinksDeleteResult(
    bool Succeeded,
    int DeletedCount,
    IReadOnlyList<string> DeletedEntries,
    string? Error);

/// <summary>
/// 注册表类清理：清理“右键新建”菜单中失去文件关联的 ShellNew 残留项。
/// 仅当扩展名键缺少默认 ProgID 且没有 OpenWithProgids 时删除其 ShellNew 子键，不删除扩展名键本身。
/// </summary>
public static class CleanupRegistryEngine
{
    private const string ThisPcNamespacePath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\MyComputer\NameSpace";

    /// <summary>Windows 自带的“此电脑”文件夹命名空间 GUID（必须保留）。</summary>
    public static readonly IReadOnlySet<string> BuiltinThisPcNamespaceGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "{088e3905-0323-4b02-9826-5d99428e115f}",
        "{1CF1260C-4DD0-4ebb-811F-33C572699FDE}",
        "{24ad3ad4-a569-4530-98e1-ab02f9417aa8}",
        "{374DE290-123F-4565-9164-39C4925E467B}",
        "{3ADD1653-EB32-4cb0-BBD7-DFA0ABB5ACCA}",
        "{3dfdf296-dbec-4fb4-81d1-6a3438bcf4de}",
        "{A0953C92-50DC-43bf-BE83-3742FED03C9C}",
        "{A8CDFF1C-4878-43be-B5FD-F8091C1C60D0}",
        "{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}",
        "{d3162b92-9365-467a-956b-92703aca08af}",
        "{f86fa3ab-70d2-4fc7-9c99-fcbf05467f3a}",
        "{31C0DD25-9439-4F12-BF41-7FF4EDA38722}",
        "{0DB7E03F-FC29-4DC6-9020-FF41B59E513A}",
        "{450D8FBA-AD25-11D0-98A8-0800361B1103}",
        "{59031a47-3f72-44a7-89c5-5595fe6b30ee}",
        "{20D04FE0-3AEA-1069-A2D8-08002B30309D}"
    };

    /// <summary>判断“此电脑”命名空间子键是否为第三方软件注入的快捷方式。</summary>
    /// <param name="keyName">子键名。</param>
    /// <returns>非系统自带 GUID 时返回 true。</returns>
    public static bool IsThirdPartyThisPcNamespaceEntry(string keyName)
    {
        if (keyName.Length < 38 || keyName[0] != '{' || keyName[^1] != '}')
        {
            return false;
        }

        return !BuiltinThisPcNamespaceGuids.Contains(keyName);
    }

    /// <summary>只读探测“此电脑”中第三方软件注入的命名空间快捷方式数量。</summary>
    /// <returns>探测结果。</returns>
    public static CleanupThisPcLinksProbeResult ProbeThirdPartyThisPcNamespaceLinks()
    {
        try
        {
            var count = 0;
            foreach (var (hive, view) in ThisPcNamespaceTargets())
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var key = baseKey.OpenSubKey(ThisPcNamespacePath);
                if (key is null)
                {
                    continue;
                }

                count += key.GetSubKeyNames().Count(IsThirdPartyThisPcNamespaceEntry);
            }

            return new CleanupThisPcLinksProbeResult(true, count, null);
        }
        catch (Exception exception) when (
            exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            return new CleanupThisPcLinksProbeResult(false, 0, "读取注册表失败：" + exception.Message);
        }
    }

    /// <summary>删除“此电脑”中第三方软件注入的命名空间快捷方式（保留系统自带文件夹与磁盘）。</summary>
    /// <returns>清理结果。</returns>
    public static CleanupThisPcLinksDeleteResult DeleteThirdPartyThisPcNamespaceLinks()
    {
        var entries = new List<string>();
        string? error = null;
        foreach (var (hive, view) in ThisPcNamespaceTargets())
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var key = baseKey.OpenSubKey(ThisPcNamespacePath, writable: true);
                if (key is null)
                {
                    continue;
                }

                foreach (var name in key.GetSubKeyNames().Where(IsThirdPartyThisPcNamespaceEntry).ToList())
                {
                    using (var sub = key.OpenSubKey(name))
                    {
                        var label = (sub?.GetValue(null) as string)?.Trim();
                        entries.Add(string.IsNullOrWhiteSpace(label) ? name : $"{label} ({name})");
                    }

                    key.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
                }
            }
            catch (Exception exception) when (
                exception is SecurityException or UnauthorizedAccessException or IOException)
            {
                error ??= "清理注册表失败：" + exception.Message;
            }
        }

        return new CleanupThisPcLinksDeleteResult(error is null, entries.Count, entries, error);
    }

    private static IEnumerable<(RegistryHive Hive, RegistryView View)> ThisPcNamespaceTargets()
    {
        yield return (RegistryHive.LocalMachine, RegistryView.Registry64);
        yield return (RegistryHive.LocalMachine, RegistryView.Registry32);
        yield return (RegistryHive.CurrentUser, RegistryView.Registry64);
    }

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
