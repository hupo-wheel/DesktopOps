using System.Xml.Linq;
using DesktopOps.Core.Unattend;
using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class UnattendGeneratorTests
{
    private static readonly StageExecutionOptions Mutating = new() { DryRun = false, AllowMutatingOperations = true };

    private static readonly StageExecutionOptions DryRun = new() { DryRun = true };

    [Fact]
    public async Task RunAsync_WithoutSource_WritesDefaultXml()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");

        var result = await UnattendGenerator.RunAsync(target, Mutating);

        result.Outcome.Should().Be(StageStepOutcome.Executed);
        var content = File.ReadAllText(target);
        content.Should().Contain("WORKGROUP");
        content.Should().Contain("China Standard Time");
    }

    [Fact]
    public async Task RunAsync_WithSource_CopiesContent()
    {
        using var workspace = new TestWorkspace();
        var source = workspace.CreateFile("src/unattend.xml", "<unattend>custom</unattend>");
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");

        var result = await UnattendGenerator.RunAsync(target, Mutating, source);

        result.Outcome.Should().Be(StageStepOutcome.Executed);
        File.ReadAllText(target).Should().Be("<unattend>custom</unattend>");
    }

    [Fact]
    public async Task RunAsync_WithSourceContent_WritesContent_Without_Reading_SourcePath()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");

        var result = await UnattendGenerator.RunAsync(
            new UnattendWriteRequest
            {
                TargetPath = target,
                SourcePath = Path.Combine(workspace.Root, "already-formatted-away.xml"),
                SourceContent = "<unattend>preloaded</unattend>"
            },
            Mutating);

        result.Outcome.Should().Be(StageStepOutcome.Executed);
        File.ReadAllText(target).Should().Be("<unattend>preloaded</unattend>");
    }

    [Fact]
    public async Task RunAsync_WithSource_WritesExternalFirstLogonScripts()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var scriptsDirectory = Path.Combine(workspace.Root, "Setup", "Scripts", "DesktopOps");
        const string xml = """
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="oobeSystem">
                <component name="Microsoft-Windows-Shell-Setup">
                  <FirstLogonCommands>
                    <SynchronousCommand wcm:action="add" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
                      <Order>1</Order>
                      <Description>DesktopOps optimize 1/1</Description>
                      <CommandLine>powershell.exe -NoProfile -ExecutionPolicy Bypass -File "C:\Windows\Setup\Scripts\DesktopOps\desktopops-firstlogon-001.ps1"</CommandLine>
                    </SynchronousCommand>
                  </FirstLogonCommands>
                </component>
              </settings>
            </unattend>
            """;

        var result = await UnattendGenerator.RunAsync(
            new UnattendWriteRequest
            {
                TargetPath = target,
                SourceContent = xml,
                FirstLogonScripts = [new FirstLogonScriptFile("desktopops-firstlogon-001.ps1", "Write-Output '中文'")],
                ScriptsDirectory = scriptsDirectory
            },
            Mutating);

        result.Outcome.Should().Be(StageStepOutcome.Executed);
        var scriptPath = Path.Combine(scriptsDirectory, "desktopops-firstlogon-001.ps1");
        File.Exists(scriptPath).Should().BeTrue();
        File.ReadAllText(scriptPath).Should().Be("Write-Output '中文'");
        var bytes = await File.ReadAllBytesAsync(scriptPath);
        bytes.Take(3).Should().Equal(0xEF, 0xBB, 0xBF);
    }

    [Fact]
    public async Task RunAsync_Rejects_FirstLogonCommandLine_Over_Schema_Limit()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var xml =
            "<unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><settings pass=\"oobeSystem\">"
            + "<component name=\"Microsoft-Windows-Shell-Setup\"><FirstLogonCommands>"
            + "<SynchronousCommand wcm:action=\"add\" xmlns:wcm=\"http://schemas.microsoft.com/WMIConfig/2002/State\">"
            + "<Order>1</Order><CommandLine>" + new string('A', 1025) + "</CommandLine>"
            + "</SynchronousCommand></FirstLogonCommands></component></settings></unattend>";

        var result = await UnattendGenerator.RunAsync(
            new UnattendWriteRequest { TargetPath = target, SourceContent = xml },
            Mutating);

        result.Outcome.Should().Be(StageStepOutcome.Failed);
        result.Message.Should().Contain("1024");
        File.Exists(target).Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_MissingSource_Fails()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");

        var result = await UnattendGenerator.RunAsync(
            target, Mutating, Path.Combine(workspace.Root, "absent.xml"));

        result.Outcome.Should().Be(StageStepOutcome.Failed);
        File.Exists(target).Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_DryRun_DoesNotWrite()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");

        var result = await UnattendGenerator.RunAsync(target, DryRun);

        result.Outcome.Should().Be(StageStepOutcome.Planned);
        File.Exists(target).Should().BeFalse();
    }

    [Fact]
    public void BuildXml_Default_Includes_BypassNro_And_HideWireless()
    {
        var xml = UnattendGenerator.BuildXml();
        var document = XDocument.Parse(xml);

        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        var deployment = document.Descendants(ns + "component")
            .Single(element => (string?)element.Attribute("name") == "Microsoft-Windows-Deployment");
        var commands = deployment.Descendants(ns + "RunSynchronousCommand").ToList();
        commands.Should().HaveCount(2);
        commands.Select(command => command.Element(ns + "Order")!.Value).Should().Equal("1", "2");
        commands[1].Element(ns + "Path")!.Value.Should().Be(UnattendBuilder.BypassNroCommand);
        xml.Should().Contain("<HideWirelessSetupInOOBE>true</HideWirelessSetupInOOBE>");
        var autoLogon = document.Descendants(ns + "AutoLogon").Single();
        autoLogon.Element(ns + "Enabled")!.Value.Should().Be("true");
        autoLogon.Element(ns + "LogonCount")!.Value.Should().Be("1");
        autoLogon.Element(ns + "Username")!.Value.Should().Be("Administrator");
    }

    [Fact]
    public void BuildXml_WithFirstBootEvidence_EmitsFirstLogonTaskCommand()
    {
        var document = XDocument.Parse(UnattendGenerator.BuildXml(emitFirstBootEvidence: true));

        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        var deployment = document.Descendants(ns + "component")
            .Single(element => (string?)element.Attribute("name") == "Microsoft-Windows-Deployment");
        var firstLogon = deployment.Descendants(ns + "RunSynchronousCommand")
            .Single(command => command.Element(ns + "Path")!.Value == FirstLogonScriptBuilder.BuildTaskRegisterCommand());
        firstLogon.Element(ns + "Order")!.Value.Should().Be("3");
        firstLogon.Element(ns + "Path")!.Value.Should()
            .Contain(FirstLogonScriptBuilder.TaskName)
            .And.Contain(FirstLogonScriptBuilder.TaskXmlFileName);
    }

    [Fact]
    public void BuildXml_Does_Not_Hardcode_Host_Share()
    {
        var xml = UnattendGenerator.BuildXml(emitFirstBootEvidence: true);

        xml.Should().NotContain("172.16.20.1").And.NotContain("VM_Share");
    }

    [Fact]
    public void BuildXml_WithCleanupOnly_AlsoEmitsFirstLogonTask()
    {
        var document = XDocument.Parse(
            UnattendGenerator.BuildXml(cleanup: DeploymentCleanupDefaults.CreateDefault()));

        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        var deployment = document.Descendants(ns + "component")
            .Single(element => (string?)element.Attribute("name") == "Microsoft-Windows-Deployment");
        deployment.Descendants(ns + "RunSynchronousCommand")
            .Should().Contain(command => command.Element(ns + "Path")!.Value == FirstLogonScriptBuilder.BuildTaskRegisterCommand());
    }

    [Fact]
    public void InjectFirstLogonTask_Creates_Deployment_Component_When_Absent_And_Is_Idempotent()
    {
        const string Source = """
            <?xml version="1.0" encoding="utf-8"?>
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="specialize">
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
                  <ComputerName>*</ComputerName>
                </component>
              </settings>
            </unattend>
            """;

        var injected = UnattendGenerator.InjectFirstLogonTask(Source);
        var document = XDocument.Parse(injected);

        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        var deployment = document.Descendants(ns + "component")
            .Single(element => (string?)element.Attribute("name") == "Microsoft-Windows-Deployment");
        deployment.Descendants(ns + "RunSynchronousCommand")
            .Single().Element(ns + "Path")!.Value
            .Should().Be(FirstLogonScriptBuilder.BuildTaskRegisterCommand());

        var again = UnattendGenerator.InjectFirstLogonTask(injected);
        XDocument.Parse(again).Descendants(ns + "RunSynchronousCommand")
            .Count().Should().Be(1);
    }

    [Fact]
    public void InjectFirstLogonTask_Appends_After_Existing_Commands()
    {
        const string Source = """
            <?xml version="1.0" encoding="utf-8"?>
            <unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
              <settings pass="specialize">
                <component name="Microsoft-Windows-Deployment" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
                  <RunSynchronous>
                    <RunSynchronousCommand wcm:action="add">
                      <Order>1</Order>
                      <Path>cmd /c net user Administrator /active:yes</Path>
                    </RunSynchronousCommand>
                  </RunSynchronous>
                </component>
              </settings>
            </unattend>
            """;

        var document = XDocument.Parse(UnattendGenerator.InjectFirstLogonTask(Source));

        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        var commands = document.Descendants(ns + "RunSynchronousCommand").ToList();
        commands.Should().HaveCount(2);
        commands.Select(command => command.Element(ns + "Order")!.Value)
            .Should().Equal("1", "2");
    }

    [Fact]
    public async Task RunAsync_SourceWithEvidence_Injects_Task_And_Writes_Script()
    {
        using var workspace = new TestWorkspace();
        var source = workspace.CreateFile(
            "src/unattend.xml",
            "<unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><settings pass=\"specialize\" /></unattend>");
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var script = Path.Combine(workspace.Root, "Windows", "Temp", FirstLogonScriptBuilder.ScriptFileName);

        var step = await UnattendGenerator.RunAsync(
            new UnattendWriteRequest
            {
                TargetPath = target,
                SourcePath = source,
                EmitFirstBootEvidence = true,
                FirstLogonScriptPath = script
            },
            Mutating);

        step.Outcome.Should().Be(StageStepOutcome.Executed);
        XDocument.Parse(File.ReadAllText(target)).Descendants()
            .Should().Contain(element => element.Name.LocalName == "RunSynchronousCommand" && element.Value.Contains("DesktopOpsFirstLogon"));
        File.Exists(script).Should().BeTrue();
        File.ReadAllText(script).Should().Contain("desktopops-firstboot-ok").And.Contain(FirstLogonScriptBuilder.TaskName);
    }

    [Fact]
    public async Task RunAsync_FirstLogon_Writes_TaskXml_Unicode_With_Delay()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var script = Path.Combine(workspace.Root, "Windows", "Temp", FirstLogonScriptBuilder.ScriptFileName);
        var taskXml = Path.Combine(workspace.Root, "Setup", "Scripts", "DesktopOps", FirstLogonScriptBuilder.TaskXmlFileName);

        var step = await UnattendGenerator.RunAsync(
            new UnattendWriteRequest
            {
                TargetPath = target,
                EmitFirstBootEvidence = true,
                FirstLogonScriptPath = script
            },
            Mutating);

        step.Outcome.Should().Be(StageStepOutcome.Executed, step.Message);
        File.Exists(taskXml).Should().BeTrue();
        File.ReadAllBytes(taskXml).Take(2).Should().Equal(0xFF, 0xFE);
        var content = File.ReadAllText(taskXml);
        content.Should().Contain("PT2M").And.Contain("S-1-5-18").And.Contain(FirstLogonScriptBuilder.InOsScriptPath);
    }

    [Fact]
    public async Task RunAsync_BlankPasswordAccount_Writes_SetupComplete_Clear_Password_Expired()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var setupComplete = Path.Combine(workspace.Root, "Setup", "Scripts", "SetupComplete.cmd");
        const string xml = """
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="oobeSystem">
                <component name="Microsoft-Windows-Shell-Setup">
                  <UserAccounts>
                    <LocalAccounts>
                      <LocalAccount wcm:action="add" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
                        <Group>Administrators</Group>
                        <Name>hupo</Name>
                      </LocalAccount>
                    </LocalAccounts>
                  </UserAccounts>
                </component>
              </settings>
            </unattend>
            """;

        var result = await UnattendGenerator.RunAsync(
            new UnattendWriteRequest { TargetPath = target, SourceContent = xml },
            Mutating);

        result.Outcome.Should().Be(StageStepOutcome.Executed);
        File.Exists(setupComplete).Should().BeTrue();
        var content = File.ReadAllText(setupComplete);
        content.Should().Contain("DesktopOpsSetupComplete");
        content.Should().Contain("DESKTOPOPS_ACCOUNT_B64=" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("hupo")));
        content.Should().Contain("PasswordExpired=0");
        content.Should().Contain("0x10000");
    }

    [Fact]
    public async Task RunAsync_PasswordAccount_Does_Not_Write_SetupComplete()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var setupComplete = Path.Combine(workspace.Root, "Setup", "Scripts", "SetupComplete.cmd");
        const string xml = """
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="oobeSystem">
                <component name="Microsoft-Windows-Shell-Setup">
                  <UserAccounts>
                    <LocalAccounts>
                      <LocalAccount wcm:action="add" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
                        <Password>
                          <Value>UABhAHMAcwB3AG8AcgBkAA==</Value>
                          <PlainText>false</PlainText>
                        </Password>
                        <Group>Administrators</Group>
                        <Name>hupo</Name>
                      </LocalAccount>
                    </LocalAccounts>
                  </UserAccounts>
                </component>
              </settings>
            </unattend>
            """;

        var result = await UnattendGenerator.RunAsync(
            new UnattendWriteRequest { TargetPath = target, SourceContent = xml },
            Mutating);

        result.Outcome.Should().Be(StageStepOutcome.Executed);
        File.Exists(setupComplete).Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_NeedsFirstLogon_WithoutScriptPath_Fails()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");

        var step = await UnattendGenerator.RunAsync(
            new UnattendWriteRequest { TargetPath = target, EmitFirstBootEvidence = true },
            Mutating);

        step.Outcome.Should().Be(StageStepOutcome.Failed);
        step.Message.Should().Contain("FirstLogonScriptPath");
    }
}
