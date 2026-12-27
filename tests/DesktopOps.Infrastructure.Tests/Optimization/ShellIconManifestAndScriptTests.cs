using System.Globalization;
using System.Text;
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
                    path: '%systemroot%\Blank.ico'
                  - kind: 'regWrite'
                    hive: 'HKLM'
                    key: 'SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons'
                    name: '29'
                    type: 'REG_SZ'
                    data: '%systemroot%\Blank.ico'
        """;

    [Fact]
    public void Loader_Accepts_AssetWrite_Before_Shell_Icon_Reference()
    {
        var catalog = OptimizeCatalogLoader.Parse(CatalogWithAsset, "icons.yaml");

        var operations = catalog.Groups[0].Items[0].Operations;
        operations[0].Kind.Should().Be("assetWrite");
        operations[0].Asset.Should().Be("blank.ico");
        operations[0].Path.Should().Be("%systemroot%\\Blank.ico");
    }

    [Fact]
    public void Loader_Rejects_Dangling_Shell_Icon_Reference_Without_AssetWrite()
    {
        var missing = CatalogWithAsset.Replace("""
                          - kind: 'assetWrite'
                            asset: 'blank.ico'
                            path: '%systemroot%\Blank.ico'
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
                        type: 'REG_SZ'
                        data: '%systemroot%\Blank.ico'
                      - kind: 'assetWrite'
                        asset: 'blank.ico'
                        path: '%systemroot%\Blank.ico'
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
            .And.Contain("if (-not (Ensure-OptBlankIcon)) { throw 'Blank.ico asset write failed' }")
            .And.Contain("SHChangeNotify")
            .And.Contain("ie4uinit.exe")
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
                        type: 'REG_SZ'
                        data: '%systemroot%\Blank.ico'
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
                                    Type = "REG_SZ",
                                    Data = "%systemroot%\\Blank.ico"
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

        script.Should().Contain("if (-not (Ensure-OptBlankIcon)) { throw 'Blank.ico asset write failed' }");
    }

    [Fact]
    public void Default_Manifest_Contains_AssetWrite_Before_Shell_Icon_References()
    {
        var path = FindCatalog();
        var catalog = OptimizeCatalogLoader.Load(path);

        foreach (var id in new[] { "g05-i04", "g05-i05", "g05-i06" })
        {
            var item = catalog.AllItems().Single(candidate => candidate.Id == id);
            item.Operations.Should().NotBeEmpty();
            item.Operations[0].Kind.Should().Be("assetWrite");
            item.Operations[0].Asset.Should().Be("blank.ico");
            item.Operations[0].Path.Should().Be("%systemroot%\\Blank.ico");
        }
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
