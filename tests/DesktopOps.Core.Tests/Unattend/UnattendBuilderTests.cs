using System.Text;
using System.Xml.Linq;
using DesktopOps.Core.Unattend;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Unattend;

public sealed class UnattendBuilderTests
{
    private static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";
    private static readonly string[] StaticDnsServers = ["223.5.5.5", "223.6.6.6"];

    private static WizardConfiguration CreateBaseline()
    {
        var configuration = new WizardConfiguration();
        configuration.Account.UserName = "ops";
        configuration.Account.Password = "P@ssw0rd!";
        configuration.DeviceName.ComputerName = "DESK-01";
        configuration.Network.MacAddress = "AA-BB-CC-DD-EE-FF";
        configuration.Network.IpAddress = "192.168.1.20";
        configuration.Network.SubnetMask = "255.255.255.0";
        configuration.Network.Gateway = "192.168.1.1";
        return configuration;
    }

    private static WizardConfiguration CreateOnlineJoin()
    {
        var configuration = CreateBaseline();
        var join = configuration.DomainJoin;
        join.IsJoinEnabled = true;
        join.Mode = DomainJoinMode.OnlineSpecialize;
        join.Domain = "contoso.com";
        join.OuPath = "OU=PCs,DC=contoso,DC=com";
        join.UserName = "joinuser";
        join.Password = "joinpass";
        return configuration;
    }

    private static XDocument Build(WizardConfiguration configuration, IReadOnlyList<string>? dns = null)
        => UnattendBuilder.Build(new UnattendBuildInput(configuration, dns));

    private static XElement SpecializeSettings(XDocument document)
        => document.Descendants(Ns + "settings")
            .Single(element => (string?)element.Attribute("pass") == "specialize");

    [Fact]
    public void Build_With_All_Optional_Off_Omits_Join_And_TcpIp_Nodes()
    {
        var document = Build(CreateBaseline());

        document.Descendants(Ns + "Identification").Should().BeEmpty();
        document.Descendants(Ns + "Interfaces").Should().BeEmpty();
        document.Descendants(Ns + "Workgroup").Should().BeEmpty();
        document.Descendants(Ns + "FirstLogonCommands").Should().BeEmpty();
        document.Descendants(Ns + "settings")
            .Select(element => (string?)element.Attribute("pass"))
            .Should().Equal("windowsPE", "specialize", "oobeSystem");
    }

    [Fact]
    public void Empty_User_Name_Falls_Back_To_BuiltIn_Administrator()
    {
        var configuration = CreateBaseline();
        configuration.Account.UserName = string.Empty;

        var document = Build(configuration);

        document.Descendants(Ns + "LocalAccount").Single()
            .Element(Ns + "Name")!.Value.Should().Be("Administrator");
        document.Descendants(Ns + "RunSynchronousCommand")
            .Select(element => element.Element(Ns + "Path")!.Value)
            .Should().Contain("cmd /c net user Administrator /active:yes");
    }

    [Fact]
    public void Custom_User_Skips_Network_Without_Activating_BuiltIn_Administrator()
    {
        var commands = Build(CreateBaseline()).Descendants(Ns + "RunSynchronousCommand")
            .Select(element => element.Element(Ns + "Path")!.Value)
            .ToList();

        commands.Should().Equal(UnattendBuilder.BypassNroCommand);
        commands.Should().NotContain("cmd /c net user Administrator /active:yes");
    }

    [Fact]
    public void Specialize_BypassNro_And_BuiltIn_Admin_Share_Single_Deployment_Component()
    {
        var configuration = CreateBaseline();
        configuration.Account.UserName = string.Empty;

        var specialize = SpecializeSettings(Build(configuration));

        var deployments = specialize.Elements(Ns + "component")
            .Where(element => (string?)element.Attribute("name") == "Microsoft-Windows-Deployment")
            .ToList();
        deployments.Should().ContainSingle();
        deployments[0].Descendants(Ns + "RunSynchronousCommand")
            .Select(element => element.Element(Ns + "Path")!.Value)
            .Should().Equal(UnattendBuilder.BypassNroCommand, "cmd /c net user Administrator /active:yes");
    }

