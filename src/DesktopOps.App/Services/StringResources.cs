using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;

namespace DesktopOps.App.Services;

/// <summary>从应用资源字典按资源键取文案。</summary>
public sealed partial class StringResources
{
    /// <summary>获取文案；缺失时返回资源键本身。</summary>
    /// <param name="key">资源键。</param>
    /// <returns>文案。</returns>
#pragma warning disable CA1822 // 作为可注入服务保留实例形态，调用方统一持有实例
    public string Get(string key)
#pragma warning restore CA1822
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return Application.Current?.Resources.TryGetValue(key, out var value) == true && value is string text
            ? text
            : key;
    }

    /// <summary>获取文案并按出现顺序替换 {Name} 命名占位符。</summary>
    /// <param name="key">资源键。</param>
    /// <param name="args">按占位符首次出现顺序对应的参数。</param>
    /// <returns>替换后的文案；参数不足的占位符原样保留。</returns>
    public string Format(string key, params object?[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var template = Get(key);
        var indices = new Dictionary<string, int>(StringComparer.Ordinal);
        var nextIndex = 0;
        return PlaceholderRegex().Replace(template, match =>
        {
            var name = match.Groups[1].Value;
            if (!indices.TryGetValue(name, out var index))
            {
                index = nextIndex++;
                indices[name] = index;
            }

            return index < args.Length
                ? Convert.ToString(args[index], CultureInfo.CurrentCulture) ?? string.Empty
                : match.Value;
        });
    }

    [GeneratedRegex(@"\{([A-Za-z0-9_]+)\}")]
    private static partial Regex PlaceholderRegex();
}
