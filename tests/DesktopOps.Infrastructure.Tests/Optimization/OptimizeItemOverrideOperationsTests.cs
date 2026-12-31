using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Optimization;

public sealed class OptimizeItemOverrideOperationsTests
{
    private const string MinimalCatalog = """
        schemaVersion: 1
        kind: 'optimize.catalog'
        metadata:
          id: 'test-catalog'
          displayName: '测试清单'
          description: '仅用于单元测试'
        groups:
          - id: 'g01'
            name: '测试分组'
            items:
              - id: 'g01-i01'
                name: '测试条目'
                kind: 'checkbox'
                operations:
                  - kind: 'regWrite'
                    hive: 'HKLM'
                    key: 'Software\DesktopOpsTest'
                    name: 'Value'
                    type: 'REG_DWORD'
                    data: '1'
        """;

    [Fact]
    public void LoadDirectory_Applies_Operations_And_Note_Override()
    {
        using var workspace = new TempCatalogWorkspace();
        workspace.WriteOverrides("""
            schemaVersion: 1
            kind: 'optimize.item-overrides'
            entries:
              - id: 'g01-i01'
                note: '覆盖备注'
                operations:
                  - kind: 'regDelete'
                    hive: 'HKLM'
                    key: 'Software\DesktopOpsTest'
                    name: 'Value'
            """);

        var catalog = OptimizeCatalogLoader.LoadDirectory(workspace.Root).Single();
        var item = catalog.AllItems().Single();
        item.Note.Should().Be("覆盖备注");
        item.Operations.Should().ContainSingle();
        item.Operations[0].Kind.Should().Be("regDelete");

        var singleFile = OptimizeCatalogLoader.Load(Path.Combine(workspace.Root, "dismpp-catalog.yaml"));
        singleFile.AllItems().Single().Operations[0].Kind.Should().Be("regWrite");
    }

    [Fact]
    public void LoadDirectory_Without_Override_File_Loads_Original_Operations()
    {
        using var workspace = new TempCatalogWorkspace();

        var item = OptimizeCatalogLoader.LoadDirectory(workspace.Root).Single().AllItems().Single();
        item.Operations[0].Kind.Should().Be("regWrite");
    }

    [Fact]
    public void LoadDirectory_Rejects_Invalid_AssetWrite_Path_In_Override()
    {
        using var workspace = new TempCatalogWorkspace();
        workspace.WriteOverrides("""
            schemaVersion: 1
            kind: 'optimize.item-overrides'
            entries:
              - id: 'g01-i01'
                operations:
                  - kind: 'assetWrite'
                    asset: 'blank.ico'
                    path: '%systemroot%\Evil.ico'
            """);

        FluentActions.Invoking(() => OptimizeCatalogLoader.LoadDirectory(workspace.Root))
            .Should().Throw<OptimizeCatalogException>();
    }

    [Fact]
    public void LoadDirectory_Rejects_Shell_Icon_Reference_Without_Preceding_AssetWrite_In_Override()
    {
        using var workspace = new TempCatalogWorkspace();
        workspace.WriteOverrides("""
            schemaVersion: 1
            kind: 'optimize.item-overrides'
            entries:
              - id: 'g01-i01'
                operations:
                  - kind: 'regWrite'
                    hive: 'HKLM'
                    key: 'SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons'
                    name: '179'
                    type: 'REG_EXPAND_SZ'
                    data: '%systemroot%\BlankOverlay.ico'
            """);

        FluentActions.Invoking(() => OptimizeCatalogLoader.LoadDirectory(workspace.Root))
            .Should().Throw<OptimizeCatalogException>();
    }

    private sealed class TempCatalogWorkspace : IDisposable
    {
        public string Root { get; } = Path.Combine(
            Path.GetTempPath(), "desktopops-override-" + Guid.NewGuid().ToString("N"));

        public TempCatalogWorkspace()
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "dismpp-catalog.yaml"), MinimalCatalog);
        }

        public void WriteOverrides(string yaml)
        {
            var directory = Path.Combine(Root, "overrides");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "item-overrides.yaml"), yaml);
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
