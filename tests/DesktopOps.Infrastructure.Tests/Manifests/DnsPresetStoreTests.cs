using DesktopOps.Core.Network;
using DesktopOps.Infrastructure.Manifests;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Manifests;

public sealed class DnsPresetStoreTests
{
    private const string ValidManifest = """
        {
          "version": 1,
          "presets": [
            { "id": "dhcp", "displayName": "DHCP", "description": "auto", "mode": "automatic" },
            { "id": "aliyun", "displayName": "Aliyun", "description": "dns", "mode": "static", "primary": "223.5.5.5", "secondary": "223.6.6.6" }
          ]
        }
        """;

    public static TheoryData<string> InvalidManifests { get; } = new()
    {
        """{ "version": 1, "presets": [] }""",
        """
        { "version": 1, "presets": [
            { "id": "x", "displayName": "X", "mode": "automatic" },
            { "id": "x", "displayName": "Y", "mode": "automatic" } ] }
        """,
        """
        { "version": 1, "presets": [
            { "id": "a", "displayName": "A", "mode": "automatic", "primary": "223.5.5.5" } ] }
        """,
        """
        { "version": 1, "presets": [
            { "id": "s", "displayName": "S", "mode": "static" } ] }
        """,
        """
        { "version": 1, "presets": [
            { "id": "s", "displayName": "S", "mode": "static", "primary": "not-an-ip" } ] }
        """,
        """
        { "version": 1, "presets": [
            { "id": "s", "displayName": "S", "mode": "manual", "primary": "223.5.5.5" } ] }
        """
    };

    [Fact]
    public void Loads_Valid_Presets()
    {
        using var workspace = new TestWorkspace();
        var store = new DnsPresetStore(workspace.CreateFile("dns-presets.json", ValidManifest));

        var presets = store.GetPresets();

        presets.Should().HaveCount(2);
        presets[0].Mode.Should().Be(DnsPresetMode.Automatic);
        presets[0].WritesServers.Should().BeFalse();
        presets[1].Id.Should().Be("aliyun");
        presets[1].WritesServers.Should().BeTrue();
        presets[1].Secondary.Should().Be("223.6.6.6");
    }

    [Fact]
    public void Missing_Manifest_Returns_Empty_List()
    {
        using var workspace = new TestWorkspace();

        new DnsPresetStore(Path.Combine(workspace.Root, "missing.json"))
            .GetPresets().Should().BeEmpty();
    }

    [Fact]
    public void Corrupt_Json_Returns_Empty_List()
    {
        using var workspace = new TestWorkspace();
        var store = new DnsPresetStore(workspace.CreateFile("dns-presets.json", "{ broken"));

        store.GetPresets().Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(InvalidManifests))]
    public void Invalid_Manifest_Returns_Empty_List(string json)
    {
        using var workspace = new TestWorkspace();
        var store = new DnsPresetStore(workspace.CreateFile("dns-presets.json", json));

        store.GetPresets().Should().BeEmpty();
    }
}
