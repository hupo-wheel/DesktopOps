using DesktopOps.Core.Network;
using DesktopOps.Core.Unattend;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Unattend;

public sealed class UnattendValidatorTests
{
    private static readonly DnsPreset[] Presets =
    [
        new("dhcp", "DHCP", string.Empty, DnsPresetMode.Automatic, null, null),
        new("aliyun", "Aliyun", string.Empty, DnsPresetMode.Static, "223.5.5.5", "223.6.6.6")
    ];

    private static DomainJoinConfig CreateJoin() => new()
    {
        IsJoinEnabled = true,
        Mode = DomainJoinMode.OnlineSpecialize,
        Domain = "contoso.com",
        OuPath = "OU=PCs,DC=contoso,DC=com",
        UserName = "joinuser",
        Password = "joinpass"
    };

    private static NetworkConfig CreateNetwork() => new()
    {
        IsStaticIpEnabled = true,
        MacAddress = "AA-BB-CC-DD-EE-FF",
        IpAddress = "192.168.1.20",
        SubnetMask = "255.255.255.0",
        Gateway = "192.168.1.1",
        DnsSource = DnsSourceMode.Automatic,
        DnsPresetId = "dhcp"
    };

    [Fact]
    public void ValidateAccount_Allows_Empty_User_Name()
    {
        UnattendValidator.ValidateAccount(new AccountConfig()).Should().BeEmpty();
    }

    [Fact]
    public void ValidateAccount_Accepts_Twenty_Character_Name()
    {
        var account = new AccountConfig { UserName = "abcdefghij0123456789" };

        UnattendValidator.ValidateAccount(account).Should().BeEmpty();
    }

    [Fact]
    public void ValidateAccount_Rejects_Over_Long_Name()
    {
        var account = new AccountConfig { UserName = "abcdefghij0123456789x" };

        UnattendValidator.ValidateAccount(account).Single().ResourceKey
            .Should().Be(UnattendValidator.AccountUserNameInvalidKey);
    }

    [Theory]
    [InlineData("ops\\admin")]
    [InlineData("ops/admin")]
    [InlineData("ops:admin")]
    [InlineData("ops|admin")]
    [InlineData("ops\"admin")]
    [InlineData("ops%admin")]
    [InlineData("NONE")]
    public void ValidateAccount_Rejects_Invalid_Characters(string name)
    {
        var account = new AccountConfig { UserName = name };

        UnattendValidator.ValidateAccount(account).Single().ResourceKey
            .Should().Be(UnattendValidator.AccountUserNameInvalidKey);
    }

    [Fact]
    public void ValidateDeviceName_Accepts_Fifteen_Character_Name()
    {
        var device = new DeviceNameConfig { ComputerName = "DESKTOP-1234567" };

        UnattendValidator.ValidateDeviceName(device, new DomainJoinConfig()).Should().BeEmpty();
    }

    [Fact]
    public void ValidateDeviceName_Rejects_Over_Long_Name()
    {
        var device = new DeviceNameConfig { ComputerName = "DESKTOP-12345678" };

        UnattendValidator.ValidateDeviceName(device, new DomainJoinConfig()).Single().ResourceKey
            .Should().Be(UnattendValidator.DeviceNameInvalidKey);
    }

    [Fact]
    public void ValidateDeviceName_Rejects_Invalid_Characters()
    {
        var device = new DeviceNameConfig { ComputerName = "DESK|01" };

        UnattendValidator.ValidateDeviceName(device, new DomainJoinConfig()).Single().ResourceKey
            .Should().Be(UnattendValidator.DeviceNameInvalidKey);
    }

    [Fact]
    public void ValidateDeviceName_Rejects_Join_Without_Deterministic_Name()
    {
        UnattendValidator.ValidateDeviceName(new DeviceNameConfig(), CreateJoin()).Single().ResourceKey
            .Should().Be(UnattendValidator.DeviceJoinRequiresNameKey);
    }

    [Fact]
    public void ValidateDeviceName_Rejects_Join_With_Random_Name()
    {
        var device = new DeviceNameConfig { UseRandomName = true };

        UnattendValidator.ValidateDeviceName(device, CreateJoin()).Single().ResourceKey
            .Should().Be(UnattendValidator.DeviceJoinRequiresNameKey);
    }

    [Fact]
    public void ValidateDeviceName_Accepts_Join_With_Name()
    {
        var device = new DeviceNameConfig { ComputerName = "DESK-01" };

        UnattendValidator.ValidateDeviceName(device, CreateJoin()).Should().BeEmpty();
    }

    [Fact]
    public void ValidateDomainJoin_Skips_When_Disabled()
    {
        var join = new DomainJoinConfig { IsJoinEnabled = false, Domain = "not a domain" };

        UnattendValidator.ValidateDomainJoin(join).Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("contoso")]
    [InlineData("-contoso.com")]
    [InlineData("contoso.123")]
    [InlineData("contoso_com")]
    public void ValidateDomainJoin_Rejects_Invalid_Domain(string domain)
    {
        var join = CreateJoin();
        join.Domain = domain;

        UnattendValidator.ValidateDomainJoin(join)
            .Should().ContainSingle(issue => issue.ResourceKey == UnattendTextKeys.DomainRequired);
    }

    [Fact]
    public void ValidateDomainJoin_Rejects_Invalid_Ou()
    {
        var join = CreateJoin();
        join.OuPath = "X=Y";

        UnattendValidator.ValidateDomainJoin(join)
            .Should().ContainSingle(issue => issue.ResourceKey == UnattendTextKeys.OuFormat);
    }

    [Fact]
    public void ValidateDomainJoin_Allows_Empty_Ou()
    {
        var join = CreateJoin();
        join.OuPath = string.Empty;

        UnattendValidator.ValidateDomainJoin(join).Should().BeEmpty();
    }

