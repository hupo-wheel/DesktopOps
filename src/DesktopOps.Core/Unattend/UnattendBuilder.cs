using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace DesktopOps.Core.Unattend;

/// <summary>生成 unattend 所需的输入。</summary>
/// <param name="Configuration">向导配置。</param>
/// <param name="DnsServers">固定 DNS 地址；null 或空表示 DHCP 自动获取。</param>
/// <param name="FirstLogonCommands">附加首登命令（可选）；DNS 兜底固定为 Order 1。</param>
/// <param name="ExtraScripts">随部署落盘的附加外置脚本（可选，如登录后协调脚本与步骤）。</param>
public sealed record UnattendBuildInput(
    WizardConfiguration Configuration,
    IReadOnlyList<string>? DnsServers,
    IReadOnlyList<FirstLogonCommandSpec>? FirstLogonCommands = null,
    IReadOnlyList<FirstLogonScriptFile>? ExtraScripts = null);

/// <summary>按 P3 约定生成 unattend.xml（windowsPE / specialize / oobeSystem）。</summary>
public static class UnattendBuilder
{
    /// <summary>unattend 的 SynchronousCommand\CommandLine 上限（Windows 应答文件 schema maxLength）。</summary>
    public const int MaxFirstLogonCommandLength = 1024;

    /// <summary>unattend 的 SynchronousCommand\Description 上限（Windows 应答文件 schema maxLength）。</summary>
    public const int MaxFirstLogonDescriptionLength = 256;

    /// <summary>unattend 的 SynchronousCommand\Order 上限（Windows 应答文件 schema 范围 1..500）。</summary>
    public const int MaxFirstLogonOrder = 500;

    /// <summary>外置首登脚本在目标系统内的目录（unattend 命令行引用）。</summary>
    public const string ScriptDirectoryInOs = @"C:\Windows\Setup\Scripts\DesktopOps";

    /// <summary>外置首登脚本目录相对目标 Windows 目录的路径（PE 内落盘用）。</summary>
    public const string ScriptDirectoryRelativeToWindows = @"Setup\Scripts\DesktopOps";

    /// <summary>specialize 阶段写入的 OOBE 跳过联网开关命令。</summary>
    public const string BypassNroCommand =
        @"cmd /c reg add ""HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\OOBE"" /v BypassNRO /t REG_DWORD /d 1 /f";

    private const string EncodedCommandPrefix =
        "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand ";

    private const string EncodedPasswordSuffix = "Password";

    private static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";
    private static readonly XNamespace Wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";

    /// <summary>生成文档。</summary>
    /// <param name="input">输入。</param>
    /// <returns>unattend 文档。</returns>
    public static XDocument Build(UnattendBuildInput input)
    {
        var result = BuildWithScripts(input);
        if (result.Scripts.Count > 0)
        {
            throw new InvalidOperationException(
                "FirstLogonCommands require external script files; use BuildWithScripts to obtain them.");
        }

        return result.Document;
    }

