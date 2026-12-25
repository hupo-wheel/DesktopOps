namespace DesktopOps.Infrastructure.Software;

/// <summary>单条快捷方式重命名结果。</summary>
public sealed record DesktopShortcutRenameOutcome(
    string SourcePath,
    string? DestinationPath,
    bool Renamed,
    string? Error);

/// <summary>安装后桌面快捷方式重命名器：按清单规则替换桌面 *.lnk 文件名中的指定文字。</summary>
public static class DesktopShortcutRenamer
{
    /// <summary>对默认桌面目录（公共桌面 + 当前用户桌面）执行重命名。</summary>
    public static IReadOnlyList<DesktopShortcutRenameOutcome> Apply(
        IReadOnlyList<DesktopShortcutRenameDefinition> renames)
    {
        ArgumentNullException.ThrowIfNull(renames);
        var directories = new List<string>();
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        var user = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!string.IsNullOrWhiteSpace(common))
        {
            directories.Add(common);
        }

        if (!string.IsNullOrWhiteSpace(user))
        {
            directories.Add(user);
        }

        return Apply(renames, directories);
    }

    /// <summary>对指定桌面目录执行重命名（便于测试注入目录）。</summary>
    public static IReadOnlyList<DesktopShortcutRenameOutcome> Apply(
        IReadOnlyList<DesktopShortcutRenameDefinition> renames,
        IReadOnlyList<string> desktopDirectories)
    {
        ArgumentNullException.ThrowIfNull(renames);
        ArgumentNullException.ThrowIfNull(desktopDirectories);
        var outcomes = new List<DesktopShortcutRenameOutcome>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawDirectory in desktopDirectories)
        {
            if (string.IsNullOrWhiteSpace(rawDirectory))
            {
                continue;
            }

            string directory;
            try
            {
                directory = Path.GetFullPath(rawDirectory);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                outcomes.Add(new DesktopShortcutRenameOutcome(rawDirectory, null, false, exception.Message));
                continue;
            }

            if (!seen.Add(directory) || !Directory.Exists(directory))
            {
                continue;
            }

            string[] files;
            try
            {
                files = Directory.GetFiles(directory, "*.lnk", SearchOption.TopDirectoryOnly);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                outcomes.Add(new DesktopShortcutRenameOutcome(directory, null, false, exception.Message));
                continue;
            }

            foreach (var file in files)
            {
                var currentName = Path.GetFileNameWithoutExtension(file);
                var renamedName = currentName;
                foreach (var rename in renames)
                {
                    if (string.IsNullOrEmpty(rename.From) || string.IsNullOrEmpty(rename.To))
                    {
                        continue;
                    }

                    renamedName = renamedName.Replace(rename.From!, rename.To!, StringComparison.Ordinal);
                }

                if (string.Equals(currentName, renamedName, StringComparison.Ordinal))
                {
                    continue;
                }

                var destination = Path.Combine(directory, renamedName + Path.GetExtension(file));
                try
                {
                    File.Move(file, destination, overwrite: true);
                    outcomes.Add(new DesktopShortcutRenameOutcome(file, destination, true, null));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    outcomes.Add(new DesktopShortcutRenameOutcome(file, destination, false, exception.Message));
                }
            }
        }

        return outcomes;
    }
}
