using Microsoft.Win32;
using Win32Registry = Microsoft.Win32.Registry;

namespace DesktopOps.Infrastructure.Software;

/// <summary>软件安装/配源共用的可执行文件定位器：解析命令绝对路径、Python 安装位置与 uv 可执行文件。</summary>
internal static class SoftwareExecutableResolver
{
    /// <summary>
    /// 解析命令可执行文件：优先使用当前进程 PATH，未命中再查注册表刷新后的机器/用户 PATH，
    /// 解决同一次会话内刚装完 Python 后当前进程 PATH 过旧的问题；python 优先真实安装目录而非应用商店别名。
    /// </summary>
    public static string ResolveExecutablePath(string command, string? pythonExecutablePath = null)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return command;
        }

        if (string.Equals(command, "python", StringComparison.OrdinalIgnoreCase))
        {
            return ResolvePythonExecutable(pythonExecutablePath);
        }

        if (Path.IsPathRooted(command))
        {
            return command;
        }

        return SearchExecutableOnPath(command) ?? command;
    }

    /// <summary>定位 Python 解释器：显式注入 → 注册表 PythonCore → %ProgramFiles%\Python3* → 刷新后的 PATH（跳过 WindowsApps 商店别名）。</summary>
    public static string ResolvePythonExecutable(string? pythonExecutablePath = null)
    {
        if (!string.IsNullOrWhiteSpace(pythonExecutablePath))
        {
            return pythonExecutablePath!;
        }

        foreach (var installPath in ReadPythonInstallPaths())
        {
            var python = Path.Combine(installPath, "python.exe");
            if (File.Exists(python))
            {
                return python;
            }
        }

        foreach (var directory in EnumeratePythonInstallDirectories())
        {
            var python = Path.Combine(directory, "python.exe");
            if (File.Exists(python))
            {
                return python;
            }
        }

        var fromPath = SearchExecutableOnPath("python");
        if (fromPath is not null && !IsWindowsAppsAlias(fromPath))
        {
            return fromPath;
        }

        return "python";
    }

    /// <summary>定位 uv 可执行文件：测试注入目录 → Python 同级 Scripts（pip 安装首选）→ 注册表/ProgramFiles Python → 旧版 .local\bin → WinGet Links → 刷新后的 PATH。</summary>
    public static string ResolveUvExecutable(string? pythonExecutablePath = null, string? userBinDirectory = null)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<string>
        {
            string.IsNullOrWhiteSpace(userBinDirectory) ? string.Empty : Path.Combine(userBinDirectory, "uv.exe")
        };

        var python = ResolvePythonExecutable(pythonExecutablePath);
        if (Path.IsPathRooted(python))
        {
            var pythonDirectory = Path.GetDirectoryName(python);
            if (!string.IsNullOrWhiteSpace(pythonDirectory))
            {
                candidates.Add(Path.Combine(pythonDirectory, "Scripts", "uv.exe"));
            }
        }

        foreach (var installPath in ReadPythonInstallPaths())
        {
            candidates.Add(Path.Combine(installPath, "Scripts", "uv.exe"));
        }

        foreach (var directory in EnumeratePythonInstallDirectories())
        {
            candidates.Add(Path.Combine(directory, "Scripts", "uv.exe"));
        }

        // 兼容旧版 zip 安装与 winget 安装。
        candidates.Add(string.IsNullOrWhiteSpace(userProfile) ? string.Empty : Path.Combine(userProfile, ".local", "bin", "uv.exe"));
        candidates.Add(string.IsNullOrWhiteSpace(localAppData) ? string.Empty : Path.Combine(localAppData, "Microsoft", "WinGet", "Links", "uv.exe"));
        var resolvedUv = SearchExecutableOnPath("uv");
        if (resolvedUv is not null && !IsWindowsAppsAlias(resolvedUv))
        {
            candidates.Add(resolvedUv);
        }

        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                return candidate;
            }
        }

        return "uv";
    }

    /// <summary>读取注册表 PythonCore 各版本安装目录（HKLM/HKCU），按版本从高到低排序。</summary>
    public static List<string> ReadPythonInstallPaths()
    {
        var found = new List<(Version Version, string Path)>();
        foreach (var (root, subKeyPath) in new[]
                 {
                     (Win32Registry.LocalMachine, @"SOFTWARE\Python\PythonCore"),
                     (Win32Registry.CurrentUser, @"SOFTWARE\Python\PythonCore")
                 })
        {
            try
            {
                using var core = root.OpenSubKey(subKeyPath);
                if (core is null)
                {
                    continue;
                }

                foreach (var versionKeyName in core.GetSubKeyNames())
                {
                    using var versionKey = core.OpenSubKey(versionKeyName);
                    using var installPathKey = versionKey?.OpenSubKey("InstallPath");
                    if (installPathKey?.GetValue(string.Empty) is string installPath && !string.IsNullOrWhiteSpace(installPath))
                    {
                        var trimmed = installPath.TrimEnd('\\', '/');
                        if (trimmed.Length > 0 && Directory.Exists(trimmed))
                        {
                            found.Add((ParsePythonRegistryVersion(versionKeyName), trimmed));
                        }
                    }
                }
            }
            catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
            }
        }

        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in found
                     .OrderByDescending(entry => entry.Version)
                     .ThenBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (seen.Add(item.Path))
            {
                results.Add(item.Path);
            }
        }

        return results;
    }

    private static IEnumerable<string> EnumeratePythonInstallDirectories()
    {
        string programFiles;
        try
        {
            programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        }
        catch (Exception exception) when (exception is PlatformNotSupportedException or IOException)
        {
            yield break;
        }

        if (string.IsNullOrWhiteSpace(programFiles) || !Directory.Exists(programFiles))
        {
            yield break;
        }

        string[] directories;
        try
        {
            directories = Directory.GetDirectories(programFiles, "Python3*");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var directory in OrderPythonInstallDirectories(directories))
        {
            yield return directory;
        }
    }

    internal static IEnumerable<string> OrderPythonInstallDirectories(IEnumerable<string> directories)
        => directories
            .OrderByDescending(ParsePythonDirectoryVersion)
            .ThenByDescending(path => path, StringComparer.OrdinalIgnoreCase);

    private static Version ParsePythonRegistryVersion(string versionKeyName)
    {
        var dash = versionKeyName.IndexOf('-');
        var text = dash >= 0 ? versionKeyName[..dash] : versionKeyName;
        return Version.TryParse(text, out var version) ? version : new Version(0, 0);
    }

    internal static Version ParsePythonDirectoryVersion(string directory)
    {
        var name = Path.GetFileName(directory.TrimEnd('\\', '/'));
        if (!name.StartsWith("Python", StringComparison.OrdinalIgnoreCase))
        {
            return new Version(0, 0);
        }

        var digits = name["Python".Length..];
        if (digits.Length == 0 || !digits.All(char.IsDigit))
        {
            return new Version(0, 0);
        }

        if (digits.Length == 1)
        {
            return new Version(digits[0] - '0', 0);
        }

        return int.TryParse(digits.AsSpan(1), out var minor)
            ? new Version(digits[0] - '0', minor)
            : new Version(0, 0);
    }

    private static string? SearchExecutableOnPath(string command)
    {
        foreach (var directory in EnumerateExecutableSearchDirectories())
        {
            foreach (var extension in new[] { string.Empty, ".exe", ".cmd", ".bat", ".com" })
            {
                try
                {
                    var candidate = Path.Combine(directory, command + extension);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                }
            }
        }

        return null;
    }

    private static bool IsWindowsAppsAlias(string path)
        => path.Contains(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> EnumerateExecutableSearchDirectories()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rawPaths = new List<string?>
        {
            Environment.GetEnvironmentVariable("PATH"),
            ReadRegistryPath(Win32Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment"),
            ReadRegistryPath(Win32Registry.CurrentUser, "Environment")
        };
        foreach (var raw in rawPaths)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            foreach (var entry in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string expanded;
                try
                {
                    expanded = Environment.ExpandEnvironmentVariables(entry).Trim().Trim('"');
                }
                catch (ArgumentException)
                {
                    continue;
                }

                if (expanded.Length > 0 && seen.Add(expanded))
                {
                    yield return expanded;
                }
            }
        }
    }

    private static string? ReadRegistryPath(RegistryKey root, string subKeyPath)
    {
        try
        {
            using var key = root.OpenSubKey(subKeyPath);
            return key?.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
