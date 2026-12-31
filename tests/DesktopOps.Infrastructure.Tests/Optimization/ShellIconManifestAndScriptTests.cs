using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Optimization;

public sealed class ShellIconManifestAndScriptTests
{
    private const string CatalogWithAsset = """
        schemaVersion: 1
        kind: 'optimize.catalog'
        metadata: { id: 'icons', displayName: '图标', description: '图标测试' }
        groups:
          - id: 'g01'
            name: '图标组'
            items:
              - id: 'g01-i01'
                name: '空白图标'
                kind: 'checkbox'
                operations:
                  - kind: 'assetWrite'
                    asset: 'blank.ico'
                    path: '%systemroot%\BlankOverlay.ico'
                  - kind: 'regWrite'
                    hive: 'HKLM'
                    key: 'SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons'
                    name: '179'
                    type: 'REG_EXPAND_SZ'
                    data: '%systemroot%\BlankOverlay.ico'
        """;

    private const string DeferredGuard =
        "if (-not (Ensure-OptBlankIcon)) { Opt-Log 'BlankOverlay.ico ensure deferred; startup repair will retry' }";

    [Fact]
    public void Loader_Accepts_AssetWrite_Before_Shell_Icon_Reference()
    {
        var catalog = OptimizeCatalogLoader.Parse(CatalogWithAsset, "icons.yaml");

        var operations = catalog.Groups[0].Items[0].Operations;
        operations[0].Kind.Should().Be("assetWrite");
        operations[0].Asset.Should().Be("blank.ico");
        operations[0].Path.Should().Be("%systemroot%\\BlankOverlay.ico");
    }

    [Fact]
    public void Loader_Rejects_Dangling_Shell_Icon_Reference_Without_AssetWrite()
    {
        var missing = CatalogWithAsset.Replace("""
                          - kind: 'assetWrite'
                            asset: 'blank.ico'
                            path: '%systemroot%\BlankOverlay.ico'
                """, string.Empty, StringComparison.Ordinal);

        FluentActions.Invoking(() => OptimizeCatalogLoader.Parse(missing, "icons.yaml"))
            .Should().Throw<OptimizeCatalogException>()
            .WithMessage("*assetWrite blank.ico*");
    }

    [Fact]
    public void Loader_Rejects_AssetWrite_After_Reference_And_Invalid_Asset_Name()
    {
        var reordered = """
            schemaVersion: 1
            kind: 'optimize.catalog'
            metadata: { id: 'icons', displayName: '图标', description: '图标测试' }
            groups:
              - id: 'g01'
                name: '图标组'
                items:
                  - id: 'g01-i01'
                    name: '空白图标'
                    kind: 'checkbox'
                    operations:
                      - kind: 'regWrite'
                        hive: 'HKLM'
                        key: 'SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons'
                        name: '77'
                        type: 'REG_EXPAND_SZ'
                        data: '%systemroot%\BlankOverlay.ico'
                      - kind: 'assetWrite'
                        asset: 'blank.ico'
                        path: '%systemroot%\BlankOverlay.ico'
            """;
        FluentActions.Invoking(() => OptimizeCatalogLoader.Parse(reordered, "icons.yaml"))
            .Should().Throw<OptimizeCatalogException>();

        var badAsset = CatalogWithAsset.Replace("asset: 'blank.ico'", "asset: 'other.ico'", StringComparison.Ordinal);
        FluentActions.Invoking(() => OptimizeCatalogLoader.Parse(badAsset, "icons.yaml"))
            .Should().Throw<OptimizeCatalogException>()
            .WithMessage("*blank.ico*");
    }

