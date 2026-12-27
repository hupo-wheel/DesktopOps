using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class FirstLogonScriptBuilderTests
{
    private static readonly DeploymentCleanup SampleCleanup = new(
        [
            new DeploymentCleanupAction("del-file", DeploymentCleanupActionKind.DeleteFile, @"C:\Windows\Panther\unattend.xml", true),
            new DeploymentCleanupAction("del-dir", DeploymentCleanupActionKind.DeleteDir, @"C:\Windows\Temp\x", true),
            new DeploymentCleanupAction("del-reg", DeploymentCleanupActionKind.DeleteReg, @"HKLM\Software\DesktopOpsTest", true)
        ],
        "cleanup-report.json");

    [Fact]
    public void NeedsScript_Reflects_Evidence_Or_Cleanup()
    {
        FirstLogonScriptBuilder.NeedsScript(false, null).Should().BeFalse();
        FirstLogonScriptBuilder.NeedsScript(true, null).Should().BeTrue();
        FirstLogonScriptBuilder.NeedsScript(false, SampleCleanup).Should().BeTrue();
        FirstLogonScriptBuilder.NeedsScript(false, new DeploymentCleanup([], null)).Should().BeFalse();
    }

    [Fact]
    public void TaskRegisterCommand_Registers_Logon_Task_From_Xml()
    {
        var command = FirstLogonScriptBuilder.BuildTaskRegisterCommand();

        command.Should()
            .Contain("schtasks /create /f /tn " + FirstLogonScriptBuilder.TaskName)
            .And.Contain("/xml \"")
            .And.Contain(FirstLogonScriptBuilder.TaskXmlFileName)
            .And.NotContain("/sc onlogon");
    }

    [Fact]
    public void BuildTaskXml_Uses_Logon_Delay_System_And_Unlimited_Runtime()
    {
        var xml = FirstLogonScriptBuilder.BuildTaskXml();
        var document = System.Xml.Linq.XDocument.Parse(xml);

        xml.Should()
            .Contain("<Delay>PT2M</Delay>")
            .And.Contain("<UserId>S-1-5-18</UserId>")
            .And.Contain("<MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>")
            .And.Contain("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>")
            .And.Contain(FirstLogonScriptBuilder.InOsScriptPath);
        document.Root!.Name.LocalName.Should().Be("Task");
    }

    [Fact]
    public void BuildScript_Contains_Evidence_Cleanup_Report_And_SelfDelete()
    {
        var script = FirstLogonScriptBuilder.BuildScript(true, null, SampleCleanup, "job-1");

        script.Should().Contain("desktopops-firstboot-ok");
        script.Should().Contain("firstboot-ok.txt");
        script.Should().Contain("'C:\\Windows\\Panther\\unattend.xml'");
        script.Should().Contain("Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction Stop");
        script.Should().Contain("'HKLM:\\Software\\DesktopOpsTest'");
        script.Should().Contain("cleanup-report.json");
        script.Should().Contain("job-1");
        script.Should().Contain("schtasks.exe /delete /f /tn '" + FirstLogonScriptBuilder.TaskName + "'");
        script.Should().Contain("Remove-Item -LiteralPath $PSCommandPath");
        script.Should().NotContain("net use Z:");
    }

    [Fact]
    public void BuildScript_WithShare_MapsShare_AndCopies_Evidence_And_Report()
    {
        var script = FirstLogonScriptBuilder.BuildScript(true, @"\\172.16.20.1\VM_Share", SampleCleanup);

        script.Should().Contain("net use Z: '\\\\172.16.20.1\\VM_Share' /persistent:no");
        script.Should().Contain("Copy-Item -LiteralPath $evidenceFile -Destination 'Z:\\" + FirstLogonScriptBuilder.ShareEvidenceFileName + "'");
        script.Should().Contain("Copy-Item -LiteralPath $reportFile -Destination 'Z:\\" + FirstLogonScriptBuilder.ShareCleanupReportFileName + "'");
    }

    [Fact]
    public void BuildScript_Without_Evidence_Does_Not_Write_Evidence_But_Still_Reports()
    {
        var script = FirstLogonScriptBuilder.BuildScript(false, null, SampleCleanup);

        script.Should().NotContain("firstboot-ok.txt");
        script.Should().Contain("$evidenceStatus = 'off'");
        script.Should().Contain("cleanup-report.json");
    }

    [Fact]
    public void BuildScript_WithWindowsUpdateDrivers_Includes_Install_And_Hide()
    {
        var cleanup = new DeploymentCleanup([], null) { RunWindowsUpdateDrivers = true };
        FirstLogonScriptBuilder.NeedsScript(false, cleanup).Should().BeTrue();

        var script = FirstLogonScriptBuilder.BuildScript(false, null, cleanup);

        script.Should().Contain("Microsoft.Update.Session");
        script.Should().Contain("CreateUpdateInstaller");
        script.Should().Contain("IsHidden");
        script.Should().Contain("wu-drivers-result.json");
    }

    [Fact]
    public void BuildScript_Escapes_SingleQuotes_In_Target()
    {
        var cleanup = new DeploymentCleanup(
            [new DeploymentCleanupAction("quoted", DeploymentCleanupActionKind.DeleteFile, @"C:\it's\x.txt", true)],
            null);

        var script = FirstLogonScriptBuilder.BuildScript(false, null, cleanup);

        script.Should().Contain(@"'C:\it''s\x.txt'");
    }
}