    [Fact]
    public void Oobe_Hides_Wireless_Setup_And_Does_Not_Use_Deprecated_Skip_Flags()
    {
        var oobe = Build(CreateBaseline()).Descendants(Ns + "OOBE").Single();

        oobe.Element(Ns + "HideWirelessSetupInOOBE")!.Value.Should().Be("true");
        oobe.Element(Ns + "HideEULAPage")!.Value.Should().Be("true");
        oobe.Element(Ns + "HideLocalAccountScreen")!.Value.Should().Be("true");
        oobe.Element(Ns + "HideOnlineAccountScreens")!.Value.Should().Be("true");
        oobe.Element(Ns + "ProtectYourPC")!.Value.Should().Be("3");
        oobe.Element(Ns + "SkipMachineOOBE").Should().BeNull();
        oobe.Element(Ns + "SkipUserOOBE").Should().BeNull();
    }

    [Fact]
    public void Extra_Scripts_Are_Returned_With_Document()
    {
        var result = UnattendBuilder.BuildWithScripts(new UnattendBuildInput(
            CreateBaseline(),
            null,
            null,
            [new FirstLogonScriptFile("desktopops-postlogon.ps1", "Write-Output 'ok'")]));

        result.Scripts.Should().ContainSingle();
        result.Scripts[0].FileName.Should().Be("desktopops-postlogon.ps1");
        result.Scripts[0].Content.Should().Be("Write-Output 'ok'");
    }

    [Fact]
    public void Extra_Scripts_Reject_Path_Traversal_And_Duplicates()
    {
        var traversal = () => UnattendBuilder.BuildWithScripts(new UnattendBuildInput(
            CreateBaseline(), null, null, [new FirstLogonScriptFile("../bad.ps1", "x")]));
        traversal.Should().Throw<InvalidOperationException>().WithMessage("*文件名非法*");

        var duplicate = () => UnattendBuilder.BuildWithScripts(new UnattendBuildInput(
            CreateBaseline(),
            null,
            null,
            [
                new FirstLogonScriptFile("same.ps1", "a"),
                new FirstLogonScriptFile("SAME.PS1", "b")
            ]));
        duplicate.Should().Throw<InvalidOperationException>().WithMessage("*重复*");
    }

    [Fact]
    public void BuiltIn_Administrator_RunSynchronous_Uses_Deployment_Component()
    {
        var configuration = CreateBaseline();
        configuration.Account.UserName = string.Empty;

        var specialize = SpecializeSettings(Build(configuration));

        var deployment = specialize.Elements(Ns + "component")
            .Single(element => (string?)element.Attribute("name") == "Microsoft-Windows-Deployment");
        deployment.Descendants(Ns + "RunSynchronousCommand")
            .Select(element => element.Element(Ns + "Path")!.Value)
            .Should().Contain("cmd /c net user Administrator /active:yes");

        var shell = specialize.Elements(Ns + "component")
            .Single(element => (string?)element.Attribute("name") == "Microsoft-Windows-Shell-Setup");
        shell.Element(Ns + "RunSynchronous").Should().BeNull();
    }

    [Fact]
    public void Empty_Password_Emits_No_Password_Node()
    {
        var configuration = CreateBaseline();
        configuration.Account.Password = string.Empty;

        var localAccount = Build(configuration).Descendants(Ns + "LocalAccount").Single();

        localAccount.Element(Ns + "Password").Should().BeNull();
    }

    [Fact]
    public void Empty_Password_Emits_AutoLogon_For_First_Logon()
    {
        var configuration = CreateBaseline();
        configuration.Account.UserName = "hupo";
        configuration.Account.Password = string.Empty;

        var autoLogon = Build(configuration).Descendants(Ns + "AutoLogon").Single();

        autoLogon.Element(Ns + "Username")!.Value.Should().Be("hupo");
        autoLogon.Element(Ns + "Enabled")!.Value.Should().Be("true");
        autoLogon.Element(Ns + "LogonCount")!.Value.Should().Be("1");
        autoLogon.Element(Ns + "Password").Should().BeNull();
    }

