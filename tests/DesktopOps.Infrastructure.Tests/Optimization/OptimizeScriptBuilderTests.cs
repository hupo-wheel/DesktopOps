using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Optimization;

public sealed class OptimizeScriptBuilderTests
{
    private const string EncodedPrefix =
        "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand ";

    private const string Fixture = """
        schemaVersion: 1
        kind: 'optimize.catalog'
        metadata: { id: 'fixture', displayName: '夹具', description: '测试夹具' }
        groups:
          - id: 'g01'
            name: '测试组'
            items:
              - id: 'g01-i01'
                name: '掩码写入'
                kind: 'checkbox'
                condition:
                  kind: 'os'
                  op: '>='
                  version: '10.0'
                notifyExplorer: true
                operations:
                  - kind: 'regWrite'
                    hive: 'HKLM'
                    key: 'Software\DesktopOpsTest'
                    name: 'V'
                    type: 'REG_DWORD'
                    data: '100000'
                    operator: '|'
              - id: 'g01-i02'
                name: '前缀比较'
                kind: 'checkbox'
                condition:
                  kind: 'reg'
                  hive: 'HKLM'
                  key: 'SOFTWARE\Microsoft\Internet Explorer'
                  name: 'svcVersion'
                  type: 'REG_SZ'
                  data: '9.'
                  compare: 'N=='
                operations:
                  - kind: 'regWrite'
                    hive: 'HKCU'
                    key: 'Software\DesktopOpsTest'
                    name: 'W'
                    type: 'REG_DWORD'
                    data: 'A'
              - id: 'g01-i03'
                name: '位测试'
                kind: 'checkbox'
                condition:
                  kind: 'reg'
                  hive: 'HKCR'
                  key: 'Test\Shell'
                  name: 'Attributes'
                  type: 'REG_DWORD'
                  data: '100000'
                  compare: '&'
                operations:
                  - kind: 'regWrite'
                    hive: 'HKCU'
                    key: 'Software\DesktopOpsTest'
                    name: 'V2'
                    type: 'REG_DWORD'
                    data: '96'
              - id: 'g01-i04'
                name: '组合框'
                kind: 'combo'
                options:
                  - id: 'g01-i04-o01'
                    name: '选项一'
                    operations:
                      - kind: 'regWrite'
                        hive: 'HKCU'
                        key: 'Software\DesktopOpsTest'
                        name: 'C1'
                        type: 'REG_DWORD'
                        data: '1'
                  - id: 'g01-i04-o02'
                    name: '选项二'
                    operations:
                      - kind: 'regWrite'
                        hive: 'HKCU'
                        key: 'Software\DesktopOpsTest'
                        name: 'C2'
                        type: 'REG_DWORD'
                        data: '2'
        """;

    private static OptimizeCatalog LoadFixture() => OptimizeCatalogLoader.Parse(Fixture, "fixture.yaml");

