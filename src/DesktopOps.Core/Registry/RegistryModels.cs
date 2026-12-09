namespace DesktopOps.Core.Registry;

/// <summary>支持的注册表值类型。</summary>
public static class RegistryValueTypes
{
    /// <summary>字符串。</summary>
    public const string RegSz = "REG_SZ";

    /// <summary>可展开字符串。</summary>
    public const string RegExpandSz = "REG_EXPAND_SZ";

    /// <summary>32 位整数。</summary>
    public const string Dword = "REG_DWORD";

    /// <summary>64 位整数。</summary>
    public const string Qword = "REG_QWORD";

    /// <summary>全部受支持的类型。</summary>
    public static IReadOnlyList<string> All { get; } = [RegSz, RegExpandSz, Dword, Qword];
}

/// <summary>支持的配置单元。</summary>
public static class RegistryHives
{
    /// <summary>SOFTWARE。</summary>
    public const string Software = "SOFTWARE";

    /// <summary>SYSTEM。</summary>
    public const string System = "SYSTEM";

    /// <summary>DEFAULT。</summary>
    public const string Default = "DEFAULT";

    /// <summary>SECURITY。</summary>
    public const string Security = "SECURITY";

    /// <summary>SAM。</summary>
    public const string Sam = "SAM";

    /// <summary>全部受支持的配置单元。</summary>
    public static IReadOnlyList<string> All { get; } = [Software, System, Default, Security, Sam];
}

/// <summary>清单中的一条离线注册表写入项。</summary>
/// <param name="Id">唯一标识。</param>
/// <param name="Enabled">是否启用。</param>
/// <param name="Description">说明。</param>
/// <param name="Risk">风险等级文本。</param>
/// <param name="Hive">配置单元。</param>
/// <param name="KeyPath">键路径（不含根）。</param>
/// <param name="ValueName">值名称。</param>
/// <param name="ValueType">值类型。</param>
/// <param name="ValueData">值数据。</param>
public sealed record RegistryValueSpec(
    string Id,
    bool Enabled,
    string Description,
    string Risk,
    string Hive,
    string KeyPath,
    string ValueName,
    string ValueType,
    string ValueData)
{
    /// <summary>校验字段完整性。</summary>
    /// <param name="error">错误说明。</param>
    /// <returns>是否合法。</returns>
    public bool IsValid(out string? error)
    {
        if (string.IsNullOrWhiteSpace(Id))
        {
            error = "id is required";
            return false;
        }

        var hive = Hive?.ToUpperInvariant();
        if (hive is null || !RegistryHives.All.Contains(hive, StringComparer.Ordinal))
        {
            error = "unsupported hive";
            return false;
        }

        if (string.IsNullOrWhiteSpace(KeyPath)
            || KeyPath.TrimStart().StartsWith('\\')
            || KeyPath.Contains("..", StringComparison.Ordinal))
        {
            error = "invalid key path";
            return false;
        }

        if (string.IsNullOrWhiteSpace(ValueName))
        {
            error = "value name is required";
            return false;
        }

        if (!RegistryValueTypes.All.Contains(ValueType, StringComparer.OrdinalIgnoreCase))
        {
            error = "unsupported value type";
            return false;
        }

        if (string.Equals(ValueType, RegistryValueTypes.Dword, StringComparison.OrdinalIgnoreCase)
            && !uint.TryParse(ValueData, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            error = "REG_DWORD data must be a UInt32";
            return false;
        }

        if (string.Equals(ValueType, RegistryValueTypes.Qword, StringComparison.OrdinalIgnoreCase)
            && !ulong.TryParse(ValueData, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            error = "REG_QWORD data must be a UInt64";
            return false;
        }

        error = null;
        return true;
    }
}
