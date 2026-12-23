using System.Net;
using System.Text.RegularExpressions;

namespace DesktopOps.Infrastructure.Images;

/// <summary>ISO 挂载脚本错误输出解析：去除 PowerShell CLIXML 噪声并识别不可用镜像。</summary>
public static partial class IsoMountFailureText
{
    /// <summary>挂载脚本错误输出行前缀（后接错误消息）。</summary>
    public const string ErrorMarkerPrefix = "DESKTOPOPS_ISO_ERROR=";

    /// <summary>镜像不可用（下载不完整或文件损坏）时的用户提示。</summary>
    public const string UnusableImageMessage =
        "您选择了一个不可用的镜像（可能是没下全或者损坏），请重新选择一个可用的镜像或者重新下载。";

    /// <summary>从标准输出中提取错误标记文本；没有标记时返回 null。</summary>
    /// <param name="standardOutput">脚本标准输出。</param>
    /// <returns>错误消息或 null。</returns>
    public static string? ExtractErrorMarker(string? standardOutput)
    {
        if (string.IsNullOrEmpty(standardOutput))
        {
            return null;
        }

        foreach (var rawLine in standardOutput.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith(ErrorMarkerPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var message = line[ErrorMarkerPrefix.Length..].Trim();
            if (message.Length > 0)
            {
                return message;
            }
        }

        return null;
    }

    /// <summary>把错误输出规整为可读文本：CLIXML 中提取 Error 记录，其余原样返回。</summary>
    /// <param name="standardError">脚本标准错误。</param>
    /// <returns>规整后的错误文本；无内容时返回空字符串。</returns>
    public static string ExtractErrorMessage(string? standardError)
    {
        if (string.IsNullOrWhiteSpace(standardError))
        {
            return string.Empty;
        }

        if (!standardError.Contains("CLIXML", StringComparison.OrdinalIgnoreCase))
        {
            return standardError.Trim();
        }

        var records = new List<string>();
        foreach (Match match in ClixmlErrorRegex().Matches(standardError))
        {
            var text = WebUtility.HtmlDecode(match.Groups[1].Value)
                .Replace("_x000D_", "\r", StringComparison.Ordinal)
                .Replace("_x000A_", "\n", StringComparison.Ordinal)
                .Replace("_x0009_", "\t", StringComparison.Ordinal)
                .Trim();
            if (text.Length > 0)
            {
                records.Add(text);
            }
        }

        if (records.Count > 0)
        {
            return string.Join(" ", records);
        }

        var stripped = ClixmlHeaderRegex().Replace(standardError, string.Empty).Trim();
        return stripped.Length > 0 ? stripped : "（PowerShell 未返回可读错误信息）";
    }

    /// <summary>错误文本是否表示镜像文件损坏或无法读取。</summary>
    /// <param name="message">错误文本。</param>
    /// <returns>是否属于不可用镜像。</returns>
    public static bool IsUnusableImage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        return message.Contains("corrupted and unreadable", StringComparison.OrdinalIgnoreCase)
            || message.Contains("损坏且无法读取", StringComparison.Ordinal)
            || message.Contains("0x80070570", StringComparison.OrdinalIgnoreCase)
            || message.Contains("ERROR_FILE_CORRUPT", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex("<S S=\"Error\">(.*?)</S>", RegexOptions.Singleline)]
    private static partial Regex ClixmlErrorRegex();

    [GeneratedRegex(@"#<\s*CLIXML\s*")]
    private static partial Regex ClixmlHeaderRegex();
}