    [Fact]
    public void Empty_Password_With_Default_Administrator_AutoLogon_Uses_Administrator()
    {
        var configuration = CreateBaseline();
        configuration.Account.UserName = string.Empty;
        configuration.Account.Password = string.Empty;

        Build(configuration).Descendants(Ns + "AutoLogon").Single()
            .Element(Ns + "Username")!.Value.Should().Be("Administrator");
    }

    [Fact]
    public void NonEmpty_Password_Emits_No_AutoLogon()
    {
        Build(CreateBaseline()).Descendants(Ns + "AutoLogon").Should().BeEmpty();
    }

    [Fact]
    public void Password_Is_Base64_Utf16_With_Password_Suffix_And_PlainText_False()
    {
        var passwordElement = Build(CreateBaseline()).Descendants(Ns + "LocalAccount").Single()
            .Element(Ns + "Password")!;

        var encoded = passwordElement.Element(Ns + "Value")!.Value;
        encoded.Should().Be(Convert.ToBase64String(Encoding.Unicode.GetBytes("P@ssw0rd!Password")));
        Encoding.Unicode.GetString(Convert.FromBase64String(encoded)).Should().Be("P@ssw0rd!Password");
        passwordElement.Element(Ns + "PlainText")!.Value.Should().Be("false");
    }

    [Fact]
    public void Random_Name_Writes_Star_When_Join_Is_Off()
    {
        var configuration = CreateBaseline();
        configuration.DeviceName.UseRandomName = true;

        Build(configuration).Descendants(Ns + "ComputerName").Single().Value.Should().Be("*");
    }

