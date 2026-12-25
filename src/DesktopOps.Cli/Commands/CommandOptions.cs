namespace DesktopOps.Cli.Commands;

/// <summary>极简 --key value 参数解析（新命令组共用；与 remote 的解析规则保持一致）。</summary>
internal sealed class CommandOptions
{
    private readonly Dictionary<string, string> _values;

    private CommandOptions(Dictionary<string, string> values) => _values = values;

    /// <summary>解析参数。</summary>
    /// <param name="args">--key value 序列。</param>
    /// <returns>选项集合。</returns>
    public static CommandOptions Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (!argument.StartsWith("--", StringComparison.Ordinal) || argument.Length <= 2)
            {
                throw new UsageException("未知参数：" + argument);
            }

            var key = argument[2..];
            if (index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                map[key] = args[++index];
            }
            else
            {
                map[key] = "true";
            }
        }

        return new CommandOptions(map);
    }

    /// <summary>是否存在指定选项。</summary>
    /// <param name="key">选项名。</param>
    /// <returns>是否存在。</returns>
    public bool Has(string key) => _values.ContainsKey(key);

    /// <summary>读取选项值。</summary>
    /// <param name="key">选项名。</param>
    /// <returns>值；不存在时为 null。</returns>
    public string? Get(string key) => _values.TryGetValue(key, out var value) ? value : null;

    /// <summary>返回全部选项的只读快照。</summary>
    /// <returns>选项字典副本。</returns>
    public IReadOnlyDictionary<string, string> Snapshot()
        => new Dictionary<string, string>(_values, StringComparer.OrdinalIgnoreCase);

    /// <summary>读取必填选项。</summary>
    /// <param name="key">选项名。</param>
    /// <returns>非空值。</returns>
    public string Require(string key)
    {
        var value = Get(key);
        return !string.IsNullOrWhiteSpace(value) && value != "true"
            ? value
            : throw new UsageException("缺少必填参数 --" + key + "。");
    }

    /// <summary>读取整数选项。</summary>
    /// <param name="key">选项名。</param>
    /// <param name="fallback">缺省值。</param>
    /// <returns>整数。</returns>
    public int GetInt(string key, int fallback)
    {
        var value = Get(key);
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw new UsageException("--" + key + " 必须是整数。");
    }
}
