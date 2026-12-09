using DesktopOps.Core.Unattend;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Unattend;

public sealed class InjectionPlanTests
{
    private static readonly string[] StaticDnsServers = ["223.5.5.5", "223.6.6.6"];

    private static WizardConfiguration CreateBaseline()
    {
        var configuration = new WizardConfiguration();
        configuration.Account.UserName = "ops";
        configuration.DeviceName.ComputerName = "DESK-01";
        configuration.Network.MacAddress = "aa:bb:cc:dd:ee:ff";
        configuration.Network.IpAddress = "192.168.1.20";
        configuration.Network.SubnetMask = "255.255.255.0";
        configuration.Network.Gateway = "192.168.1.1";
        return configuration;
    }

    [Fact]
    public void Build_With_Defaults_Marks_Join_And_Network_As_Skipped()
    {
        var items = InjectionPlanBuilder.Build(CreateBaseline(), null);

        items.Should().HaveCount(2);
        items[0].ResourceKey.Should().Be(UnattendTextKeys.JoinSkipped);
        items[0].Severity.Should().Be(InjectionPlanSeverity.Info);
        items[1].ResourceKey.Should().Be(UnattendTextKeys.NetSkipped);
    }

    [Fact]
    public void Build_Offline_Djoin_Adds_Djoin_Detail_And_Warning()
    {
        var configuration = CreateBaseline();
        var join = configuration.DomainJoin;
        join.IsJoinEnabled = true;
        join.Mode = DomainJoinMode.OfflineDjoin;
        join.Domain = "contoso.com";
        join.UserName = "joinuser";
        join.Password = "joinpass";

        var items = InjectionPlanBuilder.Build(configuration, null);

        items.Should().Contain(item => item.Detail.Contains("djoin", StringComparison.Ordinal));
        items.Should().Contain(item => item.Detail.Contains("DESK-01", StringComparison.Ordinal));
        items.Should().Contain(item => item.Severity == InjectionPlanSeverity.Warning);
    }

    [Fact]
    public void Build_Online_Specialize_Describes_UnattendedJoin_Node()
    {
        var configuration = CreateBaseline();
        var join = configuration.DomainJoin;
        join.IsJoinEnabled = true;
        join.Mode = DomainJoinMode.OnlineSpecialize;
        join.Domain = "contoso.com";
        join.OuPath = "OU=PCs,DC=contoso,DC=com";
        join.UserName = "joinuser";
        join.Password = "joinpass";

        var items = InjectionPlanBuilder.Build(configuration, null);

        items.Should().Contain(item =>
            item.Detail.Contains("UnattendedJoin", StringComparison.Ordinal)
            && item.Detail.Contains("contoso.com", StringComparison.Ordinal)
            && item.Detail.Contains("OU=PCs", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_Static_Network_Reports_Interface_Match_Basis()
    {
        var configuration = CreateBaseline();
        configuration.Network.IsStaticIpEnabled = true;
        configuration.Network.AdapterDescription = "Intel Ethernet";

        var items = InjectionPlanBuilder.Build(configuration, StaticDnsServers);

        items.Should().Contain(item =>
            item.Detail.Contains("MAC=AA-BB-CC-DD-EE-FF", StringComparison.Ordinal)
            && item.Detail.Contains("adapter=Intel Ethernet", StringComparison.Ordinal));
        items.Should().Contain(item =>
            item.Detail.Contains("FirstLogonCommands", StringComparison.Ordinal)
            && item.Detail.Contains("223.5.5.5,223.6.6.6", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_Static_Network_Without_Dns_Reports_Automatic()
    {
        var configuration = CreateBaseline();
        configuration.Network.IsStaticIpEnabled = true;

        var items = InjectionPlanBuilder.Build(configuration, null);

        items.Should().Contain(item =>
            item.Detail.Contains("dns: automatic", StringComparison.Ordinal));
    }
}
