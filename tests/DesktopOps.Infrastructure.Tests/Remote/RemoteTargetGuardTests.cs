using DesktopOps.Core.Remote;
using DesktopOps.Infrastructure.Remote;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Remote;

public sealed class RemoteTargetGuardTests
{
    [Theory]
    [InlineData("localhost")]
    [InlineData(".")]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("localhost.")]
    public void IsLocalTarget_Rejects_Local_Aliases(string host)
        => RemoteTargetGuard.IsLocalTarget(host).Should().BeTrue();

    [Fact]
    public void IsLocalTarget_Rejects_MachineName()
        => RemoteTargetGuard.IsLocalTarget(Environment.MachineName).Should().BeTrue();

    [Fact]
    public void IsLocalTarget_Accepts_Remote_Literal_Ip()
        => RemoteTargetGuard.IsLocalTarget("192.0.2.10").Should().BeFalse();

    [Fact]
    public void EnsureExplicit_Rejects_Empty_Host()
    {
        var act = () => RemoteTargetGuard.EnsureExplicit(new RemoteTarget(" "));
        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    public void EnsureExplicit_Rejects_Invalid_Port(int port)
    {
        var act = () => RemoteTargetGuard.EnsureExplicit(new RemoteTarget("192.0.2.10", port));
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void EnsureExplicit_Rejects_Local_Target()
    {
        var act = () => RemoteTargetGuard.EnsureExplicit(new RemoteTarget("localhost"));
        act.Should().Throw<InvalidOperationException>().WithMessage("*本机*");
    }

    [Fact]
    public void EnsureExplicit_Accepts_Remote_Target()
        => RemoteTargetGuard.EnsureExplicit(new RemoteTarget("192.0.2.10", 5985));
}