    /// <summary>生成文档及需要随部署落盘的外置首登脚本。</summary>
    /// <param name="input">输入。</param>
    /// <returns>生成结果。</returns>
    public static UnattendBuildResult BuildWithScripts(UnattendBuildInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var configuration = input.Configuration;
        if (configuration.DomainJoin.IsJoinEnabled && !configuration.DeviceName.IsNameConfigured)
        {
            throw new InvalidOperationException(
                "A deterministic computer name is required before domain join.");
        }

        var scripts = new List<FirstLogonScriptFile>();
        var root = new XElement(
            Ns + "unattend",
            new XAttribute(XNamespace.Xmlns + "wcm", Wcm.NamespaceName));
        root.Add(BuildWindowsPe());
        root.Add(BuildSpecialize(configuration));
        root.Add(BuildOobeSystem(configuration, input.DnsServers, input.FirstLogonCommands, scripts));
        if (input.ExtraScripts is not null)
        {
            foreach (var extra in input.ExtraScripts)
            {
                if (string.IsNullOrWhiteSpace(extra.FileName)
                    || !string.Equals(Path.GetFileName(extra.FileName), extra.FileName, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("ExtraScripts 文件名非法：" + extra.FileName);
                }

                if (scripts.Any(existing => string.Equals(existing.FileName, extra.FileName, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidOperationException("外置脚本文件名重复：" + extra.FileName);
                }

                scripts.Add(extra);
            }
        }

        var document = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        return new UnattendBuildResult(document, scripts);
    }

    private static XElement BuildWindowsPe()
    {
        var settings = new XElement(Ns + "settings", new XAttribute("pass", "windowsPE"));
        settings.Add(BuildInternationalCoreWinPe());
        return settings;
    }

    private static XElement BuildSpecialize(WizardConfiguration configuration)
    {
        var settings = new XElement(Ns + "settings", new XAttribute("pass", "specialize"));

        var shell = Component("Microsoft-Windows-Shell-Setup");
        var computerName = configuration.DeviceName.EffectiveComputerName;
        if (computerName.Length > 0)
        {
            shell.Add(new XElement(Ns + "ComputerName", computerName));
        }

        settings.Add(shell);

        settings.Add(BuildDeploymentRunSynchronous(configuration.Account.IsBuiltInAdministrator));

        if (configuration.DomainJoin.IsJoinEnabled
            && configuration.DomainJoin.Mode == DomainJoinMode.OnlineSpecialize)
        {
            settings.Add(BuildUnattendedJoin(configuration.DomainJoin));
        }

        if (configuration.Network.IsStaticIpEnabled)
        {
            settings.Add(BuildTcpIp(configuration.Network));
        }

        return settings;
    }

    private static XElement BuildDeploymentRunSynchronous(bool activateBuiltInAdministrator)
    {
        var component = Component("Microsoft-Windows-Deployment");
        var runSynchronous = new XElement(
            Ns + "RunSynchronous",
            new XElement(
                Ns + "RunSynchronousCommand",
                new XAttribute(Wcm + "action", "add"),
                new XElement(Ns + "Order", "1"),
                new XElement(Ns + "Path", BypassNroCommand)));
        if (activateBuiltInAdministrator)
        {
            runSynchronous.Add(new XElement(
                Ns + "RunSynchronousCommand",
                new XAttribute(Wcm + "action", "add"),
                new XElement(Ns + "Order", "2"),
                new XElement(Ns + "Path", "cmd /c net user Administrator /active:yes")));
        }

        component.Add(runSynchronous);
        return component;
    }

    private static XElement BuildUnattendedJoin(DomainJoinConfig join)
    {
        var component = Component("Microsoft-Windows-UnattendedJoin");
        var identification = new XElement(
            Ns + "Identification",
            new XElement(
                Ns + "Credentials",
                new XElement(Ns + "Domain", join.Domain.Trim()),
                new XElement(Ns + "Username", join.UserName.Trim()),
                new XElement(Ns + "Password", join.Password)),
            new XElement(Ns + "JoinDomain", join.Domain.Trim()));

        if (!string.IsNullOrWhiteSpace(join.OuPath))
        {
            identification.Add(new XElement(Ns + "MachineObjectOU", join.OuPath.Trim()));
        }

        component.Add(identification);
        return component;
    }

    private static XElement BuildTcpIp(NetworkConfig network)
    {
        var mac = NetworkAddressing.NormalizeMac(network.MacAddress)
            ?? throw new InvalidOperationException("A valid MAC address is required for static IP.");
        if (!NetworkAddressing.TryParseIPv4(network.IpAddress, out _)
            || !NetworkAddressing.TryParseMask(network.SubnetMask, out var prefix)
            || !NetworkAddressing.TryParseIPv4(network.Gateway, out _))
        {
            throw new InvalidOperationException("Invalid IPv4, mask or gateway for static IP.");
        }

        var ipWithPrefix = network.IpAddress.Trim()
            + "/"
            + prefix.ToString(CultureInfo.InvariantCulture);

        var interfaceElement = new XElement(
            Ns + "Interface",
            new XAttribute(Wcm + "action", "add"),
            new XElement(Ns + "Identifier", mac),
            new XElement(
                Ns + "UnicastIpAddresses",
                new XElement(
                    Ns + "IpAddress",
                    new XAttribute(Wcm + "action", "add"),
                    new XAttribute(Wcm + "keyValue", "1"),
                    ipWithPrefix)),
            new XElement(
                Ns + "Routes",
                new XElement(
                    Ns + "Route",
                    new XAttribute(Wcm + "action", "add"),
                    new XAttribute(Wcm + "keyValue", "1"),
                    new XElement(Ns + "Identifier", "0"),
                    new XElement(Ns + "Metric", "25"),
                    new XElement(Ns + "NextHopAddress", network.Gateway.Trim()),
                    new XElement(Ns + "Prefix", "0.0.0.0/0"))));

        var component = Component("Microsoft-Windows-TCPIP");
        component.Add(new XElement(Ns + "Interfaces", interfaceElement));
        return component;
    }

    private static XElement BuildOobeSystem(
        WizardConfiguration configuration,
        IReadOnlyList<string>? dnsServers,
        IReadOnlyList<FirstLogonCommandSpec>? firstLogonCommands,
        List<FirstLogonScriptFile> scripts)
    {
        var settings = new XElement(Ns + "settings", new XAttribute("pass", "oobeSystem"));
        var shell = Component("Microsoft-Windows-Shell-Setup");

        if (string.IsNullOrEmpty(configuration.Account.Password))
        {
            // 空密码（未设置密码）时补首登自动登录：账户首登无需再设置或输入密码，直接进入桌面。
            shell.Add(new XElement(
                Ns + "AutoLogon",
                new XElement(Ns + "Enabled", "true"),
                new XElement(Ns + "LogonCount", "1"),
                new XElement(Ns + "Username", configuration.Account.EffectiveUserName)));
        }

        shell.Add(new XElement(
            Ns + "OOBE",
            new XElement(Ns + "HideEULAPage", "true"),
            new XElement(Ns + "HideLocalAccountScreen", "true"),
            new XElement(Ns + "HideOnlineAccountScreens", "true"),
            new XElement(Ns + "HideWirelessSetupInOOBE", "true"),
            new XElement(Ns + "ProtectYourPC", "3")));

        var localAccount = new XElement(
            Ns + "LocalAccount",
            new XAttribute(Wcm + "action", "add"));

        if (!string.IsNullOrEmpty(configuration.Account.Password))
        {
            localAccount.Add(new XElement(
                Ns + "Password",
                new XElement(
                    Ns + "Value",
                    // Windows 无人参与密码约定：Base64(UTF-16LE(密码 + "Password"))，缺少后缀会 0x8007000d 解码失败。
                    Convert.ToBase64String(Encoding.Unicode.GetBytes(
                        configuration.Account.Password + EncodedPasswordSuffix))),
                new XElement(Ns + "PlainText", "false")));
        }

        localAccount.Add(
            new XElement(
                Ns + "Group",
                configuration.Account.AddToAdministrators ? "Administrators" : "Users"),
            new XElement(Ns + "Name", configuration.Account.EffectiveUserName));

        shell.Add(new XElement(
            Ns + "UserAccounts",
            new XElement(Ns + "LocalAccounts", localAccount)));
        shell.Add(new XElement(Ns + "TimeZone", "China Standard Time"));

        var commands = BuildFirstLogonCommands(configuration.Network, dnsServers, firstLogonCommands, scripts);
        if (commands.Count > 0)
        {
            var container = new XElement(Ns + "FirstLogonCommands");
            for (var index = 0; index < commands.Count; index++)
            {
                container.Add(new XElement(
                    Ns + "SynchronousCommand",
                    new XAttribute(Wcm + "action", "add"),
                    new XElement(
                        Ns + "Order",
                        (index + 1).ToString(CultureInfo.InvariantCulture)),
                    new XElement(Ns + "Description", commands[index].Description),
                    new XElement(Ns + "CommandLine", commands[index].CommandLine)));
            }

            shell.Add(container);
        }

        settings.Add(shell);
        settings.Add(BuildInternationalCore());
        return settings;
    }

    private static List<FirstLogonCommandSpec> BuildFirstLogonCommands(
        NetworkConfig network,
        IReadOnlyList<string>? dnsServers,
        IReadOnlyList<FirstLogonCommandSpec>? firstLogonCommands,
        List<FirstLogonScriptFile> scripts)
    {
        var commands = new List<FirstLogonCommandSpec>();
        var dnsCommand = BuildDnsCommand(network, dnsServers);
        if (dnsCommand is not null)
        {
            commands.Add(EnsureCommandLineLength(
                new FirstLogonCommandSpec("DesktopOps DNS fallback", dnsCommand)));
        }

        if (firstLogonCommands is null)
        {
            return commands;
        }

        foreach (var command in firstLogonCommands)
        {
            if (string.IsNullOrWhiteSpace(command.Description))
            {
                throw new InvalidOperationException("FirstLogonCommand description is required.");
            }

            if (command.Description.Length > MaxFirstLogonDescriptionLength)
            {
                throw new InvalidOperationException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"FirstLogonCommand description exceeds {MaxFirstLogonDescriptionLength} characters."));
            }

            if (string.IsNullOrWhiteSpace(command.CommandLine))
            {
                throw new InvalidOperationException(
                    $"FirstLogonCommand '{command.Description}' command line is required.");
            }

            var order = commands.Count + 1;
            if (order > MaxFirstLogonOrder)
            {
                throw new InvalidOperationException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"FirstLogonCommands count exceeds the Windows limit of {MaxFirstLogonOrder}."));
            }
            if (command.CommandLine.Length > MaxFirstLogonCommandLength)
            {
                var script = TryDecodeEncodedCommand(command.CommandLine);
                if (script is null)
                {
                    throw new InvalidOperationException(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"FirstLogonCommand '{command.Description}' exceeds {MaxFirstLogonCommandLength} characters and is not an encoded PowerShell command."));
                }

                var fileName = string.Create(
                    CultureInfo.InvariantCulture,
                    $"desktopops-firstlogon-{order:000}.ps1");
                scripts.Add(new FirstLogonScriptFile(fileName, script));
                commands.Add(EnsureCommandLineLength(new FirstLogonCommandSpec(
                    command.Description,
                    "powershell.exe -NoProfile -ExecutionPolicy Bypass -File \""
                    + ScriptDirectoryInOs + "\\" + fileName + "\"")));
                continue;
            }

