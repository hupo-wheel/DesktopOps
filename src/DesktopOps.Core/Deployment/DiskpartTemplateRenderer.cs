using System.Text.RegularExpressions;

namespace DesktopOps.Core.Deployment;

/// <summary>渲染 diskpart 模板：严格变量替换，拒绝未知变量、缺失取值与换行注入。</summary>
public static partial class DiskpartTemplateRenderer
{
    private static readonly Dictionary<string, Func<string, bool>> Validators = new(StringComparer.Ordinal)
    {
        ["DISK_NUMBER"] = static value => value.Length is > 0 and <= 3 && value.All(char.IsAsciiDigit),
        ["WINDOWS_PARTITION_INDEX"] = static value => value.Length is > 0 and <= 3 && value.All(char.IsAsciiDigit),
        ["WINDOWS_LETTER"] = static value => value.Length == 1 && char.IsAsciiLetterUpper(value[0]),
        ["WINDOWS_LABEL"] = static value => value.Length is > 0 and <= 11
            && value.All(character => char.IsAsciiLetterOrDigit(character) || character is ' ' or '.' or '_' or '-'),
        ["ESP_PARTITION_INDEX"] = static value => value.Length is > 0 and <= 3 && value.All(char.IsAsciiDigit),
        ["ESP_LETTER"] = static value => value.Length == 1 && char.IsAsciiLetterUpper(value[0])
    };

    /// <summary>渲染模板。</summary>
    /// <param name="templateText">模板文本（变量形如 {{NAME}}）。</param>
    /// <param name="tokens">变量取值。</param>
    /// <returns>渲染结果。</returns>
    /// <exception cref="ArgumentException">存在未知变量、缺失取值或非法取值。</exception>
    public static string Render(string templateText, IReadOnlyDictionary<string, string> tokens)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(templateText);
        ArgumentNullException.ThrowIfNull(tokens);

        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in TokenRegex().Matches(templateText))
        {
            var name = match.Groups[1].Value;
            if (!tokens.TryGetValue(name, out var value))
            {
                throw new ArgumentException("模板变量 " + name + " 未提供取值。", nameof(tokens));
            }

            ValidateValue(name, value);
            used.Add(name);
        }

        var unused = tokens.Keys.Where(key => !used.Contains(key)).ToArray();
        if (unused.Length > 0)
        {
            throw new ArgumentException(
                "存在未在模板中使用的变量：" + string.Join(", ", unused) + "。",
                nameof(tokens));
        }

        return TokenRegex().Replace(templateText, match => tokens[match.Groups[1].Value]);
    }

    private static void ValidateValue(string name, string value)
    {
        if (value.Contains('\r', StringComparison.Ordinal)
            || value.Contains('\n', StringComparison.Ordinal)
            || value.Contains('"', StringComparison.Ordinal))
        {
            throw new ArgumentException("变量 " + name + " 的取值不得包含换行或双引号。", nameof(value));
        }

        if (Validators.TryGetValue(name, out var validator) && !validator(value))
        {
            throw new ArgumentException("变量 " + name + " 的取值非法：" + value, nameof(value));
        }
    }

    [GeneratedRegex(@"\{\{([A-Z0-9_]+)\}\}")]
    private static partial Regex TokenRegex();
}