    [Fact]
    public void Script_Embeds_Icon_Guard_And_Does_Not_Kill_Explorer()
    {
        var catalog = OptimizeCatalogLoader.Parse(CatalogWithAsset, "icons.yaml");
        var script = OptimizeScriptBuilder.BuildScript(
            catalog,
            new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] },
            "icons");

        script.Should()
            .Contain("function Ensure-OptBlankIcon")
            .And.Contain("BlankOverlay.ico")
            .And.Contain(DeferredGuard)
            .And.NotContain("throw 'Blank.ico asset write failed'")
            .And.Contain("-ClearIconCache")
            .And.Contain("-show")
            .And.Contain("SHChangeNotify")
            .And.NotContain("__BLANK_ICON_B64__")
            .And.NotContain("Stop-Process -Name explorer");
        var assetIndex = script.IndexOf("g01-i01", StringComparison.Ordinal);
        var regIndex = script.IndexOf("Shell Icons", StringComparison.Ordinal);
        assetIndex.Should().BeGreaterThanOrEqualTo(0);
        regIndex.Should().BeGreaterThan(assetIndex);
    }

    [Fact]
    public void Script_Shell_Icon_RegWrite_Is_Guarded_When_No_AssetWrite_Operation()
    {
        const string singleReg = """
            schemaVersion: 1
            kind: 'optimize.catalog'
            metadata: { id: 'icons', displayName: '图标', description: '图标测试' }
            groups:
              - id: 'g01'
                name: '图标组'
                items:
                  - id: 'g01-i01'
                    name: '空白图标'
                    kind: 'checkbox'
                    operations:
                      - kind: 'regWrite'
                        hive: 'HKLM'
                        key: 'SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons'
                        name: '179'
                        type: 'REG_EXPAND_SZ'
                        data: '%systemroot%\BlankOverlay.ico'
            """;
        FluentActions.Invoking(() => OptimizeCatalogLoader.Parse(singleReg, "icons.yaml"))
            .Should().Throw<OptimizeCatalogException>();
        var catalog = new OptimizeCatalog
        {
            SchemaVersion = 1,
            Metadata = new OptimizeCatalogMetadata { Id = "icons", DisplayName = "图标", Description = "图标测试" },
            Groups =
            [
                new OptimizeGroup
                {
                    Id = "g01",
                    Name = "图标组",
                    Items =
                    [
                        new OptimizeItem
                        {
                            Id = "g01-i01",
                            Name = "空白图标",
                            Kind = "checkbox",
                            Operations =
                            [
                                new OptimizeOperation
                                {
                                    Kind = "regWrite",
                                    Hive = "HKLM",
                                    Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons",
                                    Name = "179",
                                    Type = "REG_EXPAND_SZ",
                                    Data = "%systemroot%\\BlankOverlay.ico"
                                }
                            ]
                        }
                    ]
                }
            ]
        };
        var script = OptimizeScriptBuilder.BuildScript(
            catalog,
            new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] },
            "icons");

        script.Should().Contain(DeferredGuard);
    }

    [Fact]
    public void Default_Manifest_Overrides_Apply_Expected_Actions_For_Bug1_Items()
    {
        var path = FindCatalog();
        var catalogs = OptimizeCatalogLoader.LoadDirectory(Path.GetDirectoryName(path)!);
        var items = catalogs.SelectMany(catalog => catalog.AllItems()).ToList();

        var arrow = items.Single(candidate => candidate.Id == "g05-i04");
        arrow.Operations.Should().Contain(op => op.Kind == "regDelete" && op.Name == "IsShortcut");
        arrow.Operations.Should().Contain(op => op.Kind == "regDelete" && op.Name == "29");
        arrow.Operations.Should().NotContain(op => op.Kind == "assetWrite");

        var shield = items.Single(candidate => candidate.Id == "g05-i05");
        shield.Operations.Should().Contain(op => op.Kind == "regWrite" && op.Name == "EnableLUA" && op.Data == "0");
        shield.Operations.Should().Contain(op => op.Kind == "regDelete" && op.Name == "77");
        shield.Operations.Should().NotContain(op => op.Kind == "assetWrite");

        var ntfs = items.Single(candidate => candidate.Id == "g05-i06");
        ntfs.Operations[0].Kind.Should().Be("assetWrite");
        ntfs.Operations[0].Path.Should().Be("%systemroot%\\BlankOverlay.ico");
        ntfs.Operations[1].Kind.Should().Be("regWrite");
        ntfs.Operations[1].Name.Should().Be("179");
    }

    private static string FindCatalog()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "optimize", "dismpp-catalog.yaml");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/optimize/dismpp-catalog.yaml。");
    }
}
