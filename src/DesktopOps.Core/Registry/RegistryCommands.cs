using System.Text;

namespace DesktopOps.Core.Registry;

/// <summary>离线配置单元的加载点与 reg.exe 参数构造。</summary>
public static class RegistryCommands
{
    /// <summary>装载后的根键名。</summary>
    /// <param name="hive">配置单元。</param>
    /// <returns>HKLM 下的装载点。</returns>
    public static string LoadedRoot(string hive)
        => "HKLM\\DesktopOpsOffline_" + hive.ToUpperInvariant();

    /// <summary>配置单元文件路径。</summary>
    /// <param name="offlineWindowsDirectory">离线 Windows 目录。</param>
    /// <param name="hive">配置单元。</param>
    /// <returns>配置单元路径。</returns>
    public static string HiveFilePath(string offlineWindowsDirectory, string hive)
        => Path.Combine(offlineWindowsDirectory, "System32", "config", hive.ToUpperInvariant());

    /// <summary>构造 reg add 参数列表。</summary>
    /// <param name="loadedRoot">装载点。</param>
    /// <param name="spec">写入项。</param>
    /// <returns>参数列表。</returns>
    public static IReadOnlyList<string> BuildAddArguments(string loadedRoot, RegistryValueSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return
        [
            "add",
            loadedRoot + "\\" + spec.KeyPath.Trim().TrimStart('\\'),
            "/v",
            spec.ValueName,
            "/t",
            spec.ValueType.ToUpperInvariant(),
            "/d",
            spec.ValueData,
            "/f"
        ];
    }

    /// <summary>构造可读的多行脚本（用于干跑预览）。</summary>
    /// <param name="offlineWindowsDirectory">离线 Windows 目录。</param>
    /// <param name="items">已启用的写入项。</param>
    /// <returns>脚本文本。</returns>
    public static string BuildScript(
        string offlineWindowsDirectory,
        IReadOnlyList<RegistryValueSpec> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var builder = new StringBuilder();
        foreach (var hive in items.Select(item => item.Hive.ToUpperInvariant()).Distinct(StringComparer.Ordinal))
        {
            AppendLine(builder, "reg.exe load " + Quote(LoadedRoot(hive)) + " " + Quote(HiveFilePath(offlineWindowsDirectory, hive)));
            foreach (var item in items.Where(item => string.Equals(item.Hive, hive, StringComparison.OrdinalIgnoreCase)))
            {
                var args = BuildAddArguments(LoadedRoot(hive), item);
                var line = new StringBuilder("reg.exe");
                foreach (var argument in args)
                {
                    line.Append(' ').Append(Quote(argument));
                }

                AppendLine(builder, line.ToString());
            }

            AppendLine(builder, "reg.exe unload " + Quote(LoadedRoot(hive)));
        }

        return builder.ToString();
    }

    private static void AppendLine(StringBuilder builder, string line)
        => builder.Append(line).Append("\r\n");

    private static string Quote(string value)
        => value.IndexOfAny([' ', '\t', '"']) < 0 ? value : "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