    [Fact]
    public void Generated_Scripts_Are_Ascii_And_Logs_Are_Redacted_With_Explicit_Utf8()
    {
        var commands = OptimizeScriptBuilder.BuildFirstLogonCommands(
            LoadFixture(),
            new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] },
            "unit");

        commands.Should().NotBeEmpty();
        foreach (var command in commands)
        {
            var script = Encoding.Unicode.GetString(
                Convert.FromBase64String(command.CommandLine[EncodedPrefix.Length..]));
            script.All(character => character < 128).Should().BeTrue(command.Description);
            script.Should().NotContain("灏忛奔").And.NotContain("Add-Content -Path $optLog");
        }

        var dataScript = Encoding.Unicode.GetString(
            Convert.FromBase64String(commands[^1].CommandLine[EncodedPrefix.Length..]));
        dataScript.Should().Contain("Protect-Log")
            .And.Contain("<log-redaction-unavailable>")
            .And.Contain("[IO.File]::AppendAllText")
            .And.Contain("summary-write-failed");

        var helperWrapper = Encoding.Unicode.GetString(
            Convert.FromBase64String(commands[0].CommandLine[EncodedPrefix.Length..]));
        var payloadMatch = Regex.Match(helperWrapper, @"FromBase64String\('([^']+)'\)");
        payloadMatch.Success.Should().BeTrue();
        using var compressed = new MemoryStream(Convert.FromBase64String(payloadMatch.Groups[1].Value));
        using var deflate = new System.IO.Compression.DeflateStream(compressed, System.IO.Compression.CompressionMode.Decompress);
        using var reader = new StreamReader(deflate, Encoding.UTF8);
        reader.ReadToEnd().Should().Contain("function Protect-Log");
    }

    [Fact]
    public void BuildScript_Renders_Guard_Mask_And_Compare_Semantics()
    {
        var selection = new OptimizeCatalogSelection
        {
            EnabledItems = ["g01-i01", "g01-i02", "g01-i03"]
        };

        var script = OptimizeScriptBuilder.BuildScript(LoadFixture(), selection, "unit");

        script.Should().Contain("(Test-OptOs '>=' '10.0')");
        script.Should().Contain("Opt-MaskValue ([long]$k.GetValue('V', 0)) '100000' '|'");
        // 负数 DWORD（最高位为 1）先压回 uint32 范围，避免 Convert 溢出。
        script.Should().Contain("$u = [uint32]($cur -band 4294967295L)");
        script.Should().Contain("[uint32]($bits -band 4294967295L)");
        script.Should().Contain("Test-OptReg 'HKLM' 'SOFTWARE\\Microsoft\\Internet Explorer' 'svcVersion' 'REG_SZ' '9.' 'N==' $false");
        script.Should().Contain("Test-OptReg 'HKCR' 'Test\\Shell' 'Attributes' 'REG_DWORD' '100000' '&' $false");
        script.Should().Contain("$optNotify = $true");
        script.Should().Contain("first-logon.log");
    }

    [Fact]
    public void BuildScript_Renders_Dword_Decimal_And_Hex_Data_Rules()
    {
        var selection = new OptimizeCatalogSelection
        {
            EnabledItems = ["g01-i02", "g01-i03"]
        };

        var script = OptimizeScriptBuilder.BuildScript(LoadFixture(), selection, "unit");

        // "A" 含字母按十六进制 = 10；"96" 纯数字按十进制 = 96。
        script.Should().Contain("'W', 10, [Microsoft.Win32.RegistryValueKind]::DWord");
        script.Should().Contain("'V2', 96, [Microsoft.Win32.RegistryValueKind]::DWord");
    }

    [Fact]
    public void BuildScript_Combo_Renders_Only_Selected_Option()
    {
        var fixture = LoadFixture();
        var textOnly = OptimizeScriptBuilder.BuildScript(
            fixture,
            new OptimizeCatalogSelection { ComboOptions = { ["g01-i04"] = "g01-i04-o01" } },
            "unit");
        textOnly.Should().Contain("'C1'").And.NotContain("'C2'");

        var second = OptimizeScriptBuilder.BuildScript(
            fixture,
            new OptimizeCatalogSelection { ComboOptions = { ["g01-i04"] = "g01-i04-o02" } },
            "unit");
        second.Should().Contain("'C2'").And.NotContain("'C1'");
    }

    [Fact]
    public void Empty_Selection_Produces_No_Commands()
    {
        OptimizeScriptBuilder
            .BuildFirstLogonCommands(LoadFixture(), new OptimizeCatalogSelection(), "unit")
            .Should().BeEmpty();
    }

    [Fact]
    public void Unknown_Selections_Are_Rejected()
    {
        var fixture = LoadFixture();
        FluentActions.Invoking(() => OptimizeScriptBuilder.BuildScript(
                fixture,
                new OptimizeCatalogSelection { EnabledItems = ["g01-i99"] },
                "unit"))
            .Should().Throw<InvalidOperationException>().WithMessage("*未知或非 checkbox*");
        FluentActions.Invoking(() => OptimizeScriptBuilder.BuildScript(
                fixture,
                new OptimizeCatalogSelection { EnabledItems = ["g01-i04"] },
                "unit"))
            .Should().Throw<InvalidOperationException>().WithMessage("*非 checkbox*");
        FluentActions.Invoking(() => OptimizeScriptBuilder.BuildScript(
                fixture,
                new OptimizeCatalogSelection { ComboOptions = { ["g01-i01"] = "g01-i04-o01" } },
                "unit"))
            .Should().Throw<InvalidOperationException>().WithMessage("*非 combo*");
        FluentActions.Invoking(() => OptimizeScriptBuilder.BuildScript(
                fixture,
                new OptimizeCatalogSelection { ComboOptions = { ["g01-i04"] = "g01-i99-o09" } },
                "unit"))
            .Should().Throw<InvalidOperationException>().WithMessage("*不存在的选项*");
    }

    [Fact]
    public void FirstLogonCommands_Wait_For_Helper_And_Log_Missing_Library()
    {
        var catalog = OptimizeCatalogLoader.Parse(Fixture, "fixture.yaml");
        var commands = OptimizeScriptBuilder.BuildFirstLogonCommands(
            catalog,
            new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] },
            "unit");

        commands.Should().NotBeEmpty();
        var chunk = Encoding.Unicode.GetString(
            Convert.FromBase64String(commands[1].CommandLine[EncodedPrefix.Length..]));
        chunk.Should().Contain("optlib.ps1 missing after wait");
        chunk.Should().Contain("optlib load failed");
        chunk.Should().Contain("Start-Sleep -Milliseconds 500");
    }

    [Fact]
    public void FirstLogonCommands_Write_Catalog_Summary_In_Final_Chunk()
    {
        var catalog = OptimizeCatalogLoader.Parse(Fixture, "fixture.yaml");
        var commands = OptimizeScriptBuilder.BuildFirstLogonCommands(
            catalog,
            new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] },
            "unit");

        commands.Should().NotBeEmpty();
        var last = Encoding.Unicode.GetString(
            Convert.FromBase64String(commands[^1].CommandLine[EncodedPrefix.Length..]));
        last.Should().Contain("summary.json");
        last.Should().Contain("optimize-catalog");
        last.Should().Contain("WriteAllText");
    }

    [Fact]
    public void FirstLogonCommands_Chunk_And_Encode_Within_Length_Limit()
    {
        var builder = new StringBuilder();
        builder.AppendLine("schemaVersion: 1");
        builder.AppendLine("kind: 'optimize.catalog'");
        builder.AppendLine("metadata: { id: 'bulk', displayName: '批量', description: '分块测试' }");
        builder.AppendLine("groups:");
        builder.AppendLine("  - id: 'g01'");
        builder.AppendLine("    name: '批量组'");
        builder.AppendLine("    items:");
        for (var i = 1; i <= 80; i++)
        {
            var id = string.Create(CultureInfo.InvariantCulture, $"g01-i{i:D2}");
            var key = "Software\\" + new string('k', 260) + "\\" + id;
            builder.AppendLine(CultureInfo.InvariantCulture, $"      - id: '{id}'");
            builder.AppendLine("        name: '批量条目'");
            builder.AppendLine("        kind: 'checkbox'");
            builder.AppendLine("        operations:");
            builder.AppendLine("          - kind: 'regWrite'");
            builder.AppendLine("            hive: 'HKCU'");
            builder.AppendLine(CultureInfo.InvariantCulture, $"            key: '{key}'");
            builder.AppendLine("            name: 'V'");
            builder.AppendLine("            type: 'REG_DWORD'");
            builder.AppendLine("            data: '1'");
        }

        var catalog = OptimizeCatalogLoader.Parse(builder.ToString(), "bulk.yaml");
        var selection = new OptimizeCatalogSelection
        {
            EnabledItems = catalog.AllItems().Select(item => item.Id!).ToList()
        };

        var commands = OptimizeScriptBuilder.BuildFirstLogonCommands(catalog, selection, "bulk");

        commands.Should().HaveCountGreaterThan(1, "超过单条命令行上限时必须分块");
        commands.Should().OnlyContain(command =>
            command.CommandLine.StartsWith(EncodedPrefix, StringComparison.Ordinal)
            && command.CommandLine.Length <= OptimizeScriptBuilder.MaxCommandLineLength);
        commands[0].Description.Should().Be("DesktopOps optimize bulk helper");
        var dataCommands = commands.Skip(1).ToList();
        dataCommands.Select(command => command.Description)
            .Should().Equal(Enumerable.Range(1, dataCommands.Count)
                .Select(index => $"DesktopOps optimize bulk {index}/{dataCommands.Count}"));

        var decoded = dataCommands.Select(command =>
            Encoding.Unicode.GetString(Convert.FromBase64String(command.CommandLine[EncodedPrefix.Length..])))
            .ToList();
        decoded.Take(decoded.Count - 1).Should().OnlyContain(script => script.Contains("chunk done", StringComparison.Ordinal));
        decoded[^1].Should().Contain("all done");
        decoded.Should().OnlyContain(script => script.Contains("function Test-OptReg", StringComparison.Ordinal));
    }

    [Fact]
    public void Real_Catalog_All_Selected_Produces_Valid_Commands()
    {
        var path = FindCatalog();
        var catalog = OptimizeCatalogLoader.Parse(File.ReadAllText(path), Path.GetFileName(path));
        var selection = new OptimizeCatalogSelection();
        foreach (var item in catalog.AllItems())
        {
            if (string.Equals(item.Kind, "checkbox", StringComparison.Ordinal))
            {
                selection.EnabledItems.Add(item.Id!);
            }
            else
            {
                selection.ComboOptions[item.Id!] = item.Options[0].Id!;
            }
        }

        var commands = OptimizeScriptBuilder.BuildFirstLogonCommands(catalog, selection, "dismpp");

        commands.Should().NotBeEmpty();
        commands.Should().OnlyContain(command =>
            command.CommandLine.StartsWith(EncodedPrefix, StringComparison.Ordinal)
            && command.CommandLine.Length <= OptimizeScriptBuilder.MaxCommandLineLength);
        var lastScript = Encoding.Unicode.GetString(
            Convert.FromBase64String(commands[^1].CommandLine[EncodedPrefix.Length..]));
        lastScript.Should().Contain("all done");
        lastScript.Should().Contain("Opt-MaskValue");
    }

    [Fact]
    public void BuildScript_Command_Supports_OkExitCodes()
    {
        const string text = """
            schemaVersion: 1
            kind: 'optimize.catalog'
            metadata: { id: 'cmdok', displayName: '命令', description: '退出码测试' }
            groups:
              - id: 'g01'
                name: '组'
                items:
                  - id: 'g01-i01'
                    name: '删除规则'
                    kind: 'checkbox'
                    operations:
                      - kind: 'command'
                        command: 'netsh advfirewall firewall delete rule name=test'
                        okExitCodes: [0, 1]
                      - kind: 'command'
                        command: 'dism /online /enable-feature /featurename:SMB1Protocol /norestart'
                        okExitCodes: [0, 3010]
            """;
        var catalog = OptimizeCatalogLoader.Parse(text, "cmdok.yaml");
        var script = OptimizeScriptBuilder.BuildScript(
            catalog,
            new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] },
            "unit");

        script.Should().Contain("if (@(0, 1) -notcontains $optExit) { throw ('command exit=' + $optExit) }");
        script.Should().Contain("if (@(0, 3010) -notcontains $optExit) { throw ('command exit=' + $optExit) }");
    }

    [Fact]
    public void BuildScript_ServiceStart_Uses_ScConfig()
    {
        const string text = """
            schemaVersion: 1
            kind: 'optimize.catalog'
            metadata: { id: 'svc', displayName: '服务', description: '服务启动测试' }
            groups:
              - id: 'g01'
                name: '组'
                items:
                  - id: 'g01-i01'
                    name: '禁用诊断服务'
                    kind: 'checkbox'
                    operations:
                      - kind: 'serviceStart'
                        service: 'DPS'
                        startType: 4
            """;
        var catalog = OptimizeCatalogLoader.Parse(text, "svc.yaml");
        var script = OptimizeScriptBuilder.BuildScript(
            catalog,
            new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] },
            "unit");

        script.Should().Contain("sc.exe\" config 'DPS' start= disabled");
        script.Should().Contain("Services\\DPS')");
        script.Should().Contain("registry fallback after sc exit=");
        script.Should().Contain("SetValue('Start', 4");
    }

    [Fact]
    public void BuildScript_RegWrite_Is_Idempotent_And_Uses_Acl_Fallback()
    {
        const string text = """
            schemaVersion: 1
            kind: 'optimize.catalog'
            metadata: { id: 'idem', displayName: '幂等', description: '幂等测试' }
            groups:
              - id: 'g01'
                name: '组'
                items:
                  - id: 'g01-i01'
                    name: '受保护键写入'
                    kind: 'checkbox'
                    operations:
                      - kind: 'regWrite'
                        hive: 'HKLM'
                        key: 'SYSTEM\WPA\Test'
                        name: ''
                        type: 'REG_BINARY'
                        data: '0102'
            """;
        var catalog = OptimizeCatalogLoader.Parse(text, "idem.yaml");
        var script = OptimizeScriptBuilder.BuildScript(
            catalog,
            new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] },
            "unit");

        script.Should().Contain("if (-not (Test-OptReg 'HKLM' 'SYSTEM\\WPA\\Test' '' 'REG_BINARY' '0102' '' $false)) {");
        script.Should().Contain("$k = Opt-OpenW 'HKLM' 'SYSTEM\\WPA\\Test' $false $true");
        script.Should().Contain("} finally { $k.Close(); Opt-CloseAcl }");
    }

    [Fact]
    public void BuildScript_Renders_Command_Operation()
    {
        const string text = """
            schemaVersion: 1
            kind: 'optimize.catalog'
            metadata: { id: 'cmd', displayName: '命令', description: '命令操作测试' }
            groups:
              - id: 'g01'
                name: '组'
                items:
                  - id: 'g01-i01'
                    name: '关闭休眠'
                    kind: 'checkbox'
                    operations:
                      - kind: 'command'
                        command: 'powercfg -h off'
            """;
        var catalog = OptimizeCatalogLoader.Parse(text, "cmd.yaml");
        var script = OptimizeScriptBuilder.BuildScript(
            catalog,
            new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] },
            "unit");

        script.Should().Contain("& \"$env:SystemRoot\\System32\\powercfg.exe\" '-h' 'off' 2>&1 | Out-Null");
        script.Should().Contain("Opt-Log ('powercfg -h off exit=' + $optExit)");
        script.Should().Contain("if ($optExit -ne 0) { throw ('command exit=' + $optExit) }");
    }

    [Fact]
    public void BuildScript_Keeps_Quoted_Command_Argument_As_Single_Token()
    {
        const string text = """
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
        var catalog = OptimizeCatalogLoader.Parse(text, "cmd.yaml");
        var script = OptimizeScriptBuilder.BuildScript(
            catalog,
            new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] },
            "unit");

        script.Should().Contain(
            "& \"$env:SystemRoot\\System32\\schtasks.exe\" '/change' '/disable' '/tn' "
            + "'\\Microsoft\\Windows\\AppxDeploymentClient\\UCPD velocity' 2>&1 | Out-Null");
    }

    [Fact]
    public void BuildScript_Renders_RegBitSet_Operation()
    {
        const string text = """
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
                  - id: 'g01-i02'
                    name: '取消自动隐藏任务栏'
                    kind: 'checkbox'
                    operations:
                      - kind: 'regBitSet'
                        hive: 'HKCU'
                        key: 'Software\Microsoft\Windows\CurrentVersion\Explorer\StuckRects3'
                        name: 'Settings'
                        byteIndex: 8
                        bit: 0
                        enabled: false
            """;
        var catalog = OptimizeCatalogLoader.Parse(text, "bit.yaml");

        var enabled = OptimizeScriptBuilder.BuildScript(
            catalog,
            new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] },
            "unit");
        enabled.Should().Contain("'HKCU' 'Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StuckRects3'");
        enabled.Should().Contain("$bin[8] = [byte]($bin[8] -bor (1 -shl 0))");
        enabled.Should().Contain("[Microsoft.Win32.RegistryValueKind]::Binary");
        enabled.Should().Contain("throw 'regBitSet value missing'");
        enabled.Should().Contain("throw 'regBitSet value too short'");

        var disabled = OptimizeScriptBuilder.BuildScript(
            catalog,
            new OptimizeCatalogSelection { EnabledItems = ["g01-i02"] },
            "unit");
        disabled.Should().Contain("$bin[8] = [byte]($bin[8] -band (-bnot (1 -shl 0)))");
    }

    [Fact]
    public void Win11Easy_Catalog_All_Selected_Produces_Valid_Commands()
    {
        var directory = Path.GetDirectoryName(FindCatalog())!;
        var easy = OptimizeCatalogLoader.LoadDirectory(directory)
            .Single(catalog => catalog.Metadata!.Id == "win11-easy-optimize");
        var selection = new OptimizeCatalogSelection();
        foreach (var item in easy.AllItems())
        {
            if (string.Equals(item.Kind, "checkbox", StringComparison.Ordinal))
            {
                selection.EnabledItems.Add(item.Id!);
            }
            else
            {
                selection.ComboOptions[item.Id!] = item.Options[0].Id!;
            }
        }

        var commands = OptimizeScriptBuilder.BuildFirstLogonCommands(easy, selection, "easy");

        commands.Should().NotBeEmpty();
        commands.Should().OnlyContain(command =>
            command.CommandLine.StartsWith(EncodedPrefix, StringComparison.Ordinal)
            && command.CommandLine.Length <= OptimizeScriptBuilder.MaxCommandLineLength);
        var lastScript = Encoding.Unicode.GetString(
            Convert.FromBase64String(commands[^1].CommandLine[EncodedPrefix.Length..]));
        lastScript.Should().Contain("all done");
        var allScripts = string.Concat(commands.Select(command =>
            Encoding.Unicode.GetString(Convert.FromBase64String(command.CommandLine[EncodedPrefix.Length..]))));
        allScripts.Should().Contain("UCPD velocity");
        allScripts.Should().Contain("StuckRects3");
    }

    [Fact]
    public void BuildScript_Merges_Multiple_Catalogs()
    {
        var second = Fixture.Replace("id: 'fixture'", "id: 'fixture2'", StringComparison.Ordinal)
            .Replace("'g01'", "'h01'", StringComparison.Ordinal)
            .Replace("'g01-i01'", "'h01-i01'", StringComparison.Ordinal)
            .Replace("'g01-i02'", "'h01-i02'", StringComparison.Ordinal)
            .Replace("'g01-i03'", "'h01-i03'", StringComparison.Ordinal)
            .Replace("'g01-i04-o01'", "'h01-i04-o01'", StringComparison.Ordinal)
            .Replace("'g01-i04-o02'", "'h01-i04-o02'", StringComparison.Ordinal)
            .Replace("'g01-i04'", "'h01-i04'", StringComparison.Ordinal);
        var catalogA = LoadFixture();
        var catalogB = OptimizeCatalogLoader.Parse(second, "fixture2.yaml");
        var selection = new OptimizeCatalogSelection { EnabledItems = ["g01-i01", "h01-i02"] };

        var script = OptimizeScriptBuilder.BuildScript([catalogA, catalogB], selection, "unit");
        script.Should().Contain("# g01-i01").And.Contain("# h01-i02");

        var commands = OptimizeScriptBuilder.BuildFirstLogonCommands([catalogA, catalogB], selection, "optimize");
        commands.Should().HaveCount(2);
        commands[0].Description.Should().Be("DesktopOps optimize optimize helper");
        var decoded = Encoding.Unicode.GetString(
            Convert.FromBase64String(commands[1].CommandLine[EncodedPrefix.Length..]));
        decoded.Should().Contain("# g01-i01").And.Contain("# h01-i02");
    }

    [Fact]
    public void BuildScript_Renders_RegBinary_As_Compact_Base64()
    {
        const string text = """
            schemaVersion: 1
            kind: 'optimize.catalog'
            metadata: { id: 'bin', displayName: '二进制', description: '二进制测试' }
            groups:
              - id: 'g01'
                name: '组'
                items:
                  - id: 'g01-i01'
                    name: '二进制值'
                    kind: 'checkbox'
                    operations:
                      - kind: 'regWrite'
                        hive: 'HKCU'
                        key: 'Software\Bin'
                        name: 'B'
                        type: 'REG_BINARY'
                        data: '0A0B'
            """;
        var catalog = OptimizeCatalogLoader.Parse(text, "bin.yaml");
        var script = OptimizeScriptBuilder.BuildScript(
            catalog,
            new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] },
            "unit");

        script.Should().Contain("[Convert]::FromBase64String('Cgs=')");
        script.Should().NotContain("0x0A, 0x0B");
    }

    [Fact]
    public void BuildScript_Isolates_Failure_Per_Operation()
    {
        var fixture = LoadFixture();
        var script = OptimizeScriptBuilder.BuildScript(
            fixture,
            new OptimizeCatalogSelection { EnabledItems = ["g01-i01", "g01-i02"] },
            "unit");

        script.Should().Contain("$optFail = 0");
        script.Should().Contain("$optFail++");
        script.Should().Contain("[g01-i01] op1 failed: ");
        script.Should().Contain("[g01-i02] op1 failed: ");
        script.Should().Contain("if ($optFail -eq 0) {");
        script.Split("try {").Length.Should().BeGreaterThanOrEqualTo(3, "每个操作必须有独立的 try/catch");
    }

    [Fact]
    public void FirstLogonCommands_Split_Single_Oversized_Item_Across_Chunks()
    {
        var builder = new StringBuilder();
        builder.AppendLine("schemaVersion: 1");
        builder.AppendLine("kind: 'optimize.catalog'");
        builder.AppendLine("metadata: { id: 'huge', displayName: '巨型条目', description: '拆块测试' }");
        builder.AppendLine("groups:");
        builder.AppendLine("  - id: 'g01'");
        builder.AppendLine("    name: '巨型组'");
        builder.AppendLine("    items:");
        builder.AppendLine("      - id: 'g01-i01'");
        builder.AppendLine("        name: '巨型条目'");
        builder.AppendLine("        kind: 'checkbox'");
        builder.AppendLine("        operations:");
        for (var i = 1; i <= 40; i++)
        {
            var key = "Software\\Huge\\" + new string('k', 400) + "\\" + i.ToString("D2", CultureInfo.InvariantCulture);
            builder.AppendLine("          - kind: 'regWrite'");
            builder.AppendLine("            hive: 'HKLM'");
            builder.AppendLine(CultureInfo.InvariantCulture, $"            key: '{key}'");
            builder.AppendLine(CultureInfo.InvariantCulture, $"            name: 'V{i:D2}'");
            builder.AppendLine("            type: 'REG_DWORD'");
            builder.AppendLine("            data: '1'");
        }

        var catalog = OptimizeCatalogLoader.Parse(builder.ToString(), "huge.yaml");
        var commands = OptimizeScriptBuilder.BuildFirstLogonCommands(
            catalog,
            new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] },
            "huge");

        commands.Should().HaveCountGreaterThan(1, "单个条目超长时必须按操作拆成多条命令");
        commands.Should().OnlyContain(command =>
            command.CommandLine.StartsWith(EncodedPrefix, StringComparison.Ordinal)
            && command.CommandLine.Length <= OptimizeScriptBuilder.MaxCommandLineLength);
        var decoded = string.Concat(commands.Select(command =>
            Encoding.Unicode.GetString(Convert.FromBase64String(command.CommandLine[EncodedPrefix.Length..]))));
        for (var i = 1; i <= 40; i++)
        {
            decoded.Should().Contain($"'V{i:D2}'");
        }

        decoded.Should().Contain("all done");
    }

    [Fact]
    public void BuildScript_RegMoveValue_ProbesSourceBeforeWritableOpen()
    {
        const string yaml = """
            schemaVersion: 1
            kind: 'optimize.catalog'
            metadata: { id: 'mv', displayName: 'mv', description: 'mv' }
            groups:
              - id: 'g01'
                name: 'g'
                items:
                  - id: 'g01-i01'
                    name: 'mv'
                    kind: 'checkbox'
                    operations:
                      - kind: 'regMove'
                        hive: 'HKCR'
                        key: 'Directory\shell\cmd'
                        name: 'HideBasedOnVelocityId'
                        newHive: 'HKCR'
                        newKey: 'Directory\shell\cmd'
                        newName: 'ShowBasedOnVelocityId'
            """;

        var script = OptimizeScriptBuilder.BuildScript(
            OptimizeCatalogLoader.Parse(yaml, "mv.yaml"),
            new OptimizeCatalogSelection { EnabledItems = ["g01-i01"] },
            "unit");

        script.Should().Contain("$mvRo = Opt-Open 'HKCR' 'Directory\\shell\\cmd' $false $false");
        script.Should().Contain("if ($null -eq $mv) { Opt-CloseAcl; throw 'open source key failed' }");
        script.Should().Contain("} elseif ($null -ne $mvRo) { $mvRo.Close() }");
        script.Should().Contain("DoNotExpandEnvironmentNames");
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
