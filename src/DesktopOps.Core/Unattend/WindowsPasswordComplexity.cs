namespace DesktopOps.Core.Unattend;

/// <summary>
/// Windows 密码复杂度规则（对应“密码必须符合复杂性要求”策略）。
/// 仅当密码非空时校验；空密码由调用方决定是否允许。
/// </summary>
public static class WindowsPasswordComplexity
{
    /// <summary>最短长度。</summary>
    public const int MinimumLength = 6;

    /// <summary>校验密码是否满足 Windows 密码复杂度。</summary>
    /// <param name="password">密码；空或 null 视为通过（表示不设置密码）。</param>
    /// <param name="accountName">账户名（检查密码不得包含账户名或其连续 3 个及以上字符）。</param>
    /// <returns>违规说明列表；空列表表示通过。</returns>
    public static IReadOnlyList<string> Validate(string? password, string? accountName)
    {
        var violations = new List<string>();
        if (string.IsNullOrEmpty(password))
        {
            return violations;
        }

        if (password.Length < MinimumLength)
        {
            violations.Add("长度至少需要 " + MinimumLength.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 个字符");
        }

        var hasUpper = false;
        var hasLower = false;
        var hasDigit = false;
        var hasSymbol = false;
        foreach (var character in password)
        {
            if (char.IsUpper(character))
            {
                hasUpper = true;
            }
            else if (char.IsLower(character))
            {
                hasLower = true;
            }
            else if (char.IsDigit(character))
            {
                hasDigit = true;
            }
            else
            {
                hasSymbol = true;
            }
        }

        var categories = (hasUpper ? 1 : 0)
            + (hasLower ? 1 : 0)
            + (hasDigit ? 1 : 0)
            + (hasSymbol ? 1 : 0);
        if (categories < 3)
        {
            violations.Add("必须包含大写字母、小写字母、数字、符号四类中的至少三类");
        }

        if (ContainsAccountNameFragment(password, accountName))
        {
            violations.Add("不能包含用户名（" + (accountName?.Trim() ?? string.Empty) + "）或用户名中连续 3 个及以上的字符");
        }

        return violations;
    }

    private static bool ContainsAccountNameFragment(string password, string? accountName)
    {
        var name = accountName?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        if (name.Length <= 2)
        {
            return password.Contains(name, StringComparison.OrdinalIgnoreCase);
        }

        // Windows 规则：密码不得包含账户名整体或其中超过两个连续字符的部分。
        for (var index = 0; index + 3 <= name.Length; index++)
        {
            if (password.Contains(name.Substring(index, 3), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
