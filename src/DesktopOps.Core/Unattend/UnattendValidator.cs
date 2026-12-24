using System.Buffers;
using DesktopOps.Core.Network;

namespace DesktopOps.Core.Unattend;

/// <summary>单条校验问题；ResourceKey 由界面层解析为文案。</summary>
/// <param name="Field">字段标识。</param>
/// <param name="ResourceKey">资源键。</param>
public sealed record UnattendValidationIssue(string Field, string ResourceKey);

/// <summary>unattend 配置的短路校验器；只返回第一条与字段相关的问题。</summary>
public static class UnattendValidator
{
    /// <summary>用户名非法。</summary>
    public const string AccountUserNameInvalidKey = "Account.UserNameInvalid";

    /// <summary>计算机名非法。</summary>
    public const string DeviceNameInvalidKey = "Device.NameInvalid";

    /// <summary>加域时必须提供确定名称。</summary>
    public const string DeviceJoinRequiresNameKey = "Device.JoinRequiresName";

    private static readonly SearchValues<char> UserNameInvalidChars = SearchValues.Create("\\/[]:;|=,+*?%<>@\"");

    private static readonly SearchValues<char> ComputerNameInvalidChars = SearchValues.Create("\\/:*?\"<>|");

    /// <summary>校验全部配置。</summary>
    /// <param name="configuration">配置。</param>
    /// <param name="presets">可用 DNS 预设。</param>
    /// <returns>问题列表。</returns>
    public static IReadOnlyList<UnattendValidationIssue> Validate(
        WizardConfiguration configuration,
        IReadOnlyList<DnsPreset>? presets)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var issues = new List<UnattendValidationIssue>();
        issues.AddRange(ValidateAccount(configuration.Account));
        issues.AddRange(ValidateDeviceName(configuration.DeviceName, configuration.DomainJoin));
        issues.AddRange(ValidateDomainJoin(configuration.DomainJoin));
        issues.AddRange(ValidateNetwork(configuration.Network, presets));
        return issues;
    }

    /// <summary>校验账户。</summary>
    /// <param name="account">账户配置。</param>
    /// <returns>问题列表。</returns>
    public static IReadOnlyList<UnattendValidationIssue> ValidateAccount(AccountConfig account)
    {
        ArgumentNullException.ThrowIfNull(account);
        var issues = new List<UnattendValidationIssue>();
        if (string.IsNullOrWhiteSpace(account.UserName))
        {
            return issues;
        }

        var name = account.UserName.Trim();
        if (name.Length > 20
            || name.AsSpan().IndexOfAny(UserNameInvalidChars) >= 0
            || string.Equals(name, "NONE", StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new UnattendValidationIssue("Account.UserName", AccountUserNameInvalidKey));
        }

        return issues;
    }

    /// <summary>校验计算机名，并检查加域与随机名称的冲突。</summary>
    /// <param name="device">设备名配置。</param>
    /// <param name="join">加域配置。</param>
    /// <returns>问题列表。</returns>
    public static IReadOnlyList<UnattendValidationIssue> ValidateDeviceName(
        DeviceNameConfig device,
        DomainJoinConfig join)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(join);
        var issues = new List<UnattendValidationIssue>();
        if (!device.UseRandomName && !string.IsNullOrWhiteSpace(device.ComputerName))
        {
            var name = device.ComputerName.Trim();
            if (name.Length > 15
                || name.AsSpan().IndexOfAny(ComputerNameInvalidChars) >= 0
                || name.StartsWith(' ') || name.EndsWith(' ')
                || name.All(ch => ch == '0' || ch == '.'))
            {
                issues.Add(new UnattendValidationIssue("Device.Name", DeviceNameInvalidKey));
            }
        }

        if (join.IsJoinEnabled && !device.IsNameConfigured)
        {
            issues.Add(new UnattendValidationIssue("Device.Name", DeviceJoinRequiresNameKey));
        }

        return issues;
    }

    /// <summary>校验加域配置。</summary>
    /// <param name="join">加域配置。</param>
    /// <returns>问题列表。</returns>
    public static IReadOnlyList<UnattendValidationIssue> ValidateDomainJoin(DomainJoinConfig join)
    {
        ArgumentNullException.ThrowIfNull(join);
        var issues = new List<UnattendValidationIssue>();
        if (!join.IsJoinEnabled)
        {
            return issues;
        }

        if (!IsValidDomain(join.Domain))
        {
            issues.Add(new UnattendValidationIssue("Domain", UnattendTextKeys.DomainRequired));
        }

        if (!string.IsNullOrWhiteSpace(join.OuPath) && !IsValidOu(join.OuPath))
        {
            issues.Add(new UnattendValidationIssue("Ou", UnattendTextKeys.OuFormat));
        }

        if (string.IsNullOrWhiteSpace(join.UserName) || string.IsNullOrEmpty(join.Password))
        {
            issues.Add(new UnattendValidationIssue("Credentials", UnattendTextKeys.CredentialRequired));
        }

        return issues;
    }

    /// <summary>校验静态网络配置。</summary>
    /// <param name="network">网络配置。</param>
    /// <param name="presets">可用 DNS 预设。</param>
    /// <returns>问题列表。</returns>
    public static IReadOnlyList<UnattendValidationIssue> ValidateNetwork(
        NetworkConfig network,
        IReadOnlyList<DnsPreset>? presets)
    {
        ArgumentNullException.ThrowIfNull(network);
        var issues = new List<UnattendValidationIssue>();
        if (!network.IsStaticIpEnabled)
        {
            return issues;
        }

        if (NetworkAddressing.NormalizeMac(network.MacAddress) is null)
        {
            issues.Add(new UnattendValidationIssue("Mac", UnattendTextKeys.MacRequired));
        }

        var ipValid = NetworkAddressing.TryParseIPv4(network.IpAddress, out var ip);
        if (!ipValid)
        {
            issues.Add(new UnattendValidationIssue("Ip", UnattendTextKeys.IpInvalid));
        }

        var maskValid = NetworkAddressing.TryParseMask(network.SubnetMask, out var prefix);
        if (!maskValid)
        {
            issues.Add(new UnattendValidationIssue("Mask", UnattendTextKeys.MaskInvalid));
        }

        if (ipValid && maskValid)
        {
            if (!NetworkAddressing.TryParseIPv4(network.Gateway, out var gateway)
                || !NetworkAddressing.IsSameSubnet(ip, gateway, prefix))
            {
                issues.Add(new UnattendValidationIssue("Gateway", UnattendTextKeys.GatewayNotSame));
            }
        }

        if (!IsDnsSelectionValid(network, presets))
        {
            issues.Add(new UnattendValidationIssue("Dns", UnattendTextKeys.DnsInvalid));
        }

        return issues;
    }

    /// <summary>解析 DNS 预设对应的固定地址；自动获取或无匹配时返回 null。</summary>
    /// <param name="presetId">预设标识。</param>
    /// <param name="presets">可用预设。</param>
    /// <returns>地址列表。</returns>
    public static IReadOnlyList<string>? ResolvePresetServers(
        string? presetId,
        IReadOnlyList<DnsPreset>? presets)
    {
        if (presets is null || string.IsNullOrWhiteSpace(presetId))
        {
            return null;
        }

        var preset = presets.FirstOrDefault(item =>
            string.Equals(item.Id, presetId, StringComparison.OrdinalIgnoreCase));
        if (preset is null || !preset.WritesServers)
        {
            return null;
        }

        var servers = new List<string> { preset.Primary! };
        if (!string.IsNullOrWhiteSpace(preset.Secondary))
        {
            servers.Add(preset.Secondary);
        }

        return servers;
    }

    private static bool IsDnsSelectionValid(NetworkConfig network, IReadOnlyList<DnsPreset>? presets)
        => network.DnsSource switch
        {
            DnsSourceMode.Automatic => true,
            DnsSourceMode.Custom => NetworkAddressing.TryParseDnsList(network.CustomDnsServers, out _),
            DnsSourceMode.Preset => IsPresetValid(network.DnsPresetId, presets),
            _ => false
        };

    private static bool IsPresetValid(string? presetId, IReadOnlyList<DnsPreset>? presets)
    {
        if (presets is null || string.IsNullOrWhiteSpace(presetId))
        {
            return false;
        }

        var preset = presets.FirstOrDefault(item =>
            string.Equals(item.Id, presetId, StringComparison.OrdinalIgnoreCase));
        if (preset is null)
        {
            return false;
        }

        return preset.Mode == DnsPresetMode.Automatic
            || NetworkAddressing.TryParseIPv4(preset.Primary, out _);
    }

    private static bool IsValidDomain(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain) || domain.Length > 254)
        {
            return false;
        }

        var labels = domain.Trim().Split('.');
        if (labels.Length < 2)
        {
            return false;
        }

        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63
                || label.StartsWith('-') || label.EndsWith('-')
                || !label.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-'))
            {
                return false;
            }
        }

        return char.IsAsciiLetter(labels[^1][0]);
    }

    private static bool IsValidOu(string ouPath)
    {
        var segments = ouPath.Trim().Split(',', StringSplitOptions.TrimEntries);
        if (segments.Length == 0)
        {
            return false;
        }

        foreach (var segment in segments)
        {
            var separator = segment.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0 || separator == segment.Length - 1)
            {
                return false;
            }

            var prefix = segment[..separator].Trim().ToUpperInvariant();
            if (prefix is not ("OU" or "DC" or "CN"))
            {
                return false;
            }
        }

        return true;
    }
}