    [Fact]
    public void ValidateDomainJoin_Requires_Credentials()
    {
        var join = CreateJoin();
        join.UserName = string.Empty;

        UnattendValidator.ValidateDomainJoin(join)
            .Should().ContainSingle(issue => issue.ResourceKey == UnattendTextKeys.CredentialRequired);
    }

    [Fact]
    public void ValidateNetwork_Skips_When_Disabled()
    {
        UnattendValidator.ValidateNetwork(new NetworkConfig(), Presets).Should().BeEmpty();
    }

    [Fact]
    public void ValidateNetwork_Accepts_Valid_Configuration()
    {
        UnattendValidator.ValidateNetwork(CreateNetwork(), Presets).Should().BeEmpty();
    }

    [Fact]
    public void ValidateNetwork_Requires_Mac()
    {
        var network = CreateNetwork();
        network.MacAddress = string.Empty;

        UnattendValidator.ValidateNetwork(network, Presets)
            .Should().ContainSingle(issue => issue.ResourceKey == UnattendTextKeys.MacRequired);
    }

    [Fact]
    public void ValidateNetwork_Rejects_Invalid_Ip()
    {
        var network = CreateNetwork();
        network.IpAddress = "192.168.1";

        UnattendValidator.ValidateNetwork(network, Presets)
            .Should().ContainSingle(issue => issue.ResourceKey == UnattendTextKeys.IpInvalid);
    }

    [Fact]
    public void ValidateNetwork_Rejects_Invalid_Mask()
    {
        var network = CreateNetwork();
        network.SubnetMask = "255.0.255.0";

        UnattendValidator.ValidateNetwork(network, Presets)
            .Should().ContainSingle(issue => issue.ResourceKey == UnattendTextKeys.MaskInvalid);
    }

    [Fact]
    public void ValidateNetwork_Rejects_Gateway_Outside_Subnet()
    {
        var network = CreateNetwork();
        network.Gateway = "192.168.2.1";

        UnattendValidator.ValidateNetwork(network, Presets)
            .Should().ContainSingle(issue => issue.ResourceKey == UnattendTextKeys.GatewayNotSame);
    }

    [Fact]
    public void ValidateNetwork_Skips_Gateway_Check_When_Ip_Invalid()
    {
        var network = CreateNetwork();
        network.IpAddress = "bad";
        network.Gateway = "bad";

        var issues = UnattendValidator.ValidateNetwork(network, Presets);

        issues.Should().ContainSingle(issue => issue.ResourceKey == UnattendTextKeys.IpInvalid);
        issues.Should().NotContain(issue => issue.ResourceKey == UnattendTextKeys.GatewayNotSame);
    }

    [Fact]
    public void ValidateNetwork_Rejects_Invalid_Custom_Dns()
    {
        var network = CreateNetwork();
        network.DnsSource = DnsSourceMode.Custom;
        network.CustomDnsServers = "223.5.5.5,bad";

        UnattendValidator.ValidateNetwork(network, Presets)
            .Should().ContainSingle(issue => issue.ResourceKey == UnattendTextKeys.DnsInvalid);
    }

    [Fact]
    public void ValidateNetwork_Accepts_Valid_Custom_Dns()
    {
        var network = CreateNetwork();
        network.DnsSource = DnsSourceMode.Custom;
        network.CustomDnsServers = "223.5.5.5, 223.6.6.6";

        UnattendValidator.ValidateNetwork(network, Presets).Should().BeEmpty();
    }

    [Fact]
    public void ValidateNetwork_Rejects_Unknown_Preset()
    {
        var network = CreateNetwork();
        network.DnsSource = DnsSourceMode.Preset;
        network.DnsPresetId = "unknown";

        UnattendValidator.ValidateNetwork(network, Presets)
            .Should().ContainSingle(issue => issue.ResourceKey == UnattendTextKeys.DnsInvalid);
    }

    [Fact]
    public void ValidateNetwork_Accepts_Static_Preset()
    {
        var network = CreateNetwork();
        network.DnsSource = DnsSourceMode.Preset;
        network.DnsPresetId = "aliyun";

        UnattendValidator.ValidateNetwork(network, Presets).Should().BeEmpty();
    }

    [Fact]
    public void Validate_Reports_Issues_From_All_Sections()
    {
        var configuration = new WizardConfiguration();
        configuration.Account.UserName = "bad/name";
        configuration.DomainJoin.IsJoinEnabled = true;

        var issues = UnattendValidator.Validate(configuration, Presets);

        issues.Should().Contain(issue => issue.ResourceKey == UnattendValidator.AccountUserNameInvalidKey);
        issues.Should().Contain(issue => issue.ResourceKey == UnattendValidator.DeviceJoinRequiresNameKey);
        issues.Should().Contain(issue => issue.ResourceKey == UnattendTextKeys.DomainRequired);
        issues.Should().Contain(issue => issue.ResourceKey == UnattendTextKeys.CredentialRequired);
    }

    [Fact]
    public void ResolvePresetServers_Returns_Primary_And_Secondary()
    {
        UnattendValidator.ResolvePresetServers("aliyun", Presets)
            .Should().Equal("223.5.5.5", "223.6.6.6");
    }

    [Fact]
    public void ResolvePresetServers_Returns_Null_For_Automatic_Or_Unknown()
    {
        UnattendValidator.ResolvePresetServers("dhcp", Presets).Should().BeNull();
        UnattendValidator.ResolvePresetServers("unknown", Presets).Should().BeNull();
        UnattendValidator.ResolvePresetServers("aliyun", null).Should().BeNull();
        UnattendValidator.ResolvePresetServers(null, Presets).Should().BeNull();
    }
}
