using DesktopOps.Infrastructure.Pe;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Pe;

public sealed class PePayloadLocatorTests
{
    [Fact]
    public void Resolve_Prefers_Explicit_Custom_Directory()
    {
        using var workspace = new TestWorkspace();
        var custom = workspace.CreateDirectory("custom");
        workspace.CreateFile("custom/DesktopOps.Cli.exe", "cli");

        var result = PePayloadLocator.Resolve(custom, workspace.Root, requirePayload: true);

        result.Directory.Should().Be(custom);
        result.Error.Should().BeNull();
        result.IsBundled.Should().BeFalse();
    }

    [Fact]
    public void Resolve_Rejects_Custom_Directory_Without_Cli()
    {
        using var workspace = new TestWorkspace();
        var custom = workspace.CreateDirectory("custom");

        var result = PePayloadLocator.Resolve(custom, workspace.Root, requirePayload: true);

        result.Directory.Should().BeNull();
        result.Error.Should().Contain("DesktopOps.Cli.exe");
    }

    [Fact]
    public void Resolve_Falls_Back_To_Bundled_Payload()
    {
        using var workspace = new TestWorkspace();
        var bundled = workspace.CreateDirectory("payload");
        workspace.CreateFile("payload/DesktopOps.Cli.exe", "cli");

        var result = PePayloadLocator.Resolve(" ", workspace.Root, requirePayload: true);

        result.Directory.Should().Be(bundled);
        result.Error.Should().BeNull();
        result.IsBundled.Should().BeTrue();
    }

    [Fact]
    public void Resolve_Falls_Back_To_Base_Directory()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateFile("DesktopOps.Cli.exe", "cli");

        var result = PePayloadLocator.Resolve(null, workspace.Root, requirePayload: true);

        result.Directory.Should().Be(workspace.Root);
        result.Error.Should().BeNull();
        result.IsBundled.Should().BeTrue();
    }

    [Fact]
    public void Resolve_Fails_When_Payload_Required_But_Missing()
    {
        using var workspace = new TestWorkspace();

        var result = PePayloadLocator.Resolve(null, workspace.Root, requirePayload: true);

        result.Directory.Should().BeNull();
        result.Error.Should().Contain("DesktopOps.Cli.exe");
    }

    [Fact]
    public void Resolve_Allows_Missing_Payload_For_Probe_Mode()
    {
        using var workspace = new TestWorkspace();

        var result = PePayloadLocator.Resolve(null, workspace.Root, requirePayload: false);

        result.Directory.Should().BeNull();
        result.Error.Should().BeNull();
    }
}
