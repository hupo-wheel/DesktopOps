using System.Text.RegularExpressions;
using DesktopOps.Infrastructure.Paths;

namespace DesktopOps.Infrastructure.Security;

/// <summary>凭据存储：只暴露条目是否存在与文件路径，密码解密发生在 PowerShell 子进程内。</summary>
public interface ICredentialStore
{
    /// <summary>凭据条目是否存在。</summary>
    /// <param name="name">条目名。</param>
    /// <returns>是否存在。</returns>
    bool Exists(string name);

    /// <summary>解析凭据文件绝对路径。</summary>
    /// <param name="name">条目名。</param>
    /// <returns>文件路径。</returns>
    string ResolvePath(string name);
}

/// <summary>基于 DPAPI（CurrentUser）加密文件的凭据存储。</summary>
public sealed partial class DpapiFileCredentialStore : ICredentialStore
{
    /// <summary>创建凭据存储。</summary>
    /// <param name="directory">凭据目录；默认 ProgramData\DesktopOps\credentials。</param>
    public DpapiFileCredentialStore(string? directory = null)
    {
        DirectoryPath = string.IsNullOrWhiteSpace(directory)
            ? Path.Combine(DesktopOpsPaths.CreateDefault().RootDirectory, "credentials")
            : Path.GetFullPath(directory);
    }

    /// <summary>凭据目录。</summary>
    public string DirectoryPath { get; }

    /// <inheritdoc />
    public bool Exists(string name) => File.Exists(ResolvePath(name));

    /// <inheritdoc />
    public string ResolvePath(string name)
    {
        if (!CredentialNameRegex().IsMatch(name))
        {
            throw new ArgumentException(
                "凭据条目名只能包含字母、数字、点、下划线与连字符（1-64 字符）。",
                nameof(name));
        }

        return Path.Combine(DirectoryPath, name + ".bin");
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex CredentialNameRegex();
}
