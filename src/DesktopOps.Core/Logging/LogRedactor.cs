using System.Collections;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DesktopOps.Core.Logging;

/// <summary>日志管道强制脱敏：覆盖 XML 密码节点、JSON 凭据字段、URL userinfo、键值凭据与独立凭据参数。</summary>
public static partial class LogRedactor
{
    private static readonly HashSet<string> SensitivePropertyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "passwd", "pwd", "token", "secret", "apikey", "api_key", "api-key",
        "accesstoken", "access_token", "refreshtoken", "refresh_token", "authorization", "credential",
        "credentials", "cookie", "set-cookie"
    };

    /// <summary>返回脱敏后的日志记录副本。</summary>
    public static LogEntry Redact(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry with
        {
            Message = RedactText(entry.Message),
            StepId = entry.StepId is null ? null : RedactText(entry.StepId),
            Properties = entry.Properties?.ToDictionary(
                pair => pair.Key,
                pair => SensitivePropertyNames.Contains(pair.Key)
                    ? RedactedMarker(pair.Value?.ToString() ?? string.Empty)
                    : RedactValue(pair.Value)),
            Exception = entry.Exception is null ? null : RedactText(entry.Exception)
        };
    }

    /// <summary>对文本中的凭据做不可逆哈希引用替换；URL userinfo 仅保留脱敏标记。</summary>
    public static string RedactText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var redacted = XmlPasswordRegex().Replace(text, match =>
            match.Groups[1].Value + RedactedMarker(match.Groups[2].Value) + match.Groups[3].Value);
        redacted = JsonSecretRegex().Replace(redacted, match =>
        {
            var value = match.Groups[2].Value;
            var marker = RedactedMarker(value.Length >= 2 && value[0] == '"' ? UnescapeJsonString(value) : value);
            return match.Groups[1].Value + (value.StartsWith('"') ? "\"" + marker + "\"" : marker);
        });
        redacted = SecretAssignmentRegex().Replace(redacted, match =>
            match.Groups[1].Value + match.Groups[2].Value + RedactedMarker(Unquote(match.Groups[3].Value)));
        redacted = BareCredentialArgumentRegex().Replace(redacted, match =>
            match.Groups[1].Value + " " + RedactedMarker(match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value));
        redacted = UrlCredentialRegex().Replace(redacted, match =>
            RedactedMarker(match.Value[..^1]) + "@");
        return redacted;
    }

    /// <summary>先完整脱敏再按最大字符数截断，避免凭据在截断边界被切半后漏检。</summary>
    public static string? RedactAndTruncate(string? text, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxLength);
        if (text is null)
        {
            return null;
        }

        var redacted = RedactText(text);
        return redacted.Length <= maxLength ? redacted : redacted[..maxLength];
    }

    private static object? RedactValue(object? value)
        => value switch
        {
            null => null,
            string text => RedactText(text),
            JsonElement element => RedactJsonElement(element),
            JsonDocument document => RedactJsonElement(document.RootElement),
            IReadOnlyDictionary<string, object?> readOnlyDictionary => RedactDictionary(readOnlyDictionary),
            IDictionary<string, object?> dictionary => RedactDictionary(dictionary),
            IDictionary legacyDictionary => RedactLegacyDictionary(legacyDictionary),
            IEnumerable enumerable => enumerable.Cast<object?>().Select(RedactValue).ToArray(),
            _ => value
        };

    private static Dictionary<string, object?> RedactDictionary(IEnumerable<KeyValuePair<string, object?>> pairs)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var pair in pairs)
        {
            result[pair.Key] = SensitivePropertyNames.Contains(pair.Key)
                ? RedactedMarker(pair.Value?.ToString() ?? string.Empty)
                : RedactValue(pair.Value);
        }

        return result;
    }

    private static Dictionary<string, object?> RedactLegacyDictionary(IDictionary dictionary)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in dictionary)
        {
            var key = entry.Key?.ToString() ?? string.Empty;
            result[key] = SensitivePropertyNames.Contains(key)
                ? RedactedMarker(entry.Value?.ToString() ?? string.Empty)
                : RedactValue(entry.Value);
        }

        return result;
    }

    private static object? RedactJsonElement(JsonElement element)
        => element.ValueKind switch
        {
            JsonValueKind.Object => RedactJsonObject(element),
            JsonValueKind.Array => element.EnumerateArray().Select(RedactJsonElement).ToArray(),
            JsonValueKind.String => RedactText(element.GetString()),
            _ => element.Clone()
        };

    private static Dictionary<string, object?> RedactJsonObject(JsonElement element)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            result[property.Name] = SensitivePropertyNames.Contains(property.Name)
                ? RedactedMarker(property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString() ?? string.Empty
                    : property.Value.GetRawText())
                : RedactJsonElement(property.Value);
        }

        return result;
    }

    private static string Unquote(string value)
        => value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\''))
            ? value[1..^1]
            : value;

    private static string UnescapeJsonString(string quoted)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<string>(quoted) ?? string.Empty;
        }
        catch (System.Text.Json.JsonException)
        {
            return quoted.Trim('"');
        }
    }

    private static string RedactedMarker(string secret)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        return "<redacted:sha256:" + Convert.ToHexString(hash).AsSpan(0, 12).ToString().ToLowerInvariant() + ">";
    }

    [GeneratedRegex(@"(<(?:[A-Za-z0-9_.-]+:)?Password\b[^>]*>)(.*?)(</(?:[A-Za-z0-9_.-]+:)?Password\s*>)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex XmlPasswordRegex();

    [GeneratedRegex(@"(""(?:password|passwd|pwd|token|secret|api[_-]?key|access[_-]?token|refresh[_-]?token|authorization)""\s*:\s*)(""(?:\\.|[^""\\])*""|[^,\s}\]]+)", RegexOptions.IgnoreCase)]
    private static partial Regex JsonSecretRegex();

    [GeneratedRegex(@"\b(password|passwd|pwd|token|secret|api[_-]?key|access[_-]?token|refresh[_-]?token|authorization)(\s*[=:]\s*)(""(?:\\.|[^""\\])*""|'[^']*'|[^\s;,]+)", RegexOptions.IgnoreCase)]
    private static partial Regex SecretAssignmentRegex();

    [GeneratedRegex(@"(?<!\S)(--?(?:password|passwd|pwd|token|secret|api-key|apikey))\s+(?:""([^""]*)""|([^\s]+))", RegexOptions.IgnoreCase)]
    private static partial Regex BareCredentialArgumentRegex();

    [GeneratedRegex(@"(?<=://)[^/\s:@]+:[^/\s@]+@", RegexOptions.Compiled)]
    private static partial Regex UrlCredentialRegex();
}
