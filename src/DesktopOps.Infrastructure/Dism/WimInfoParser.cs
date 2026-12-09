using System.Globalization;
using System.Text.RegularExpressions;

namespace DesktopOps.Infrastructure.Dism;

/// <summary>解析 <c>DISM /English /Get-WimInfo</c> 的文本输出。</summary>
public static class WimInfoParser
{
    private static readonly Regex IndexPattern = new(
        @"^\s*Index\s*:\s*(?<index>\d+)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex PairPattern = new(
        @"^\s*(?<key>[^:]+?)\s*:\s*(?<value>.*?)\s*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>解析镜像信息列表。</summary>
    /// <param name="output">DISM 标准输出。</param>
    /// <returns>镜像信息列表。</returns>
    /// <exception cref="FormatException">输出中没有可识别的镜像索引时抛出。</exception>
    public static IReadOnlyList<WimImageInfo> Parse(string output)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(output);

        var images = new List<WimImageInfo>();
        ImageBuilder? current = null;
        var inLanguages = false;

        foreach (var rawLine in output.Split(["\r\n", "\n"], StringSplitOptions.None))
        {
            var line = rawLine.TrimEnd();
            if (string.IsNullOrWhiteSpace(line))
            {
                inLanguages = false;
                continue;
            }

            var indexMatch = IndexPattern.Match(line);
            if (indexMatch.Success)
            {
                if (current is not null)
                {
                    images.Add(current.Build());
                }

                var index = int.Parse(indexMatch.Groups["index"].Value, CultureInfo.InvariantCulture);
                current = new ImageBuilder(index);
                inLanguages = false;
                continue;
            }

            if (current is null)
            {
                continue;
            }

            var pairMatch = PairPattern.Match(line);
            if (!pairMatch.Success)
            {
                if (inLanguages)
                {
                    current.AddLanguage(line.Trim());
                }

                continue;
            }

            var key = pairMatch.Groups["key"].Value.Trim();
            var value = pairMatch.Groups["value"].Value.Trim();

            if (key.Equals("Languages", StringComparison.OrdinalIgnoreCase))
            {
                inLanguages = true;
                if (value.Length > 0)
                {
                    current.AddLanguage(value);
                }

                continue;
            }

            inLanguages = false;
            current.Apply(key, value);
        }

        if (current is not null)
        {
            images.Add(current.Build());
        }

        if (images.Count == 0)
        {
            throw new FormatException("DISM 输出中未找到镜像索引（Index）。");
        }

        return images;
    }

    private sealed class ImageBuilder(int index)
    {
        private readonly List<string> _languages = [];

        public string Name { get; private set; } = string.Empty;

        public string? Description { get; private set; }

        public long? SizeBytes { get; private set; }

        public string? Architecture { get; private set; }

        public string? Version { get; private set; }

        public string? Edition { get; private set; }

        public bool? IsBootable { get; private set; }

        public void Apply(string key, string value)
        {
            if (key.Equals("Name", StringComparison.OrdinalIgnoreCase))
            {
                Name = value;
            }
            else if (key.Equals("Description", StringComparison.OrdinalIgnoreCase))
            {
                Description = value;
            }
            else if (key.Equals("Size", StringComparison.OrdinalIgnoreCase))
            {
                SizeBytes = ParseSize(value);
            }
            else if (key.Equals("Architecture", StringComparison.OrdinalIgnoreCase))
            {
                Architecture = value;
            }
            else if (key.Equals("Version", StringComparison.OrdinalIgnoreCase))
            {
                Version = value;
            }
            else if (key.Equals("Edition", StringComparison.OrdinalIgnoreCase))
            {
                Edition = value;
            }
            else if (key.Equals("WIM Bootable", StringComparison.OrdinalIgnoreCase))
            {
                IsBootable = value.Equals("Yes", StringComparison.OrdinalIgnoreCase)
                    ? true
                    : value.Equals("No", StringComparison.OrdinalIgnoreCase)
                        ? false
                        : null;
            }
        }

        public void AddLanguage(string language)
        {
            if (!string.IsNullOrWhiteSpace(language))
            {
                _languages.Add(language);
            }
        }

        public WimImageInfo Build()
            => new(
                index,
                Name,
                Description,
                SizeBytes,
                Architecture,
                Version,
                Edition,
                IsBootable,
                _languages.ToArray());

        private static long? ParseSize(string value)
        {
            var token = value.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (token is null)
            {
                return null;
            }

            var normalized = token.Replace(",", string.Empty, StringComparison.Ordinal);
            return long.TryParse(normalized, NumberStyles.None, CultureInfo.InvariantCulture, out var size)
                ? size
                : null;
        }
    }
}
