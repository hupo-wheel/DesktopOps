using System.Globalization;
using System.Text;
using DesktopOps.Infrastructure.Manifests.P4B;

namespace DesktopOps.Infrastructure.Configuration.P4B;

/// <summary>由安全基线清单生成 secedit INF 模板（供人工审阅与 B11 应用）。</summary>
public static class SeceditTemplate
{
    /// <summary>生成模板文本（ASCII、CRLF，Unicode 节由目标机写入时转码）。</summary>
    /// <param name="manifest">安全基线清单。</param>
    /// <returns>INF 文本。</returns>
    public static string Build(SecurityBaselineManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var access = manifest.SystemAccess
            ?? throw new ArgumentException("systemAccess 不能为空。", nameof(manifest));

        var builder = new StringBuilder();
        builder.AppendLine("[Unicode]");
        builder.AppendLine("Unicode=yes");
        builder.AppendLine("[Version]");
        builder.AppendLine("signature=\"$CHICAGO$\"");
        builder.AppendLine("Revision=1");
        builder.AppendLine("[System Access]");
        if (access.MinimumPasswordLength is { } length)
        {
            Append(builder, "MinimumPasswordLength", length.ToString(CultureInfo.InvariantCulture));
        }

        if (access.PasswordComplexity is { } complexity)
        {
            Append(builder, "PasswordComplexity", complexity ? "1" : "0");
        }

        if (access.MaximumPasswordAge is { } maxAge)
        {
            Append(builder, "MaximumPasswordAge", maxAge.ToString(CultureInfo.InvariantCulture));
        }

        if (access.LockoutBadCount is { } badCount)
        {
            Append(builder, "LockoutBadCount", badCount.ToString(CultureInfo.InvariantCulture));
        }

        if (access.LockoutDuration is { } duration)
        {
            Append(builder, "LockoutDuration", duration.ToString(CultureInfo.InvariantCulture));
        }

        if (access.ResetLockoutCount is { } reset)
        {
            Append(builder, "ResetLockoutCount", reset.ToString(CultureInfo.InvariantCulture));
        }

        if (manifest.Audit is { } audit)
        {
            builder.AppendLine("[Event Audit]");
            if (audit.Logon is { } logon)
            {
                Append(builder, "AuditLogonEvents", AuditCode(logon));
            }

            if (audit.AccountLogon is { } accountLogon)
            {
                Append(builder, "AuditAccountLogon", AuditCode(accountLogon));
            }
        }

        if (manifest.RegistryValues.Count > 0)
        {
            builder.AppendLine("[Registry Values]");
            foreach (var item in manifest.RegistryValues)
            {
                var path = item.Path
                    ?? throw new ArgumentException("registryValues.path 不能为空。", nameof(manifest));
                var type = item.Type
                    ?? throw new ArgumentException("registryValues.type 不能为空。", nameof(manifest));
                var value = item.Value
                    ?? throw new ArgumentException("registryValues.value 不能为空。", nameof(manifest));
                var formatted = type is 1 or 2
                    ? type.ToString(CultureInfo.InvariantCulture) + ",\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
                    : type.ToString(CultureInfo.InvariantCulture) + "," + value;
                builder.AppendLine(path + "=" + formatted);
            }
        }

        if (manifest.PrivilegeRights.Count > 0)
        {
            builder.AppendLine("[Privilege Rights]");
            foreach (var item in manifest.PrivilegeRights)
            {
                var name = item.Name
                    ?? throw new ArgumentException("privilegeRights.name 不能为空。", nameof(manifest));
                builder.AppendLine(name + "=" + string.Join(",", item.Members));
            }
        }

        return builder.ToString();
    }

    /// <summary>生成回读校验项（键与期望值）。</summary>
    /// <param name="manifest">安全基线清单。</param>
    /// <returns>校验项。</returns>
    public static IReadOnlyList<(string Label, string Key, string Expected)> BuildChecks(
        SecurityBaselineManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var checks = new List<(string Label, string Key, string Expected)>();
        var access = manifest.SystemAccess;
        if (access is not null)
        {
            if (access.MinimumPasswordLength is { } length)
            {
                checks.Add(("minimumPasswordLength", "MinimumPasswordLength", length.ToString(CultureInfo.InvariantCulture)));
            }

            if (access.PasswordComplexity is { } complexity)
            {
                checks.Add(("passwordComplexity", "PasswordComplexity", complexity ? "1" : "0"));
            }

            if (access.MaximumPasswordAge is { } maxAge)
            {
                checks.Add(("maximumPasswordAge", "MaximumPasswordAge", maxAge.ToString(CultureInfo.InvariantCulture)));
            }

            if (access.LockoutBadCount is { } badCount)
            {
                checks.Add(("lockoutBadCount", "LockoutBadCount", badCount.ToString(CultureInfo.InvariantCulture)));
            }

            if (access.LockoutDuration is { } duration)
            {
                checks.Add(("lockoutDuration", "LockoutDuration", duration.ToString(CultureInfo.InvariantCulture)));
            }

            if (access.ResetLockoutCount is { } reset)
            {
                checks.Add(("resetLockoutCount", "ResetLockoutCount", reset.ToString(CultureInfo.InvariantCulture)));
            }
        }

        if (manifest.Audit is { } audit)
        {
            if (audit.Logon is { } logon)
            {
                checks.Add(("auditLogon", "AuditLogonEvents", AuditCode(logon)));
            }

            if (audit.AccountLogon is { } accountLogon)
            {
                checks.Add(("auditAccountLogon", "AuditAccountLogon", AuditCode(accountLogon)));
            }
        }

        return checks;
    }

    /// <summary>secedit 应用区域（[Event Audit] 段由 SECURITYPOLICY 覆盖）。</summary>
    public static IReadOnlyList<string> Areas { get; } =
        ["SECURITYPOLICY", "REGKEYS", "USER_RIGHTS", "SERVICES"];

    private static void Append(StringBuilder builder, string key, string value)
        => builder.AppendLine(key + "=" + value);

    private static string AuditCode(string value)
        => value.ToLowerInvariant() switch
        {
            "none" => "0",
            "success" => "1",
            "failure" => "2",
            "success-failure" => "3",
            _ => throw new ArgumentException("未知审核值：" + value)
        };
}