    [Fact]
    public void Join_With_Random_Name_Throws()
    {
        var configuration = CreateBaseline();
        configuration.DeviceName.UseRandomName = true;
        configuration.DomainJoin.IsJoinEnabled = true;

        var act = () => Build(configuration);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Online_Join_Emits_Identification_With_Credentials()
    {
        var identification = Build(CreateOnlineJoin()).Descendants(Ns + "Identification").Single();

        identification.Element(Ns + "JoinDomain")!.Value.Should().Be("contoso.com");
        identification.Element(Ns + "Credentials")!.Element(Ns + "Username")!.Value.Should().Be("joinuser");
        identification.Element(Ns + "Credentials")!.Element(Ns + "Password")!.Value.Should().Be("joinpass");
        identification.Element(Ns + "MachineObjectOU")!.Value.Should().Be("OU=PCs,DC=contoso,DC=com");
    }

    [Fact]
    public void Rename_Component_Precedes_UnattendedJoin()
    {
        var names = SpecializeSettings(Build(CreateOnlineJoin()))
            .Elements(Ns + "component")
            .Select(element => (string)element.Attribute("name")!)
            .ToList();

        names.IndexOf("Microsoft-Windows-Shell-Setup")
            .Should().BeLessThan(names.IndexOf("Microsoft-Windows-UnattendedJoin"));
    }

    [Fact]
    public void Offline_Djoin_Emits_No_Identification_Node()
    {
        var configuration = CreateOnlineJoin();
        configuration.DomainJoin.Mode = DomainJoinMode.OfflineDjoin;

        Build(configuration).Descendants(Ns + "Identification").Should().BeEmpty();
    }

    [Fact]
    public void Static_Network_Emits_TcpIp_Interface()
    {
        var configuration = CreateBaseline();
        configuration.Network.IsStaticIpEnabled = true;
        configuration.Network.MacAddress = "aa:bb:cc:dd:ee:ff";

        var component = SpecializeSettings(Build(configuration))
            .Elements(Ns + "component")
            .Single(element => (string?)element.Attribute("name") == "Microsoft-Windows-TCPIP");
        var interfaceElement = component.Element(Ns + "Interfaces")!.Element(Ns + "Interface")!;

        interfaceElement.Element(Ns + "Identifier")!.Value.Should().Be("AA-BB-CC-DD-EE-FF");
        interfaceElement.Element(Ns + "UnicastIpAddresses")!.Element(Ns + "IpAddress")!.Value
            .Should().Be("192.168.1.20/24");
        var route = interfaceElement.Element(Ns + "Routes")!.Element(Ns + "Route")!;
        route.Element(Ns + "Prefix")!.Value.Should().Be("0.0.0.0/0");
        route.Element(Ns + "NextHopAddress")!.Value.Should().Be("192.168.1.1");
        route.Element(Ns + "Metric")!.Value.Should().Be("25");
    }

    [Fact]
    public void Static_Network_With_Join_Orders_Shell_Join_Then_TcpIp()
    {
        var configuration = CreateOnlineJoin();
        configuration.Network.IsStaticIpEnabled = true;

        var names = SpecializeSettings(Build(configuration))
            .Elements(Ns + "component")
            .Select(element => (string)element.Attribute("name")!)
            .ToList();

        names.Should().Equal(
            "Microsoft-Windows-Shell-Setup",
            "Microsoft-Windows-Deployment",
            "Microsoft-Windows-UnattendedJoin",
            "Microsoft-Windows-TCPIP");
    }

    [Fact]
    public void Static_Dns_Is_Written_To_FirstLogonCommands_In_Order()
    {
        var configuration = CreateBaseline();
        configuration.Network.IsStaticIpEnabled = true;

        var commandLine = Build(configuration, StaticDnsServers)
            .Descendants(Ns + "CommandLine").Single().Value;

        commandLine.Should().Contain("'223.5.5.5','223.6.6.6'");
        commandLine.Should().Contain("AA-BB-CC-DD-EE-FF");
        commandLine.IndexOf("223.5.5.5", StringComparison.Ordinal)
            .Should().BeLessThan(commandLine.IndexOf("223.6.6.6", StringComparison.Ordinal));
    }

    [Fact]
    public void Automatic_Dns_Emits_No_FirstLogonCommands()
    {
        var configuration = CreateBaseline();
        configuration.Network.IsStaticIpEnabled = true;

        Build(configuration).Descendants(Ns + "FirstLogonCommands").Should().BeEmpty();
    }

    [Fact]
    public void Dns_Is_Ignored_When_Static_Ip_Is_Off()
    {
        Build(CreateBaseline(), StaticDnsServers).Descendants(Ns + "FirstLogonCommands").Should().BeEmpty();
    }

    [Fact]
    public void Language_Settings_Are_Applied_To_Winpe_And_Oobe()
    {
        var settings = Build(CreateBaseline()).Descendants(Ns + "settings").ToList();
        var winPe = settings.Single(element => (string?)element.Attribute("pass") == "windowsPE");
        var oobe = settings.Single(element => (string?)element.Attribute("pass") == "oobeSystem");

        winPe.Descendants(Ns + "UILanguage").Single().Value.Should().Be("zh-CN");
        oobe.Descendants(Ns + "UILanguage").Single().Value.Should().Be("zh-CN");
    }

    [Fact]
    public void Winpe_Pass_Uses_WinPe_International_Component_Name()
    {
        var winPe = Build(CreateBaseline()).Descendants(Ns + "settings")
            .Single(element => (string?)element.Attribute("pass") == "windowsPE");

        winPe.Descendants(Ns + "component").Single()
            .Attribute("name")!.Value.Should().Be("Microsoft-Windows-International-Core-WinPE");
    }

    [Fact]
    public void FirstLogonCommands_Append_After_Dns_Order()
    {
        var configuration = CreateBaseline();
        configuration.Network.IsStaticIpEnabled = true;
        FirstLogonCommandSpec[] commands =
        [
            new("DesktopOps debloat one", "powershell.exe -Command one"),
            new("DesktopOps debloat two", "powershell.exe -Command two")
        ];

        var document = UnattendBuilder.Build(
            new UnattendBuildInput(configuration, StaticDnsServers, commands));

        var synchronous = document.Descendants(Ns + "SynchronousCommand").ToList();
        synchronous.Select(element => element.Element(Ns + "Order")!.Value)
            .Should().Equal("1", "2", "3");
        synchronous.Select(element => element.Element(Ns + "Description")!.Value)
            .Should().Equal("DesktopOps DNS fallback", "DesktopOps debloat one", "DesktopOps debloat two");
    }

    [Fact]
    public void FirstLogonCommands_Without_Dns_Start_At_Order_One()
    {
        var document = UnattendBuilder.Build(new UnattendBuildInput(
            CreateBaseline(),
            null,
            [new FirstLogonCommandSpec("debloat", "powershell.exe -Command x")]));

        var command = document.Descendants(Ns + "SynchronousCommand").Single();
        command.Element(Ns + "Order")!.Value.Should().Be("1");
        command.Element(Ns + "Description")!.Value.Should().Be("debloat");
    }

    [Fact]
    public void Oversized_FirstLogonCommand_Throws()
    {
        var commandLine = new string('A', UnattendBuilder.MaxFirstLogonCommandLength + 1);

        var act = () => UnattendBuilder.Build(new UnattendBuildInput(
            CreateBaseline(),
            null,
            [new FirstLogonCommandSpec("big", commandLine)]));

        act.Should().Throw<InvalidOperationException>().WithMessage("*1024*");
    }

    [Fact]
    public void Long_Encoded_FirstLogonCommand_Is_Externalized_To_Script_File()
    {
        var script = "$ErrorActionPreference = 'Continue'\nWrite-Output '" + new string('x', 2000) + "'\n";
        var commandLine = "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand "
            + Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

        var result = UnattendBuilder.BuildWithScripts(new UnattendBuildInput(
            CreateBaseline(),
            null,
            [new FirstLogonCommandSpec("optimize big", commandLine)]));

        var command = result.Document.Descendants(Ns + "SynchronousCommand").Single();
        var line = command.Element(Ns + "CommandLine")!.Value;
        line.Length.Should().BeLessThanOrEqualTo(UnattendBuilder.MaxFirstLogonCommandLength);
        line.Should().Contain("-File \"");
        line.Should().Contain(UnattendBuilder.ScriptDirectoryInOs + "\\desktopops-firstlogon-001.ps1");
        command.Element(Ns + "Description")!.Value.Should().Be("optimize big");

        var file = result.Scripts.Should().ContainSingle().Subject;
        file.FileName.Should().Be("desktopops-firstlogon-001.ps1");
        file.Content.Should().Be(script);
    }

    [Fact]
    public void Long_External_Script_Keeps_Order_After_Dns_Fallback()
    {
        var configuration = CreateBaseline();
        configuration.Network.IsStaticIpEnabled = true;
        var script = "Write-Output '" + new string('y', 400) + "'";
        var commandLine = "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand "
            + Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

        var result = UnattendBuilder.BuildWithScripts(new UnattendBuildInput(
            configuration,
            StaticDnsServers,
            [new FirstLogonCommandSpec("debloat", commandLine)]));

        var orders = result.Document.Descendants(Ns + "SynchronousCommand")
            .Select(element => element.Element(Ns + "Order")!.Value)
            .ToList();
        orders.Should().Equal("1", "2");
        result.Scripts.Should().ContainSingle()
            .Which.FileName.Should().Be("desktopops-firstlogon-002.ps1");
    }

    [Fact]
    public void Build_Without_Scripts_Externalization_Still_Works()
    {
        var result = UnattendBuilder.BuildWithScripts(new UnattendBuildInput(CreateBaseline(), null));

        result.Scripts.Should().BeEmpty();
        result.Document.Descendants(Ns + "FirstLogonCommands").Should().BeEmpty();
    }

    [Fact]
    public void Empty_FirstLogonCommandLine_Throws()
    {
        var act = () => UnattendBuilder.Build(new UnattendBuildInput(
            CreateBaseline(),
            null,
            [new FirstLogonCommandSpec("empty", " ")]));

        act.Should().Throw<InvalidOperationException>();
    }
}
