using System.Globalization;
using System.Text;

namespace DesktopOps.Core.Unattend;

/// <summary>IPv4、子网掩码、MAC 与 DNS 列表的严格解析。</summary>
public static class NetworkAddressing
{
    /// <summary>解析严格的点分十进制 IPv4 地址。</summary>
    /// <param name="text">输入文本。</param>
    /// <param name="value">解析结果（网络字节序按主机序保存）。</param>
    /// <returns>是否解析成功。</returns>
    public static bool TryParseIPv4(string? text, out uint value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Trim().Split('.');
        if (parts.Length != 4)
        {
            return false;
        }

        var result = 0u;
        foreach (var part in parts)
        {
            if (part.Length is 0 or > 3)
            {
                return false;
            }

            if (part.Length > 1 && part[0] == '0')
            {
                return false;
            }

            if (!byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var octet))
            {
                return false;
            }

            result = (result << 8) | octet;
        }

        value = result;
        return true;
    }

    /// <summary>格式化 IPv4 地址。</summary>
    /// <param name="value">地址值。</param>
    /// <returns>点分十进制文本。</returns>
    public static string FormatIPv4(uint value)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{(value >> 24) & 0xFF}.{(value >> 16) & 0xFF}.{(value >> 8) & 0xFF}.{value & 0xFF}");

    /// <summary>解析子网掩码：点分或 1–32 的前缀长度。</summary>
    /// <param name="text">输入文本。</param>
    /// <param name="prefixLength">前缀长度。</param>
    /// <returns>是否解析成功。</returns>
    public static bool TryParseMask(string? text, out int prefixLength)
    {
        prefixLength = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.StartsWith('/'))
        {
            trimmed = trimmed[1..];
        }

        if (trimmed.Length <= 2 && int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var plain))
        {
            if (plain is >= 1 and <= 32)
            {
                prefixLength = plain;
                return true;
            }

            return false;
        }

        if (!TryParseIPv4(trimmed, out var mask))
        {
            return false;
        }

        var prefix = 0;
        var seenZero = false;
        for (var bit = 31; bit >= 0; bit--)
        {
            var set = (mask & (1u << bit)) != 0;
            if (set)
            {
                if (seenZero)
                {
                    return false;
                }

                prefix++;
            }
            else
            {
                seenZero = true;
            }
        }

        if (prefix is < 1 or > 32)
        {
            return false;
        }

        prefixLength = prefix;
        return true;
    }

    /// <summary>把前缀长度转成点分掩码。</summary>
    /// <param name="prefixLength">前缀长度。</param>
    /// <returns>点分掩码。</returns>
    public static string PrefixToMask(int prefixLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(prefixLength, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(prefixLength, 32);
        var mask = prefixLength == 32 ? uint.MaxValue : ~(uint.MaxValue >> prefixLength);
        return FormatIPv4(mask);
    }

    /// <summary>判断两个地址是否在同一网段。</summary>
    /// <param name="address">地址。</param>
    /// <param name="other">另一个地址。</param>
    /// <param name="prefixLength">前缀长度。</param>
    /// <returns>是否同网段。</returns>
    public static bool IsSameSubnet(uint address, uint other, int prefixLength)
    {
        var mask = prefixLength == 32 ? uint.MaxValue : ~(uint.MaxValue >> prefixLength);
        return (address & mask) == (other & mask);
    }

    /// <summary>规范化 MAC 地址为 AA-BB-CC-DD-EE-FF。</summary>
    /// <param name="text">输入文本。</param>
    /// <returns>规范化结果；非法时返回 null。</returns>
    public static string? NormalizeMac(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var digits = new StringBuilder(12);
        foreach (var ch in text)
        {
            if (ch is ':' or '-' or '.' or ' ')
            {
                continue;
            }

            if (!Uri.IsHexDigit(ch))
            {
                return null;
            }

            digits.Append(char.ToUpperInvariant(ch));
        }

        if (digits.Length != 12)
        {
            return null;
        }

        var builder = new StringBuilder(17);
        for (var i = 0; i < 12; i += 2)
        {
            if (i > 0)
            {
                builder.Append('-');
            }

            builder.Append(digits[i]).Append(digits[i + 1]);
        }

        return builder.ToString();
    }

    /// <summary>解析逗号分隔的 DNS 地址列表。</summary>
    /// <param name="text">输入文本。</param>
    /// <param name="servers">解析出的地址。</param>
    /// <returns>是否全部合法且至少一项。</returns>
    public static bool TryParseDnsList(string? text, out IReadOnlyList<string> servers)
    {
        var result = new List<string>();
        servers = result;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (var raw in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TryParseIPv4(raw, out _))
            {
                result.Clear();
                return false;
            }

            result.Add(raw);
        }

        return result.Count > 0;
    }
}
