using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DesktopOps.Infrastructure.Software;

/// <summary>官方入口动态解析（download.type: api）URL / 请求头模板展开工具：支持 {timestamp}、{timestamp_ms}、{nonce}、{md5(...)}。</summary>
public static class SoftwareApiDownloadTemplate
{
    private const int MaxDepth = 8;
    private const int MaxTemplateLength = 4096;
    private const string SampleNonce = "0011223344556677";

    /// <summary>生成 16 位小写十六进制随机 nonce。</summary>
    public static string CreateNonce() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    /// <summary>用固定样例值展开模板（供清单校验复用）。</summary>
    public static string Validate(string template)
        => Expand(template, DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), SampleNonce);

    /// <summary>展开模板：{timestamp}=Unix 秒；{timestamp_ms}=Unix 毫秒；{nonce}=原样；{md5(inner)}=对递归展开后的 inner 求 UTF-8 小写十六进制 MD5。</summary>
    public static string Expand(string template, DateTimeOffset now, string nonce)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(nonce);
        if (template.Length > MaxTemplateLength)
        {
            throw new FormatException("API 下载 URL 模板过长。");
        }

        return ExpandCore(
            template,
            now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
            nonce,
            0);
    }

    private static string ExpandCore(string template, string timestamp, string timestampMs, string nonce, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new FormatException("API 下载 URL 模板嵌套过深。");
        }

        var builder = new StringBuilder(template.Length);
        var index = 0;
        while (index < template.Length)
        {
            var current = template[index];
            if (current == '}')
            {
                throw new FormatException("API 下载 URL 模板包含未配对的 '}'。");
            }

            if (current != '{')
            {
                builder.Append(current);
                index++;
                continue;
            }

            if (StartsWith(template, index, "{timestamp}"))
            {
                builder.Append(timestamp);
                index += "{timestamp}".Length;
                continue;
            }

            if (StartsWith(template, index, "{timestamp_ms}"))
            {
                builder.Append(timestampMs);
                index += "{timestamp_ms}".Length;
                continue;
            }

            if (StartsWith(template, index, "{nonce}"))
            {
                builder.Append(nonce);
                index += "{nonce}".Length;
                continue;
            }

            if (StartsWith(template, index, "{md5("))
            {
                var innerStart = index + "{md5(".Length;
                var position = innerStart;
                var braceDepth = 0;
                var parenDepth = 1;
                while (position < template.Length && parenDepth > 0)
                {
                    var character = template[position];
                    if (character == '{')
                    {
                        braceDepth++;
                    }
                    else if (character == '}')
                    {
                        if (braceDepth == 0)
                        {
                            break;
                        }

                        braceDepth--;
                    }
                    else if (braceDepth == 0 && character == '(')
                    {
                        parenDepth++;
                    }
                    else if (braceDepth == 0 && character == ')')
                    {
                        parenDepth--;
                        if (parenDepth == 0)
                        {
                            break;
                        }
                    }

                    position++;
                }

                if (parenDepth != 0
                    || position >= template.Length
                    || template[position] != ')'
                    || position + 1 >= template.Length
                    || template[position + 1] != '}')
                {
                    throw new FormatException("API 下载 URL 模板的 {md5(...)} 未闭合。");
                }

                var innerTemplate = template[innerStart..position];
                var expandedInner = ExpandCore(innerTemplate, timestamp, timestampMs, nonce, depth + 1);
#pragma warning disable CA5351 // 官方下载接口的签名算法即 MD5（协议要求，非加密用途）
                var hash = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(expandedInner)));
#pragma warning restore CA5351
                builder.Append(hash);
                index = position + 2;
                continue;
            }

            var preview = template[index..Math.Min(template.Length, index + 24)];
            throw new FormatException($"API 下载 URL 模板包含不支持的占位符或不支持的写法：{preview}");
        }

        return builder.ToString();
    }

    private static bool StartsWith(string text, int index, string value)
        => index + value.Length <= text.Length
            && string.CompareOrdinal(text, index, value, 0, value.Length) == 0;
}
