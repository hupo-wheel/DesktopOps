using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Optimization;

public sealed class OptimizeGpoMapTests
{
    private const string CatalogFixture = """
        schemaVersion: 1
        kind: 'optimize.catalog'
        metadata: { id: 'fixture-gpo', displayName: '夹具', description: '测试夹具' }
        groups:
          - id: 'g01'
            name: '测试组'
            items:
              - id: 'g01-i01'
                name: '游戏录制'
                kind: 'checkbox'
                operations:
                  - kind: 'regWrite'
                    hive: 'HKCU'
                    key: 'Software\DesktopOpsTest\GameDVR'
                    name: 'AppCaptureEnabled'
                    type: 'REG_DWORD'
                    data: '0x00000000'
                  - kind: 'regWrite'
                    hive: 'HKCU'
                    key: 'System\GameConfigStore'
                    name: 'GameDVR_Enabled'
                    type: 'REG_DWORD'
                    data: '0'
              - id: 'g01-i02'
                name: '不匹配条目'
                kind: 'checkbox'
                operations:
                  - kind: 'regWrite'
                    hive: 'HKCU'
                    key: 'Software\DesktopOpsTest\GameDVR'
                    name: 'AppCaptureEnabled'
                    type: 'REG_DWORD'
                    data: '1'
        """;

    private const string MapFixture = """
        schemaVersion: 1
        kind: 'optimize.gpo-equivalents'
        entries:
          - id: 'gpo:gamedvr-capture'
            description: '游戏录制：AppCaptureEnabled → AllowGameDVR'
            gpedit: '计算机配置 → 管理模板 → 测试路径'
            policyNote: '机器级策略'
            mode: 'replace'
            match:
              hive: 'HKCU'
              key: 'Software\DesktopOpsTest\GameDVR'
              name: 'AppCaptureEnabled'
              type: 'REG_DWORD'
              data: '0'
            policy:
              hive: 'HKLM'
              key: 'Software\Policies\DesktopOpsTest'
              name: 'AllowGameDVR'
              type: 'REG_DWORD'
              data: '0'
          - id: 'gpo:gamedvr-sibling'
            description: '游戏录制：GameDVR_Enabled → AllowGameDVR'
            gpedit: '计算机配置 → 管理模板 → 测试路径'
            mode: 'replace'
            match:
              hive: 'HKCU'
              key: 'System\GameConfigStore'
              name: 'GameDVR_Enabled'
              type: 'REG_DWORD'
              data: '0'
            policy:
              hive: 'HKLM'
              key: 'Software\Policies\DesktopOpsTest'
              name: 'AllowGameDVR'
              type: 'REG_DWORD'
              data: '0'
        """;

    private static OptimizeCatalog LoadCatalog() => OptimizeCatalogLoader.Parse(CatalogFixture, "catalog.yaml");

    private static OptimizeGpoMap LoadMap() => OptimizeGpoMap.Parse(MapFixture, "gpo.yaml");

    [Fact]
    public void Resolve_Replaces_Sibling_Writes_With_Single_Policy_Write()
    {
        var catalog = LoadCatalog();
        var item = catalog.AllItems().Single(candidate => candidate.Id == "g01-i01");

        var resolution = LoadMap().Resolve(item.Operations);

        resolution.AppliedEntries.Should().HaveCount(2);
        resolution.EffectiveOperations.Should().ContainSingle();
        var policy = resolution.EffectiveOperations[0];
        policy.Hive.Should().Be("HKLM");
        policy.Key.Should().Be(@"Software\Policies\DesktopOpsTest");
        policy.Name.Should().Be("AllowGameDVR");
        policy.Data.Should().Be("0");
        resolution.MappedPolicies.Should().ContainKey(policy);
    }

    [Fact]
    public void Resolve_Matches_Numeric_Data_And_Ignores_Other_Values()
    {
        var catalog = LoadCatalog();
        var map = LoadMap();

        var matched = map.Resolve(catalog.AllItems().Single(item => item.Id == "g01-i01").Operations);
        var unmatched = map.Resolve(catalog.AllItems().Single(item => item.Id == "g01-i02").Operations);

        matched.AppliedEntries.Should().NotBeEmpty();
        unmatched.AppliedEntries.Should().BeEmpty();
        unmatched.EffectiveOperations.Should().ContainSingle()
            .Which.Data.Should().Be("1");
    }

    [Fact]
    public void BuildScript_With_Map_Emits_Policy_Write_And_Gpo_Log()
    {
        var selection = new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] };

        var script = OptimizeScriptBuilder.BuildScript([LoadCatalog()], selection, "unit", LoadMap());

        script.Should().Contain(@"'Software\Policies\DesktopOpsTest'");
        script.Should().Contain("'AllowGameDVR'");
        script.Should().NotContain("'AppCaptureEnabled'");
        script.Should().NotContain("'GameDVR_Enabled'");
        script.Should().Contain("# gpo: gpo:gamedvr-capture");
        script.Should().Contain("g01-i01 gpo=gpo:gamedvr-capture");
    }

    [Fact]
    public void BuildScript_Without_Map_Keeps_Legacy_Writes()
    {
        var selection = new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] };

        var script = OptimizeScriptBuilder.BuildScript(LoadCatalog(), selection, "unit");

        script.Should().Contain("'AppCaptureEnabled'");
        script.Should().Contain("'GameDVR_Enabled'");
        script.Should().NotContain("'AllowGameDVR'");
    }

    [Fact]
    public void Parse_Rejects_Wrong_Kind_Or_Mode()
    {
        FluentActions.Invoking(() => OptimizeGpoMap.Parse(
                "schemaVersion: 1\nkind: 'optimize.catalog'\nentries: []",
                "gpo.yaml"))
            .Should().Throw<OptimizeCatalogException>().WithMessage("*kind*");

        var wrongMode = MapFixture.Replace("mode: 'replace'", "mode: 'append'", StringComparison.Ordinal);
        FluentActions.Invoking(() => OptimizeGpoMap.Parse(wrongMode, "gpo.yaml"))
            .Should().Throw<OptimizeCatalogException>().WithMessage("*mode*");
    }

    [Fact]
    public void Real_Mapping_File_Covers_Real_Catalogs()
    {
        var path = FindGpoFile();
        var map = OptimizeGpoMap.Load(path);

        map.Entries.Should().NotBeEmpty();
        map.Entries.Should().OnlyContain(entry => !string.IsNullOrWhiteSpace(entry.Gpedit));

        var catalogs = OptimizeCatalogLoader.LoadDirectory(Path.GetDirectoryName(Path.GetDirectoryName(path))!);
        var applied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in catalogs.SelectMany(catalog => catalog.AllItems())
                     .SelectMany(item => item.Operations
                         .Concat(item.Options.SelectMany(option => option.Operations))))
        {
            var entry = map.FindEntry(operation);
            if (entry is not null)
            {
                applied.Add(entry.Id!);
            }
        }

        // 手工映射若因清单更新而失效（匹配不到任何真实操作），必须让测试失败。
        applied.Should().BeEquivalentTo(map.Entries.Select(entry => entry.Id));
    }

    private static string FindGpoFile()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(
                directory.FullName, "manifests", "optimize", "gpo", "gpo-equivalents.yaml");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/optimize/gpo/gpo-equivalents.yaml。");
    }
}
