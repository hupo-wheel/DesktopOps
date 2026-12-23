using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Optimization;

public sealed class OptimizeCatalogLoaderTests
{
    private const string Minimal = """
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
    public void Minimal_Catalog_Loads()
    {
        var catalog = OptimizeCatalogLoader.Parse(Minimal, "test.yaml");

        catalog.SchemaVersion.Should().Be(1);
        catalog.Metadata!.Id.Should().Be("test-catalog");
        catalog.Groups.Should().ContainSingle();
        catalog.Groups[0].Items.Should().ContainSingle();
        catalog.Groups[0].Items[0].Operations[0].Kind.Should().Be("regWrite");
    }

    [Fact]
    public void Wrong_SchemaVersion_Is_Rejected()
    {
        ParseFails(Minimal.Replace("schemaVersion: 1", "schemaVersion: 2", StringComparison.Ordinal), "schemaVersion");
    }

    [Fact]
    public void Wrong_Kind_Is_Rejected()
    {
        ParseFails(Minimal.Replace("kind: 'optimize.catalog'", "kind: 'debloat.catalog'", StringComparison.Ordinal), "kind");
    }

    [Fact]
    public void Duplicate_Item_Id_Is_Rejected()
    {
        var text = Minimal + """

                  - id: 'g01-i01'
                    name: '重复条目'
                    kind: 'checkbox'
                    operations:
                      - kind: 'regWrite'
                        hive: 'HKLM'
                        key: 'Software\DesktopOpsTest'
                        name: 'Value2'
                        type: 'REG_DWORD'
                        data: '1'
            """;
        ParseFails(text, "条目 id 重复");
    }

    [Fact]
    public void RegWrite_MaskOperator_Requires_Dword_Hex()
    {
        // DWORD + 1-8 位十六进制掩码合法。
        var valid = Minimal.Replace("data: '1'", "data: '100000'\n            operator: '|'", StringComparison.Ordinal);
        var catalog = OptimizeCatalogLoader.Parse(valid, "test.yaml");
        catalog.Groups[0].Items[0].Operations[0].Operator.Should().Be("|");

        ParseFails(
            Minimal.Replace("data: '1'", "data: '100000'\n            operator: '~'", StringComparison.Ordinal),
            "regWrite.operator");
        ParseFails(
            Minimal.Replace("type: 'REG_DWORD'", "type: 'REG_SZ'", StringComparison.Ordinal)
                .Replace("data: '1'", "data: '100000'\n            operator: '|'", StringComparison.Ordinal),
            "位运算写回仅支持 REG_DWORD");
        ParseFails(
            Minimal.Replace("data: '1'", "data: 'XYZ'\n            operator: '&'", StringComparison.Ordinal),
            "位运算掩码");
    }

    [Fact]
    public void RegCondition_Supports_Mask_And_Prefix_Compare()
    {
        const string masked = """
            schemaVersion: 1
            kind: 'optimize.catalog'
            metadata: { id: 'm', displayName: '掩码', description: '测试' }
            groups:
              - id: 'g01'
                name: '组'
                items:
                  - id: 'g01-i01'
                    name: '条目'
                    kind: 'checkbox'
                    condition:
                      kind: 'reg'
                      hive: 'HKCR'
                      key: 'CLSID\{031E4825-7B94-4dc3-B131-E946B44C8DD5}\ShellFolder'
                      name: 'Attributes'
                      type: 'REG_DWORD'
                      data: '100000'
                      compare: '&'
                    operations:
                      - kind: 'regWrite'
                        hive: 'HKLM'
                        key: 'Software\T'
                        name: 'V'
                        type: 'REG_DWORD'
                        data: '1'
            """;
        var catalog = OptimizeCatalogLoader.Parse(masked, "test.yaml");
        catalog.Groups[0].Items[0].Condition!.Compare.Should().Be("&");

        var prefix = masked.Replace("compare: '&'", "compare: 'N=='", StringComparison.Ordinal)
            .Replace("data: '100000'", "data: '9.'", StringComparison.Ordinal)
            .Replace("type: 'REG_DWORD'", "type: 'REG_SZ'", StringComparison.Ordinal);
        OptimizeCatalogLoader.Parse(prefix, "test.yaml")
            .Groups[0].Items[0].Condition!.Compare.Should().Be("N==");

        ParseFails(masked.Replace("compare: '&'", "compare: '='", StringComparison.Ordinal), "reg.compare");
        ParseFails(
            masked.Replace("type: 'REG_DWORD'", "type: 'REG_SZ'", StringComparison.Ordinal),
            "位掩码比较仅支持 REG_DWORD");
        ParseFails(
            masked.Replace("compare: '&'", "compare: 'N=='", StringComparison.Ordinal)
                .Replace("\n          data: '100000'\n", "\n", StringComparison.Ordinal),
            "N== 比较必须提供 data");
    }

    [Fact]
    public void RegCondition_TypeOnly_Is_KeyKindCheck_But_DataRequiresType()
    {
        const string typeOnly = """
            schemaVersion: 1
            kind: 'optimize.catalog'
            metadata: { id: 'm', displayName: '类型', description: '测试' }
            groups:
              - id: 'g01'
                name: '组'
                items:
                  - id: 'g01-i01'
                    name: '条目'
                    kind: 'checkbox'
                    condition:
                      kind: 'reg'
                      hive: 'HKLM'
                      key: 'Software\T'
                      name: 'V'
                      type: 'REG_DWORD'
                    operations:
                      - kind: 'regWrite'
                        hive: 'HKLM'
                        key: 'Software\T'
                        name: 'V'
                        type: 'REG_DWORD'
                        data: '1'
            """;
        var catalog = OptimizeCatalogLoader.Parse(typeOnly, "test.yaml");
        catalog.Groups[0].Items[0].Condition!.Data.Should().BeNull();

        ParseFails(
            typeOnly.Replace("\n          type: 'REG_DWORD'\n        operations:", "\n        operations:", StringComparison.Ordinal)
                .Replace("\n          name: 'V'\n        operations:", "\n          name: 'V'\n          data: '1'\n        operations:", StringComparison.Ordinal),
            "reg.data 出现时必须提供 reg.type");
    }

    [Fact]
    public void Real_Dismpp_Catalog_Loads_And_Covers_Mask_And_Prefix()
    {
        var path = FindCatalog();
        var catalog = OptimizeCatalogLoader.Parse(File.ReadAllText(path), Path.GetFileName(path));

        catalog.Groups.Should().HaveCount(21);
        var items = catalog.AllItems().ToList();
        items.Count.Should().BeGreaterThan(150);
        items.SelectMany(item => item.Operations)
            .Should().Contain(operation => operation.Operator == "|");
        items.Where(item => item.Condition is not null)
            .Select(item => item.Condition!)
            .Flatten()
            .Should().Contain(condition => condition.Compare == "N==");
    }

    [Fact]
    public void Command_Operation_Validates_Allowlist_And_Length()
    {
        var valid = Minimal.Replace(
            "          - kind: 'regWrite'\n            hive: 'HKLM'\n            key: 'Software\\DesktopOpsTest'\n            name: 'Value'\n            type: 'REG_DWORD'\n            data: '1'",
            "          - kind: 'command'\n            command: 'powercfg -h off'",
            StringComparison.Ordinal);
        OptimizeCatalogLoader.Parse(valid, "test.yaml")
            .Groups[0].Items[0].Operations[0].Command.Should().Be("powercfg -h off");

        ParseFails(
            valid.Replace("powercfg -h off", "powershell -Command Remove-Item", StringComparison.Ordinal),
            "不在允许清单");
        ParseFails(
            valid.Replace("powercfg -h off", "   ", StringComparison.Ordinal),
            "command.command 不能为空");
        ParseFails(
            valid.Replace("powercfg -h off", "powercfg " + new string('x', 600), StringComparison.Ordinal),
            "超长");
    }

    [Fact]
    public void LoadDirectory_Loads_All_And_Rejects_Duplicates()
    {
        var dir = Directory.CreateTempSubdirectory("opt-manifests-");
        try
        {
            File.WriteAllText(
                Path.Combine(dir.FullName, "a.yaml"),
                Minimal.Replace("id: 'test-catalog'", "id: 'cat-a'", StringComparison.Ordinal));
            var catalogs = OptimizeCatalogLoader.LoadDirectory(dir.FullName);
            catalogs.Should().ContainSingle();
            catalogs[0].Metadata!.Id.Should().Be("cat-a");

            File.WriteAllText(
                Path.Combine(dir.FullName, "b.yaml"),
                Minimal.Replace("id: 'test-catalog'", "id: 'cat-b'", StringComparison.Ordinal)
                    .Replace("id: 'g01'", "id: 'b01'", StringComparison.Ordinal));
            FluentActions.Invoking(() => OptimizeCatalogLoader.LoadDirectory(dir.FullName))
                .Should().Throw<OptimizeCatalogException>().WithMessage("*条目 id 与其他清单重复*");
        }
        finally
        {
            dir.Delete(true);
        }

        FluentActions.Invoking(() => OptimizeCatalogLoader.LoadDirectory(
                Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))))
            .Should().Throw<OptimizeCatalogException>().WithMessage("*清单目录不存在*");
    }

    [Fact]
    public void Command_Operation_Supports_Double_Quoted_Arguments()
    {
        const string yaml = """
            schemaVersion: 1
            kind: 'optimize.catalog'
            metadata: { id: 'cmd2', displayName: '命令', description: '引号参数测试' }
            groups:
              - id: 'g01'
                name: '组'
                items:
                  - id: 'g01-i01'
                    name: 'UCPD'
                    kind: 'checkbox'
                    operations:
                      - kind: 'command'
                        command: 'schtasks /change /disable /tn "\Microsoft\Windows\AppxDeploymentClient\UCPD velocity"'
            """;
        var catalog = OptimizeCatalogLoader.Parse(yaml, "test.yaml");
        var command = catalog.Groups[0].Items[0].Operations[0].Command!;

        OptimizeCatalogLoader.SplitCommand(command).Should().Equal(
            "schtasks",
            "/change",
            "/disable",
            "/tn",
            @"\Microsoft\Windows\AppxDeploymentClient\UCPD velocity");
        ParseFails(
            yaml.Replace("UCPD velocity\"'", "UCPD velocity'", StringComparison.Ordinal),
            "双引号必须成对");
    }

    [Fact]
    public void RegBitSet_Operation_Validates_Fields()
    {
        const string yaml = """
            schemaVersion: 1
            kind: 'optimize.catalog'
            metadata: { id: 'bit', displayName: '位写', description: '二进制位测试' }
            groups:
              - id: 'g01'
                name: '组'
                items:
                  - id: 'g01-i01'
                    name: '自动隐藏任务栏'
                    kind: 'checkbox'
                    operations:
                      - kind: 'regBitSet'
                        hive: 'HKCU'
                        key: 'Software\Microsoft\Windows\CurrentVersion\Explorer\StuckRects3'
                        name: 'Settings'
                        byteIndex: 8
                        bit: 0
                        enabled: true
            """;
        var operation = OptimizeCatalogLoader.Parse(yaml, "test.yaml")
            .Groups[0].Items[0].Operations[0];
        operation.ByteIndex.Should().Be(8);
        operation.Bit.Should().Be(0);
        operation.Enabled.Should().BeTrue();

        ParseFails(yaml.Replace("bit: 0", "bit: 8", StringComparison.Ordinal), "regBitSet.bit");
        ParseFails(yaml.Replace("byteIndex: 8", "byteIndex: -1", StringComparison.Ordinal), "regBitSet.byteIndex");
        ParseFails(yaml.Replace("enabled: true", string.Empty, StringComparison.Ordinal), "regBitSet.enabled");
    }

    [Fact]
    public void OkExitCodes_Are_Validated_For_Command_Only()
    {
        var commandYaml = Minimal.Replace("kind: 'regWrite'", "kind: 'command'")
            .Replace("hive: 'HKLM'", "command: 'dism /online /enable-feature /featurename:SMB1Protocol /norestart'")
            .Replace("key: 'Software\\DesktopOpsTest'", string.Empty)
            .Replace("name: 'Value'", string.Empty)
            .Replace("type: 'REG_DWORD'", string.Empty)
            .Replace("data: '1'", "okExitCodes: [0, 3010]");

        var catalog = OptimizeCatalogLoader.Parse(commandYaml, "cmd.yaml");
        catalog.Groups[0].Items[0].Operations[0].OkExitCodes.Should().Equal(0, 3010);

        ParseFails(commandYaml.Replace("[0, 3010]", "[]"), "不能为空");
        ParseFails(commandYaml.Replace("[0, 3010]", "[-1]"), "0-65535");
        ParseFails(commandYaml.Replace("[0, 3010]", "[70000]"), "0-65535");
        ParseFails(commandYaml.Replace("kind: 'command'", "kind: 'regWrite'")
            .Replace("command: 'dism /online /enable-feature /featurename:SMB1Protocol /norestart'", "hive: 'HKLM'"),
            "okExitCodes 仅可用于 command");
    }

    [Fact]
    public void Real_Manifests_Include_Win11Easy_Catalog()
    {
        var directory = Path.GetDirectoryName(FindCatalog())!;
        var catalogs = OptimizeCatalogLoader.LoadDirectory(directory);

        var easy = catalogs.Single(catalog => catalog.Metadata!.Id == "win11-easy-optimize");
        easy.Groups.Should().HaveCount(8);
        easy.AllItems().Should().HaveCount(27);
        easy.AllItems().Should().OnlyContain(item => item.Id!.StartsWith("we-", StringComparison.Ordinal));
        easy.AllItems().SelectMany(item => item.Operations.Concat(item.Options.SelectMany(option => option.Operations)))
            .Should().Contain(operation => operation.Kind == "regBitSet");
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

    private static void ParseFails(string text, string messagePart)
        => FluentActions.Invoking(() => OptimizeCatalogLoader.Parse(text, "test.yaml"))
            .Should().Throw<OptimizeCatalogException>()
            .WithMessage("*" + messagePart + "*");
}

internal static class OptimizeConditionTestExtensions
{
    internal static IEnumerable<OptimizeCondition> Flatten(this IEnumerable<OptimizeCondition> roots)
    {
        foreach (var condition in roots)
        {
            yield return condition;
            foreach (var child in condition.Children.Flatten())
            {
                yield return child;
            }
        }
    }
}
