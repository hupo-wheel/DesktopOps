using System.Text;
using DesktopOps.Core.Remote;

namespace DesktopOps.Infrastructure.Remote;

/// <summary>构造远程执行的 PowerShell 包装脚本，并从输出中提取结构化结果。</summary>
public static class RemoteScriptBuilder
{
    /// <summary>结构化结果起始标记（ASCII 安全，避免编码问题）。</summary>
    public const string PayloadBeginMarker = "##DESKTOPOPS_BEGIN##";

    /// <summary>结构化结果结束标记。</summary>
    public const string PayloadEndMarker = "##DESKTOPOPS_END##";

    /// <summary>错误消息 Base64 标记（stderr 经 ProcessRunner 按 OEM 代码页解码，中文错误必须 ASCII 化传输）。</summary>
    public const string ErrorB64Marker = "##DESKTOPOPS_ERROR_B64##";

    /// <summary>构造包装脚本：DPAPI 解密凭据 → 建立 PSSession → 执行载荷 → 以 Base64(UTF8(JSON)) 回传。</summary>
    /// <param name="target">远程目标。</param>
    /// <param name="credentialFilePath">DPAPI 加密凭据文件路径。</param>
    /// <param name="payloadScript">在目标机执行的脚本。</param>
    /// <returns>包装脚本文本。</returns>
    public static string BuildWrapperScript(
        RemoteTarget target,
        string credentialFilePath,
        string payloadScript)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadScript);

        var payloadBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(payloadScript));
        return BuildCore(
            target,
            credentialFilePath,
            "[System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('" + payloadBase64 + "'))");
    }

    /// <summary>构造包装脚本（载荷经本地临时文件传入）：避免 -EncodedCommand 命令行超长。</summary>
    /// <param name="target">远程目标。</param>
    /// <param name="credentialFilePath">DPAPI 加密凭据文件路径。</param>
    /// <param name="payloadFilePath">本地载荷脚本文本文件路径（UTF-8）。</param>
    /// <returns>包装脚本文本。</returns>
    public static string BuildWrapperFileScript(
        RemoteTarget target,
        string credentialFilePath,
        string payloadFilePath)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadFilePath);

        return BuildCore(
            target,
            credentialFilePath,
            "[System.IO.File]::ReadAllText('" + EscapeSingleQuoted(payloadFilePath) + "', [System.Text.Encoding]::UTF8)");
    }

    private static string BuildCore(
        RemoteTarget target,
        string credentialFilePath,
        string payloadTextExpression)
    {
        var credentialPath = EscapeSingleQuoted(credentialFilePath);
        var host = EscapeSingleQuoted(target.Host.Trim());

        return $$"""
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
Add-Type -AssemblyName System.Security
$credBytes = [System.IO.File]::ReadAllBytes('{{credentialPath}}')
$credJson = [System.Text.Encoding]::UTF8.GetString([System.Security.Cryptography.ProtectedData]::Unprotect($credBytes, $null, [System.Security.Cryptography.DataProtectionScope]::CurrentUser))
$credObj = $credJson | ConvertFrom-Json
$secure = ConvertTo-SecureString -String $credObj.password -AsPlainText -Force
$cred = New-Object System.Management.Automation.PSCredential($credObj.user, $secure)
$credObj = $null
$credJson = $null
$session = $null
try {
    $session = New-PSSession -ComputerName '{{host}}' -Port {{target.Port}} -Credential $cred -ErrorAction Stop
    $payloadText = {{payloadTextExpression}}
    $payload = [ScriptBlock]::Create($payloadText)
    $result = Invoke-Command -Session $session -ScriptBlock $payload -ErrorAction Stop
    $json = if ($null -eq $result) { 'null' } else { $result | ConvertTo-Json -Depth 8 -Compress }
    [Console]::Out.WriteLine('{{PayloadBeginMarker}}')
    [Console]::Out.WriteLine([System.Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($json)))
    [Console]::Out.WriteLine('{{PayloadEndMarker}}')
    exit 0
}
catch {
    $message = $_.Exception.Message
    if ($null -ne $_.Exception.InnerException) {
        $message = $message + ' -> ' + $_.Exception.InnerException.Message
    }
    [Console]::Error.WriteLine('{{ErrorB64Marker}}')
    [Console]::Error.WriteLine([System.Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($message)))
    exit 1
}
finally {
    if ($null -ne $session) {
        Remove-PSSession -Session $session -ErrorAction SilentlyContinue
    }
}
""";
    }

    /// <summary>从包装进程输出中提取目标机返回的 JSON。</summary>
    /// <param name="standardOutput">标准输出。</param>
    /// <param name="json">解析出的 JSON 文本。</param>
    /// <returns>是否提取成功。</returns>
    public static bool TryExtractPayload(string standardOutput, out string? json)
    {
        json = null;
        if (string.IsNullOrEmpty(standardOutput))
        {
            return false;
        }

        var lines = standardOutput
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n');
        var begin = Array.IndexOf(lines, PayloadBeginMarker);
        if (begin < 0)
        {
            return false;
        }

        var end = Array.IndexOf(lines, PayloadEndMarker, begin + 1);
        if (end < 0 || end == begin + 1)
        {
            return false;
        }

        var payload = string.Concat(lines[(begin + 1)..end]).Trim();
        try
        {
            json = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>从包装进程 stderr 提取 Base64 错误消息；无标记或解码失败返回 false。</summary>
    /// <param name="standardError">标准错误输出。</param>
    /// <param name="message">解码后的错误消息。</param>
    /// <returns>是否提取成功。</returns>
    public static bool TryExtractError(string standardError, out string? message)
    {
        message = null;
        if (string.IsNullOrEmpty(standardError))
        {
            return false;
        }

        var lines = standardError
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n');
        var index = Array.FindLastIndex(lines, line => string.Equals(line.Trim(), ErrorB64Marker, StringComparison.Ordinal));
        if (index < 0 || index + 1 >= lines.Length)
        {
            return false;
        }

        var payload = lines[index + 1].Trim();
        if (payload.Length == 0)
        {
            return false;
        }

        try
        {
            message = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string EscapeSingleQuoted(string value)
        => value.Replace("'", "''", StringComparison.Ordinal);
}
