using System.Text.RegularExpressions;

namespace DesktopOps.Infrastructure.Pe.Bcd;

/// <summary>bcdedit 输出的 locale 无关解析：BCD 元素名为英文 token，本地化只影响标题与提示语。</summary>
public static partial class BcdOutputParser
{
    [GeneratedRegex(@"\{[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}")]
    private static partial Regex GuidPattern();

    [GeneratedRegex(@"\{[0-9A-Za-z\-]+\}")]
    private static partial Regex BraceTokenPattern();

    [GeneratedRegex(@"^\s*identifier\s+(?<value>\{[0-9a-fA-F\-]{36}\})", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex EnglishIdentifierLinePattern();

    [GeneratedRegex(@"^\s*标识符\s+(?<value>\{[0-9a-fA-F\-]{36}\})", RegexOptions.Multiline)]
    private static partial Regex ChineseIdentifierLinePattern();

    /// <summary>提取文本中第一个完整 GUID（复制条目输出、枚举标题均可）。</summary>
    /// <param name="text">bcdedit 输出。</param>
    /// <returns>第一个 GUID；不存在时为 null。</returns>
    public static string? TryExtractFirstGuid(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var match = GuidPattern().Match(text);
        return match.Success ? match.Value : null;
    }

    /// <summary>判断 enum 输出是否代表对象存在（对象存在时输出必含花括号标识符行）。</summary>
    /// <param name="enumOutput">bcdedit /enum 合并输出。</param>
    /// <returns>对象是否存在。</returns>
    public static bool IndicatesObjectPresent(string? enumOutput)
        => !string.IsNullOrEmpty(enumOutput) && BraceTokenPattern().IsMatch(enumOutput);

    /// <summary>解析 enum 输出中的元素行（形如 "device                  ramdisk=[C:]\..."）。</summary>
    /// <param name="enumOutput">bcdedit /enum 合并输出。</param>
    /// <returns>元素名→值；无元素时为空字典。</returns>
    public static IReadOnlyDictionary<string, string> ParseElements(string? enumOutput)
    {
        var elements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(enumOutput))
        {
            return elements;
        }

        foreach (var rawLine in enumOutput.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.TrimStart();
            var separator = trimmed.IndexOfAny([' ', '\t']);
            if (separator <= 0)
            {
                continue;
            }

            var name = trimmed[..separator];
            if (!IsElementName(name))
            {
                continue;
            }

            var value = trimmed[separator..].Trim();
            if (value.Length > 0)
            {
                elements[name] = value;
            }
        }

        return elements;
    }

    /// <summary>读取元素值。</summary>
    /// <param name="enumOutput">enum 输出。</param>
    /// <param name="element">元素名。</param>
    /// <returns>元素值；不存在时为 null。</returns>
    public static string? GetElementValue(string? enumOutput, string element)
        => ParseElements(enumOutput).TryGetValue(element, out var value) ? value : null;

    /// <summary>在所有对象枚举输出中按 description 值反查条目 GUID。</summary>
    /// <param name="enumAllOutput">bcdedit /enum all 合并输出。</param>
    /// <param name="description">目标 description 值（DesktopOps 自控的 ASCII 字符串）。</param>
    /// <returns>匹配条目的 GUID；不存在时为 null。</returns>
    public static string? TryExtractGuidByDescription(string? enumAllOutput, string description)
    {
        if (string.IsNullOrEmpty(enumAllOutput) || string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        string? currentGuid = null;
        foreach (var rawLine in enumAllOutput.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var identifierMatch = ChineseIdentifierLinePattern().Match(line);
            if (!identifierMatch.Success)
            {
                identifierMatch = EnglishIdentifierLinePattern().Match(line);
            }

            if (identifierMatch.Success)
            {
                currentGuid = identifierMatch.Groups["value"].Value;
                continue;
            }

            if (currentGuid is null)
            {
                continue;
            }

            var elements = ParseElements(line);
            if (elements.TryGetValue("description", out var value)
                && string.Equals(value, description, StringComparison.Ordinal))
            {
                return currentGuid;
            }
        }

        return null;
    }

    /// <summary>判断 {current} 的 loader path 是否 EFI 引导。</summary>
    /// <param name="currentLoaderPath">{current} 的 path 元素值。</param>
    /// <returns>是否 EFI。</returns>
    public static bool IsEfiLoaderPath(string? currentLoaderPath)
        => currentLoaderPath?.EndsWith(".efi", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsElementName(string name)
    {
        if (name.Length == 0 || !char.IsAsciiLetterLower(name[0]))
        {
            return false;
        }

        foreach (var character in name)
        {
            if (!char.IsAsciiLetterLower(character) && !char.IsAsciiDigit(character))
            {
                return false;
            }
        }

        return true;
    }
}
