using System.Globalization;
using System.Text;
using DesktopOps.Core.Unattend;

namespace DesktopOps.Infrastructure.Immunity;

/// <summary>把流氓软件免疫清单编译为首登执行的 PowerShell 脚本（UTF-16LE Base64 命令，按路径分块）。</summary>
public static class ImmunityScriptBuilder
{
    /// <summary>单条 FirstLogonCommand 命令行的最大长度（Windows 上限 32767，留余量）。</summary>
    public const int MaxCommandLineLength = 30000;

    private const string EncodedCommandPrefix =
        "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand ";

    private const string ImmunityDirLiteral = "'C:\\ProgramData\\DesktopOps\\immunity'";

    /// <summary>单脚本明文字符预算；UTF-16 Base64 约放大 2.67 倍，编码后仍远低于命令行上限。</summary>
    private const int ScriptCharBudget = 10000;

    /// <summary>生成首登命令：在每个流氓软件常用安装路径创建只读隐藏系统占位文件，使安装器无法创建同名目录。</summary>
    /// <param name="catalog">已校验免疫清单。</param>
    /// <param name="stepPrefix">命令描述前缀（如 immunity）。</param>
    /// <returns>首登命令列表；清单无路径时为空。</returns>
    public static IReadOnlyList<FirstLogonCommandSpec> BuildFirstLogonCommands(
        ImmunityCatalog catalog,
        string stepPrefix)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentException.ThrowIfNullOrWhiteSpace(stepPrefix);

        var scripts = new List<string>();
        var current = new StringBuilder(ScriptCharBudget);
        var currentPaths = 0;
        AppendHeader(current);

        foreach (var entry in catalog.Entries)
        {
            foreach (var path in entry.Paths)
            {
                current.AppendLine("Imm-Place " + Ps(path));
                currentPaths++;
                if (current.Length >= ScriptCharBudget)
                {
                    AppendFooter(current);
                    scripts.Add(current.ToString());
                    current.Clear();
                    currentPaths = 0;
                    AppendHeader(current);
                }
            }
        }

        if (currentPaths > 0)
        {
            AppendFooter(current);
            scripts.Add(current.ToString());
        }

        var commands = new List<FirstLogonCommandSpec>(scripts.Count);
        for (var i = 0; i < scripts.Count; i++)
        {
            commands.Add(new FirstLogonCommandSpec(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"DesktopOps immunity {stepPrefix} {i + 1}/{scripts.Count}"),
                EncodedCommandPrefix + Convert.ToBase64String(Encoding.Unicode.GetBytes(scripts[i]))));
        }

        return commands;
    }

    private static void AppendHeader(StringBuilder builder)
    {
        builder.AppendLine("# DesktopOps rogue-software immunity (readonly placeholders block silent bundles)");
        builder.AppendLine("$ErrorActionPreference = 'Continue'");
        builder.AppendLine("$immDir = " + ImmunityDirLiteral);
        builder.AppendLine("New-Item -ItemType Directory -Force -Path $immDir | Out-Null");
        builder.AppendLine("function Imm-Log([string]$m) { $t = [string]$m; $t = $t -replace '(?<=://)[^/\\s:@]+:[^/\\s@]+@', '<redacted>@'; $t = $t -replace '(?i)\\b(password|passwd|pwd|token|secret|api[_-]?key|authorization)(\\s*[=:]\\s*)(\"(?:\\\\.|[^\"\\\\])*\"|[^\\s;,}\\]]+)', '$1$2<redacted>'; $t = $t -replace '(?i)(?<!\\S)(--?(?:password|passwd|pwd|token|secret|api-key|apikey))\\s+(\"[^\"]*\"|[^\\s]+)', '$1 <redacted>'; try { [IO.File]::AppendAllText((Join-Path $immDir 'immunity.log'), ((Get-Date).ToString('s') + ' ' + $t) + [Environment]::NewLine, (New-Object System.Text.UTF8Encoding($false))) } catch { [Console]::Error.WriteLine('log-write-failed: immunity') } }");
        builder.AppendLine("function Imm-Place([string]$raw) {");
        builder.AppendLine("  try {");
        builder.AppendLine("    $p = [System.Environment]::ExpandEnvironmentVariables($raw)");
        builder.AppendLine("    if ([string]::IsNullOrWhiteSpace($p)) { Imm-Log ('skipped (empty): ' + $raw); return }");
        builder.AppendLine("    if (Test-Path -LiteralPath $p) { Imm-Log ('skipped (exists): ' + $p); return }");
        builder.AppendLine("    $parent = Split-Path -Parent $p");
        builder.AppendLine("    if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }");
        builder.AppendLine("    New-Item -ItemType File -Path $p -Force | Out-Null");
        builder.AppendLine("    $item = Get-Item -LiteralPath $p -Force");
        builder.AppendLine("    $item.Attributes = [System.IO.FileAttributes]::ReadOnly -bor [System.IO.FileAttributes]::Hidden -bor [System.IO.FileAttributes]::System");
        builder.AppendLine("    Imm-Log ('placeholder: ' + $p)");
        builder.AppendLine("  } catch { Imm-Log ('failed: ' + $raw + ' | ' + $_.Exception.Message) }");
        builder.AppendLine("}");
    }

    private static void AppendFooter(StringBuilder builder)
        => builder.AppendLine("Imm-Log 'batch complete'");

    private static string Ps(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
}
