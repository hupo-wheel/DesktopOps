using DesktopOps.Core.Registry;
using DesktopOps.Infrastructure.Manifests;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Manifests;

public sealed class RegistryManifestStoreTests
{
    private const string ValidManifest = """
        {
          "version": 1,
          "items": [
            { "id": "bypass-nro", "enabled": true, "description": "desc", "risk": "Low",
              "hive": "SOFTWARE", "key": "Microsoft\\Windows\\CurrentVersion\\OOBE",
              "valueName": "BypassNRO", "valueType": "REG_DWORD", "valueData": "1" }
          ]
        }
        """;

    [Fact]
    public void Missing_Directory_Returns_Empty_List()
    {
        using var workspace = new TestWorkspace();

        new RegistryManifestStore(Path.Combine(workspace.Root, "missing"))
            .LoadAll().Should().BeEmpty();
    }

    [Fact]
    public void Loads_Valid_Items_From_All_Files()
    {
        using var workspace = new TestWorkspace();
        var directory = workspace.CreateDirectory("registry");
        File.WriteAllText(Path.Combine(directory, "default.json"), ValidManifest);
        File.WriteAllText(
            Path.Combine(directory, "extra.json"),
            """
            { "version": 1, "items": [
                { "id": "second", "hive": "SYSTEM", "key": "Setup\\Status",
                  "valueName": "Flag", "valueType": "REG_SZ", "valueData": "yes" } ] }
            """);

        var items = new RegistryManifestStore(directory).LoadAll();

        items.Should().HaveCount(2);
        items[0].Id.Should().Be("bypass-nro");
        items[0].Enabled.Should().BeTrue();
        items[0].ValueType.Should().Be(RegistryValueTypes.Dword);
        items[1].Enabled.Should().BeTrue();
    }

    [Fact]
    public void Invalid_Item_Is_Skipped()
    {
        using var workspace = new TestWorkspace();
        var directory = workspace.CreateDirectory("registry");
        File.WriteAllText(
            Path.Combine(directory, "mixed.json"),
            """
            { "version": 1, "items": [
                { "id": "bad", "hive": "HKLM", "key": "Setup", "valueName": "V",
                  "valueType": "REG_SZ", "valueData": "x" },
                { "id": "good", "hive": "SOFTWARE", "key": "Vendor\\App", "valueName": "V",
                  "valueType": "REG_SZ", "valueData": "x" } ] }
            """);

        var items = new RegistryManifestStore(directory).LoadAll();

        items.Should().ContainSingle();
        items[0].Id.Should().Be("good");
    }

    [Fact]
    public void Corrupt_File_Does_Not_Break_Other_Files()
    {
        using var workspace = new TestWorkspace();
        var directory = workspace.CreateDirectory("registry");
        File.WriteAllText(Path.Combine(directory, "bad.json"), "{ broken");
        File.WriteAllText(Path.Combine(directory, "good.json"), ValidManifest);

        new RegistryManifestStore(directory).LoadAll().Should().ContainSingle();
    }
}
