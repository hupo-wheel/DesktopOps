using System.Xml.Linq;
using DesktopOps.Core.Unattend;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Unattend;

public sealed class UnattendDiffTests
{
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
        join.UserName = "joinuser";
        join.Password = "joinpass";
        return configuration;
    }

    private static XDocument Build(WizardConfiguration configuration)
        => UnattendBuilder.Build(new UnattendBuildInput(configuration, null));

    [Fact]
    public void Compare_Returns_Empty_When_Before_Is_Null()
    {
        UnattendDiff.Compare(null, Build(CreateBaseline())).Should().BeEmpty();
    }

    [Fact]
    public void Compare_Returns_Empty_For_Identical_Documents()
    {
        var document = Build(CreateBaseline());

        UnattendDiff.Compare(document, document).Should().BeEmpty();
    }

    [Fact]
    public void Compare_Reports_Single_NodeAdded_For_New_Join_Component()
    {
        var changes = UnattendDiff.Compare(Build(CreateBaseline()), Build(CreateOnlineJoin()));

        var added = changes.Where(change => change.Kind == UnattendChangeKind.NodeAdded).ToList();
        added.Should().ContainSingle();
        added[0].Path.Should().Contain("[@pass='specialize']");
        added[0].Path.Should().Contain("Microsoft-Windows-UnattendedJoin");
        changes.Should().NotContain(change => change.Path.Contains("Identification", StringComparison.Ordinal));
    }

    [Fact]
    public void Compare_Reports_NodeRemoved_When_Join_Turns_Off()
    {
        var changes = UnattendDiff.Compare(Build(CreateOnlineJoin()), Build(CreateBaseline()));

        var removed = changes.Where(change => change.Kind == UnattendChangeKind.NodeRemoved).ToList();
        removed.Should().ContainSingle();
        removed[0].Path.Should().Contain("Microsoft-Windows-UnattendedJoin");
    }

    [Fact]
    public void Compare_Reports_FieldChanged_For_Ip_Address()
    {
        var before = CreateBaseline();
        before.Network.IsStaticIpEnabled = true;
        var after = CreateBaseline();
        after.Network.IsStaticIpEnabled = true;
        after.Network.IpAddress = "192.168.1.21";

        var changes = UnattendDiff.Compare(Build(before), Build(after));

        var change = changes.Should().ContainSingle().Subject;
        change.Kind.Should().Be(UnattendChangeKind.FieldChanged);
        change.Path.Should().EndWith("UnicastIpAddresses/IpAddress");
        change.OldValue.Should().Be("192.168.1.20/24");
        change.NewValue.Should().Be("192.168.1.21/24");
    }

    [Fact]
    public void Compare_Reports_NodeAdded_For_TcpIp_Component()
    {
        var before = CreateBaseline();
        var after = CreateBaseline();
        after.Network.IsStaticIpEnabled = true;

        var changes = UnattendDiff.Compare(Build(before), Build(after));

        changes.Should().ContainSingle(change =>
            change.Kind == UnattendChangeKind.NodeAdded
            && change.Path.Contains("Microsoft-Windows-TCPIP", StringComparison.Ordinal));
    }
}