            commands.Add(EnsureCommandLineLength(command));
        }

        return commands;
    }

    private static FirstLogonCommandSpec EnsureCommandLineLength(FirstLogonCommandSpec command)
    {
        if (command.CommandLine.Length > MaxFirstLogonCommandLength)
        {
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"FirstLogonCommand '{command.Description}' exceeds {MaxFirstLogonCommandLength} characters."));
        }

        return command;
    }

    private static string? TryDecodeEncodedCommand(string commandLine)
    {
        var trimmed = commandLine.Trim();
        if (!trimmed.StartsWith(EncodedCommandPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var payload = trimmed[EncodedCommandPrefix.Length..].Trim();
        if (payload.Length == 0)
        {
            return null;
        }

        try
        {
            var text = Encoding.Unicode.GetString(Convert.FromBase64String(payload));
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string? BuildDnsCommand(NetworkConfig network, IReadOnlyList<string>? dnsServers)
    {
        if (!network.IsStaticIpEnabled || dnsServers is null || dnsServers.Count == 0)
        {
            return null;
        }

        var mac = NetworkAddressing.NormalizeMac(network.MacAddress);
        if (mac is null)
        {
            return null;
        }

        var serverList = string.Join(",", dnsServers.Select(server => $"'{server}'"));
        return "powershell.exe -NoProfile -ExecutionPolicy Bypass -Command \""
            + "Get-NetAdapter | Where-Object { $_.MacAddress -eq '" + mac + "' } | "
            + "Set-DnsClientServerAddress -ServerAddresses (" + serverList + ")\"";
    }

    private static XElement BuildInternationalCoreWinPe()
    {
        var component = Component("Microsoft-Windows-International-Core-WinPE");
        component.Add(
            new XElement(Ns + "InputLocale", "0804:00000804"),
            new XElement(Ns + "SystemLocale", "zh-CN"),
            new XElement(Ns + "UILanguage", "zh-CN"),
            new XElement(Ns + "UserLocale", "zh-CN"));
        return component;
    }

    private static XElement BuildInternationalCore()
    {
        var component = Component("Microsoft-Windows-International-Core");
        component.Add(
            new XElement(Ns + "InputLocale", "0804:00000804"),
            new XElement(Ns + "SystemLocale", "zh-CN"),
            new XElement(Ns + "UILanguage", "zh-CN"),
            new XElement(Ns + "UserLocale", "zh-CN"));
        return component;
    }

    private static XElement Component(string name)
        => new(
            Ns + "component",
            new XAttribute("name", name),
            new XAttribute("processorArchitecture", "amd64"),
            new XAttribute("publicKeyToken", "31bf3856ad364e35"),
            new XAttribute("language", "neutral"),
            new XAttribute("versionScope", "nonSxS"));
}
