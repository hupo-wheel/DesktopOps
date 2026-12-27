using System.Xml.Linq;
using DesktopOps.Core.Unattend;
using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class PostDeployUnattendTests
{
    private static readonly StageExecutionOptions Mutating = new() { DryRun = false, AllowMutatingOperations = true };

    private static readonly StageExecutionOptions DryRun = new() { DryRun = true };

    private const string MinimalSource =
        "<unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><settings pass=\"specialize\" /></unattend>";

    [Fact]
    public void BuildPostDeployTaskXml_Contains_LogonTrigger_Group_And_Command()
    {
        var xml = UnattendGenerator.BuildPostDeployTaskXml();

        xml.Should().Contain("version=\"1.2\"")
            .And.Contain("LogonTrigger")
            .And.Contain("<Delay>PT20S</Delay>")
            .And.Contain("S-1-5-32-545")
            .And.Contain("HighestAvailable")
            .And.Contain("C:\\Program Files\\DesktopOps\\DesktopOps.App.exe")
            .And.Contain("--route software --post-deploy")
            .And.Contain("<MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>")
            .And.Contain("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");

        var document = XDocument.Parse(xml);
        document.Root!.Name.LocalName.Should().Be("Task");
        var root = document.Root;
        root.Elements().Select(element => element.Name.LocalName).Should().Equal(
            "RegistrationInfo", "Triggers", "Principals", "Settings", "Actions");
    }

    [Fact]
    public void BuildXml_WithPostDeployOnly_Emits_Unique_Order_Commands()
    {
        var document = XDocument.Parse(UnattendGenerator.BuildXml(postDeployEnabled: true));

        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        var deployment = document.Descendants(ns + "component")
            .Single(element => (string?)element.Attribute("name") == "Microsoft-Windows-Deployment");
        var commands = deployment.Descendants(ns + "RunSynchronousCommand").ToList();
        commands.Select(command => command.Element(ns + "Order")!.Value).Should().Equal("1", "2", "3");
        commands.Select(command => command.Element(ns + "Path")!.Value)
            .Should().Equal(
                "cmd /c net user Administrator /active:yes",
                UnattendBuilder.BypassNroCommand,
                PostDeployConstants.LaunchTaskRegisterCommand);
        commands.Select(command => command.Element(ns + "Path")!.Value)
            .Should().NotContain(FirstLogonScriptBuilder.BuildTaskRegisterCommand());
    }

    [Fact]
    public void BuildXml_WithFirstLogon_And_PostDeploy_Has_Distinct_Orders()
    {
        var document = XDocument.Parse(UnattendGenerator.BuildXml(emitFirstBootEvidence: true, postDeployEnabled: true));

        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        var orders = document.Descendants(ns + "RunSynchronousCommand")
            .Select(command => command.Element(ns + "Order")!.Value)
            .ToList();
        orders.Should().Equal("1", "2", "3", "4");
    }

    [Fact]
    public void BuildXml_Without_PostDeploy_Does_Not_Mention_PostDeploy()
    {
        UnattendGenerator.BuildXml().Should().NotContain("DesktopOpsPostDeploy");
        UnattendGenerator.BuildXml(emitFirstBootEvidence: true).Should().NotContain("DesktopOpsPostDeploy");
    }

    [Fact]
    public void InjectTaskCommands_With_PostDeployOnly_And_Idempotent()
    {
        var once = UnattendGenerator.InjectTaskCommands(MinimalSource, firstLogon: false, postDeploy: true);
        var twice = UnattendGenerator.InjectTaskCommands(once, firstLogon: false, postDeploy: true);

        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        var commands = XDocument.Parse(twice).Descendants(ns + "RunSynchronousCommand").ToList();
        commands.Should().ContainSingle();
        commands.Single().Element(ns + "Order")!.Value.Should().Be("1");
        commands.Single().Element(ns + "Path")!.Value.Should().Be(PostDeployConstants.LaunchTaskRegisterCommand);
        once.Should().NotContain(FirstLogonScriptBuilder.TaskName);
    }

    [Fact]
    public void InjectTaskCommands_With_Both_Is_Idempotent_With_Unique_Orders()
    {
        var source = """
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

        var once = UnattendGenerator.InjectTaskCommands(source, firstLogon: true, postDeploy: true);
        var twice = UnattendGenerator.InjectTaskCommands(once, firstLogon: true, postDeploy: true);

        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        var commands = XDocument.Parse(twice).Descendants(ns + "RunSynchronousCommand").ToList();
        commands.Should().HaveCount(3);
        commands.Select(command => command.Element(ns + "Order")!.Value).Should().Equal("1", "2", "3");
        commands.Select(command => command.Element(ns + "Path")!.Value)
            .Should().Equal(
                "cmd /c net user Administrator /active:yes",
                FirstLogonScriptBuilder.BuildTaskRegisterCommand(),
                PostDeployConstants.LaunchTaskRegisterCommand);
    }

    [Fact]
    public async Task RunAsync_PostDeployOnly_Writes_TaskXml_And_Unattend_Without_FirstLogon()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var taskXml = Path.Combine(workspace.Root, "Setup", "Scripts", "DesktopOps", "desktopops-postdeploy.xml");

        var step = await UnattendGenerator.RunAsync(
            new UnattendWriteRequest
            {
                TargetPath = target,
                PostDeployEnabled = true,
                PostDeployTaskXmlPath = taskXml
            },
            Mutating);

        step.Outcome.Should().Be(StageStepOutcome.Executed, step.Message);
        File.Exists(taskXml).Should().BeTrue();
        var taskBytes = File.ReadAllBytes(taskXml);
        taskBytes.Take(2).Should().Equal(0xFF, 0xFE);
        File.ReadAllText(taskXml).Should()
            .Contain("DesktopOps.App.exe")
            .And.Contain("LogonTrigger")
            .And.NotContain("UTF-8");
        var unattend = File.ReadAllText(target);
        unattend.Should().Contain("schtasks /create /f /tn DesktopOpsPostDeploy")
            .And.Contain(PostDeployConstants.LaunchTaskXmlFileName)
            .And.NotContain(FirstLogonScriptBuilder.TaskName);
    }

    [Fact]
    public async Task RunAsync_PostDeployWithSourceContent_Injects_Command()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");
        var taskXml = Path.Combine(workspace.Root, "Setup", "Scripts", "DesktopOps", "desktopops-postdeploy.xml");

        var step = await UnattendGenerator.RunAsync(
            new UnattendWriteRequest
            {
                TargetPath = target,
                SourceContent = MinimalSource,
                PostDeployEnabled = true,
                PostDeployTaskXmlPath = taskXml
            },
            Mutating);

        step.Outcome.Should().Be(StageStepOutcome.Executed, step.Message);
        File.ReadAllText(target).Should().Contain("schtasks /create /f /tn DesktopOpsPostDeploy");
        File.Exists(taskXml).Should().BeTrue();

        // 再次写入保持幂等：不产生重复命令。
        var again = await UnattendGenerator.RunAsync(
            new UnattendWriteRequest
            {
                TargetPath = target,
                SourceContent = File.ReadAllText(target),
                PostDeployEnabled = true,
                PostDeployTaskXmlPath = taskXml
            },
            Mutating);
        again.Outcome.Should().Be(StageStepOutcome.Executed, again.Message);
        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        XDocument.Parse(File.ReadAllText(target)).Descendants(ns + "RunSynchronousCommand")
            .Count().Should().Be(1);
    }

    [Fact]
    public async Task RunAsync_PostDeployEnabled_Without_TaskXmlPath_Fails()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");

        var step = await UnattendGenerator.RunAsync(
            new UnattendWriteRequest { TargetPath = target, PostDeployEnabled = true },
            Mutating);

        step.Outcome.Should().Be(StageStepOutcome.Failed);
        step.Message.Should().Contain("PostDeployTaskXmlPath");
        File.Exists(target).Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_PostDeployEnabled_DryRun_Does_Not_Require_TaskXmlPath_Or_Write()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");

        var step = await UnattendGenerator.RunAsync(
            new UnattendWriteRequest { TargetPath = target, PostDeployEnabled = true },
            DryRun);

        step.Outcome.Should().Be(StageStepOutcome.Planned);
        step.Detail.Should().Contain("DesktopOpsPostDeploy");
        File.Exists(target).Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_PostDeployDisabled_Output_Unchanged()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");

        var step = await UnattendGenerator.RunAsync(
            new UnattendWriteRequest { TargetPath = target },
            Mutating);

        step.Outcome.Should().Be(StageStepOutcome.Executed);
        File.ReadAllText(target).Should().NotContain("DesktopOpsPostDeploy");
    }
}
