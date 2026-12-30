using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopOps.Infrastructure.Configuration.P4B;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Configuration.P4B;

public sealed partial class P4BScriptsTests
{
    [Fact]
    public void BuildRegionApply_Embeds_Payload_And_Uses_Cmdlets()
    {
        var script = P4BScripts.BuildRegionApply("zh-CN", "zh-Hans-CN", 45, ["zh-Hans-CN"], dryRun: true);

        script.Should().Contain("Set-WinSystemLocale").And.Contain("Set-WinHomeLocation");
        var payload = DecodePayload(script);
        payload.GetProperty("dryRun").GetBoolean().Should().BeTrue();
        payload.GetProperty("systemLocale").GetString().Should().Be("zh-CN");
        payload.GetProperty("homeLocation").GetInt32().Should().Be(45);
    }

    [Fact]
    public void BuildTimezoneApply_Uses_Tzutil()
    {
        var script = P4BScripts.BuildTimezoneApply("China Standard Time", dryRun: false);
        script.Should().Contain("tzutil.exe /s");
        DecodePayload(script).GetProperty("timezone").GetString().Should().Be("China Standard Time");
    }

    [Fact]
    public void BuildSeceditApply_Payload_Has_All_Checks()
    {
        var checks = new (string, string, string)[]
        {
            ("minimumPasswordLength", "MinimumPasswordLength", "12"),
            ("passwordComplexity", "PasswordComplexity", "1"),
            ("auditLogon", "AuditLogon", "3")
        };
        var script = P4BScripts.BuildSeceditApply(
            "[Unicode]\r\nUnicode=yes\r\n",
            SeceditTemplate.Areas,
            checks,
            dryRun: false);

        script.Should().Contain("secedit.exe /configure").And.Contain("secedit.exe /export");
        var payload = DecodePayload(script);
        payload.GetProperty("checks").GetArrayLength().Should().Be(3);
        payload.GetProperty("areas").GetArrayLength().Should().Be(SeceditTemplate.Areas.Count);
        payload.GetProperty("infBase64").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void BuildPowerApply_Uses_Ac_And_Dc_Verbs()
    {
        var script = P4BScripts.BuildPowerApply(
            "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
            [
                ("standby-ac", "238C9FA8-0AAD-41ED-83F4-97BE242C8F20", "29F6C1DB-86DA-48C5-9FDB-F2B67B1F44DA", 0, 1),
                ("standby-dc", "238C9FA8-0AAD-41ED-83F4-97BE242C8F20", "29F6C1DB-86DA-48C5-9FDB-F2B67B1F44DA", 600, 2)
            ],
            "off",
            dryRun: true);

        script.Should().Contain("/setacvalueindex").And.Contain("/setdcvalueindex").And.Contain("/hibernate");
        var payload = DecodePayload(script);
        payload.GetProperty("timeouts").GetArrayLength().Should().Be(2);
        payload.GetProperty("hibernate").GetString().Should().Be("off");
    }

    [Fact]
    public void BuildPolicyRegistryApply_Contains_Reg_Helper()
    {
        var script = P4BScripts.BuildPolicyRegistryApply(
            "B40-telemetry-registry",
            [("allow-telemetry", "HKLM", @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", "REG_DWORD", "1")],
            dryRun: true);

        script.Should().Contain("function Set-RegValue").And.Contain("reg.exe add").And.Contain("function Get-RegValue");
        DecodePayload(script).GetProperty("items").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public void BuildShellApply_Supports_Win11_Policy()
    {
        var script = P4BScripts.BuildShellApply(
            Convert.ToBase64String(Encoding.UTF8.GetBytes("<xml/>")),
            Convert.ToBase64String(Encoding.UTF8.GetBytes("{}")),
            @"Software\Policies\Microsoft\Windows\Explorer",
            "StartLayoutFile",
            applyToNewProfiles: true,
            ["Administrator"],
            dryRun: true);

        script.Should().Contain("ConfigureStartPins").And.Contain("LayoutModification.xml");
    }

    [Fact]
    public void BuildDefaultAppsApply_Uses_Dism()
    {
        var script = P4BScripts.BuildDefaultAppsApply(
            Convert.ToBase64String(Encoding.UTF8.GetBytes("<DefaultAssociations/>")),
            [".txt", "txtfile"],
            dryRun: true);

        script.Should().Contain("Import-DefaultAppAssociations");
        DecodePayload(script).GetProperty("checkTokens").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public void BuildWuPolicies_Combines_Registry_And_Services()
    {
        var script = P4BScripts.BuildWuPolicies(
            [("defer-feature", "HKLM", @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "DeferFeatureUpdates", "REG_DWORD", "1")],
            [("wuauserv", "automatic")],
            dryRun: true);

        script.Should().Contain("B70-wu-policies");
        DecodePayload(script).GetProperty("services").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public void BuildSnapshot_Queries_Registry_And_Os()
    {
        var script = P4BScripts.BuildSnapshot(
            "B00-audit-pre",
            [("tailored", "HKLM", @"SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableTailoredExperiences")],
            ["DiagTrack"],
            ["TelnetClient"],
            [@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"],
            @"Software\Policies\Microsoft\Windows\Explorer",
            "StartLayoutFile");

        script.Should().Contain("Win32_OperatingSystem").And.Contain("Get-WinSystemLocale");
        DecodePayload(script).GetProperty("features").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public void BuildBackupState_Contains_Export_And_State_Json()
    {
        var script = P4BScripts.BuildBackupState(
            [("tailored", "HKLM", @"SOFTWARE\Policies\Microsoft\Windows\CloudContent")],
            ["DiagTrack"],
            ["wuauserv"],
            ["TelnetClient"],
            [("standby-ac", "238C9FA8-0AAD-41ED-83F4-97BE242C8F20", "29F6C1DB-86DA-48C5-9FDB-F2B67B1F44DA")],
            @"Software\Policies\Microsoft\Windows\Explorer",
            "StartLayoutFile",
            dryRun: false);

        script.Should().Contain("secedit.exe /export").And.Contain("state.json").And.Contain("reg.exe export");
    }

    [Fact]
    public void BuildRollback_Telemetry_Imports_Backup_And_Restores_Services()
    {
        var script = P4BScripts.BuildRollback(
            "RB-telemetry",
            "telemetry",
            [("allow-telemetry", "HKLM", @"SOFTWARE\Policies\Microsoft\Windows\DataCollection")],
            ["DiagTrack"],
            SeceditTemplate.Areas,
            dryRun: false);

        script.Should().Contain("reg.exe import").And.Contain("Get-BackupPath").And.Contain("Restore-ServiceStart");
        script.Should().Contain("reg.exe delete", "P0 不存在的键在回滚时必须删除");
        DecodePayload(script).GetProperty("kind").GetString().Should().Be("telemetry");
    }

    [Fact]
    public void BuildRollback_Secedit_Normalizes_Privilege_Principals_To_Sids()
    {
        var script = P4BScripts.BuildRollback(
            "RB-secedit",
            "secedit",
            [],
            [],
            SeceditTemplate.Areas,
            dryRun: false);

        script.Should().Contain("rollback-secedit.inf").And.Contain("[Privilege Rights]")
            .And.Contain("Translate([System.Security.Principal.SecurityIdentifier])");
        DecodePayload(script).GetProperty("kind").GetString().Should().Be("secedit");
    }

    [Fact]
    public void BuildArchive_Uses_Compress_Archive()
    {
        var script = P4BScripts.BuildArchive(
            @"C:\ProgramData\DesktopOps",
            @"C:\ProgramData\DesktopOps\diagnostics",
            dryRun: true);

        script.Should().Contain("Compress-Archive").And.Contain("DesktopOps-diagnostics-");
    }

    [Fact]
    public void BuildSoftwareInstall_Embeds_Sha_And_Msiexec()
    {
        var package = new
        {
            id = "sample-pkg",
            source = new { kind = "local", path = @"C:\staging\sample.msi", url = (string?)null, fileName = "sample.msi" },
            sha256 = new string('a', 64),
            installer = new { kind = "msi", arguments = "/qn", successExitCodes = new[] { 0, 3010 }, timeoutSeconds = 1200 },
            verify = new { kind = "msiProductCode", productCode = "{11111111-1111-1111-1111-111111111111}", path = (string?)null, minVersion = (string?)null }
        };

        var script = P4BScripts.BuildSoftwareInstall(package, dryRun: false);

        script.Should().Contain("msiexec.exe").And.Contain("/l*v");
        var payload = DecodePayload(script);
        payload.GetProperty("package").GetProperty("sha256").GetString().Should().Be(new string('a', 64));
    }

    [Fact]
    public void BuildDriverOnline_Uses_Pnputil()
    {
        var script = P4BScripts.BuildDriverOnline(
            @"C:\ProgramData\DesktopOps\staging\drivers\sample.inf",
            ["USB\\VID_0000&PID_0000"],
            deviceClass: null,
            dryRun: true);

        script.Should().Contain("pnputil.exe /add-driver").And.Contain("Get-PnpDevice");
    }

    [Fact]
    public void Every_Wrap_Ends_With_Structured_Output()
    {
        var script = P4BScripts.BuildTimezoneApply("UTC", dryRun: true);
        script.Should().Contain("$ErrorActionPreference = 'Stop'")
            .And.Contain("$payload = [Text.Encoding]::UTF8.GetString")
            .And.Contain("details = $details");
        script.TrimEnd().Should().EndWith("}");
        AssertResultEmittedInFinally(script, "B21-timezone");
    }

    [Fact]
    public void Wrap_Emits_Result_In_Finally_So_Early_Return_Cannot_Skip_Json()
    {
        var script = P4BScripts.BuildOemUninstall(
            [("Vendor Support Tool", "exact", "Vendor Support Tool", "/S")],
            [@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"],
            ["Dell"],
            ["Microsoft Edge"],
            dryRun: true);

        script.Should().Contain("return", "回归前提：脚本体保留早退分支");
        AssertResultEmittedInFinally(script, "B89-oem-uninstall");
    }

    private static void AssertResultEmittedInFinally(string script, string stepId)
    {
        var tryIndex = script.IndexOf("\ntry {", StringComparison.Ordinal);
        var finallyIndex = script.IndexOf("\nfinally {", StringComparison.Ordinal);
        var emitIndex = script.LastIndexOf("[pscustomobject]@{", StringComparison.Ordinal);

        tryIndex.Should().BeGreaterThan(-1, "Wrap 必须以 try 块包裹脚本体");
        finallyIndex.Should().BeGreaterThan(tryIndex, "finally 必须闭合 try，保证 return 时仍输出结果");
        emitIndex.Should().BeGreaterThan(finallyIndex, "结果对象必须在 finally 块内输出");
        script.LastIndexOf($"stepId = '{stepId}'", StringComparison.Ordinal)
            .Should().BeGreaterThan(finallyIndex);
    }

    [Fact]
    public void Parse_And_Pretty_RoundTrip()
    {
        const string json = """
        {"stepId":"B21-timezone","dryRun":true,"changes":[{"target":"timezone","current":"UTC","desired":"China Standard Time","action":"set"}],"skipped":[],"verified":true,"wouldChange":true,"rebootRequired":false,"details":null}
        """;

        var output = P4BJson.Parse(json);
        output.Should().NotBeNull();
        output!.Changes.Should().HaveCount(1);
        output.Verified.Should().BeTrue();
        P4BJson.Parse("null").Should().BeNull();
        P4BJson.Parse("not-json").Should().BeNull();
        P4BJson.Pretty(output).Should().Contain("China Standard Time");
    }

    private static JsonElement DecodePayload(string script)
    {
        var match = PayloadRegex().Match(script);
        match.Success.Should().BeTrue("脚本必须内嵌 Base64 JSON 负载");
        var json = Encoding.UTF8.GetString(Convert.FromBase64String(match.Groups[1].Value));
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [GeneratedRegex(@"FromBase64String\('([A-Za-z0-9+/=]+)'\)")]
    private static partial Regex PayloadRegex();
}
