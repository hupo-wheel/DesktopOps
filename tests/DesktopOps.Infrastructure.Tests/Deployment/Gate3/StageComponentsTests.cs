using System.Xml.Linq;
using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Deployment.Gate3;

public sealed class StageComponentsTests
{
    [Fact]
    public void ApplyImage_Builds_Expected_Arguments()
    {
        var arguments = ApplyImageExecutor.BuildArguments(new ApplyImageRequest(@"D:", 2, @"W:\"));

        arguments.Should().Equal(
            "/Apply-Image",
            @"/ImageFile:D:\sources\install.wim",
            "/Index:2",
            @"/ApplyDir:W:\");
    }

    [Fact]
    public void ApplyImage_Rejects_Invalid_Index()
    {
        var act = () => ApplyImageExecutor.BuildArguments(new ApplyImageRequest(@"D:", 0, @"W:\"));

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void DismProgressParser_Extracts_Monotonic_Percentages_Across_Chunks()
    {
        var parser = new DismProgressParser();

        parser.Feed("Applying image\r[==== 10.0% ====").Should().Equal(10.0);
        parser.Feed("====]").Should().BeEmpty();
        parser.Feed("[= 10.6% =][= 12.4% =][= 11.0% =][=== 100.0% ===]")
            .Should().Equal(12.4, 100.0);
    }

    [Fact]
    public async Task ApplyImage_Streams_Dism_Percentages_To_StepProgress()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessRequest request, CancellationToken _) =>
            {
                request.StandardOutputReceived?.Invoke("[==== 25.0% ====]");
                request.StandardOutputReceived?.Invoke("[==== 56.5% ====][==== 100.0% ====]");
                return new ProcessResult(0, "done", string.Empty, TimeSpan.Zero);
            });
        var observed = new List<double>();
        var options = new StageExecutionOptions
        {
            AllowMutatingOperations = true,
            DryRun = false,
            StepProgress = progress => observed.Add(progress.Percent)
        };

        var step = await ApplyImageExecutor.RunAsync(
            runner.Object, new ApplyImageRequest(@"D:", 2, @"W:\"), options);

        step.Outcome.Should().Be(StageStepOutcome.Executed);
        observed.Should().Equal(25.0, 56.5, 100.0);
    }

    [Fact]
    public async Task ApplyImage_DryRun_Renders_Without_Process()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var step = await ApplyImageExecutor.RunAsync(
            runner.Object, new ApplyImageRequest(@"D:", 2, @"W:\"), new StageExecutionOptions());

        step.Outcome.Should().Be(StageStepOutcome.Planned);
        step.CommandLine.Should().Contain("dism.exe").And.Contain("/Apply-Image");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public void BcdBoot_Builds_Expected_Arguments()
    {
        var arguments = BcdBootExecutor.BuildArguments(new BcdBootRequest("W:", "S:"));

        arguments.Should().Equal(@"W:\Windows", "/s", "S:", "/f", "UEFI", "/l", "zh-cn");
    }

    [Fact]
    public void BcdBoot_Legacy_Targets_Active_Partition_With_Bios_Firmware()
    {
        var request = new BcdBootRequest("W:", "S:", DeployBootMode.Legacy);

        var arguments = BcdBootExecutor.BuildArguments(request);

        arguments.Should().Equal(@"W:\Windows", "/s", "W:", "/f", "BIOS", "/l", "zh-cn");
        request.Title.Should().Contain("BIOS");
        request.BootDrive.Should().Be("W:");
    }

    [Fact]
    public async Task BcdBoot_Failure_Returns_Failed_Step()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(1, "", "bcdboot failed", TimeSpan.Zero));

        var step = await BcdBootExecutor.RunAsync(
            runner.Object,
            new BcdBootRequest("W:", "S:"),
            new StageExecutionOptions { DryRun = false, AllowMutatingOperations = true });

        step.Outcome.Should().Be(StageStepOutcome.Failed);
        step.Message.Should().Contain("bcdboot failed");
    }

    [Fact]
    public async Task Feature_Esd_Is_Skipped_Without_Running()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var step = await FeatureExecutor.RunAsync(
            runner.Object,
            new FeatureRequest("NetFx3", @"D:", @"W:\", ImageFileFormat.Esd, SourceAvailable: true),
            new StageExecutionOptions { DryRun = false, AllowMutatingOperations = true });

        step.Outcome.Should().Be(StageStepOutcome.Skipped);
        step.Message.Should().Contain("跳过-映像格式不支持离线挂载");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Feature_Missing_Source_Is_Skipped_Without_Running()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var step = await FeatureExecutor.RunAsync(
            runner.Object,
            new FeatureRequest("NetFx3", @"D:", @"W:\", ImageFileFormat.Wim, SourceAvailable: false),
            new StageExecutionOptions { DryRun = false, AllowMutatingOperations = true });

        step.Outcome.Should().Be(StageStepOutcome.Skipped);
        step.Message.Should().Contain("缺源");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Feature_NetFx3_On_26H1_Build_Is_Skipped_Without_Running()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);

        var step = await FeatureExecutor.RunAsync(
            runner.Object,
            new FeatureRequest("NetFx3", @"D:", @"W:\", ImageFileFormat.Wim, SourceAvailable: true, ImageBuild: 28000),
            new StageExecutionOptions { DryRun = false, AllowMutatingOperations = true });

        step.Outcome.Should().Be(StageStepOutcome.Skipped);
        step.Message.Should().Contain("26H1").And.Contain("独立安装");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Feature_NetFx3_On_Pre_26H1_Build_Still_Runs()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "", "", TimeSpan.Zero));

        var step = await FeatureExecutor.RunAsync(
            runner.Object,
            new FeatureRequest("NetFx3", @"D:", @"W:\", ImageFileFormat.Wim, SourceAvailable: true, ImageBuild: 26100),
            new StageExecutionOptions { DryRun = false, AllowMutatingOperations = true });

        step.Outcome.Should().Be(StageStepOutcome.Executed);
        runner.Verify(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Feature_Wim_With_Source_Uses_Limited_Access()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "", "", TimeSpan.Zero));

        var step = await FeatureExecutor.RunAsync(
            runner.Object,
            new FeatureRequest("NetFx3", @"D:", @"W:\", ImageFileFormat.Wim, SourceAvailable: true),
            new StageExecutionOptions { DryRun = false, AllowMutatingOperations = true });

        step.Outcome.Should().Be(StageStepOutcome.Executed);
        step.CommandLine.Should()
            .Contain("/LimitAccess")
            .And.Contain(@"/Source:D:\sources\sxs")
            .And.NotContain("/Online");
    }

    [Fact]
    public void Unattend_Xml_Has_Two_Passes_And_Required_Values()
    {
        var document = XDocument.Parse(UnattendGenerator.BuildXml());

        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        document.Root!.Name.Should().Be(ns + "unattend");
        document.Descendants(ns + "settings").Select(element => (string?)element.Attribute("pass"))
            .Should().Equal("windowsPE", "specialize", "oobeSystem");
        document.Descendants(ns + "ComputerName").Single().Value.Should().Be("*");
        document.Descendants(ns + "TimeZone").Single().Value.Should().Be("China Standard Time");
        document.Descendants(ns + "JoinWorkgroup").Single().Value.Should().Be("WORKGROUP");
    }

    [Fact]
    public void Unattend_WindowsPe_Uses_WinPe_International_Component()
    {
        var document = XDocument.Parse(UnattendGenerator.BuildXml());

        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        var winPe = document.Descendants(ns + "settings")
            .Single(element => (string?)element.Attribute("pass") == "windowsPE");
        winPe.Descendants(ns + "component").Single()
            .Attribute("name")!.Value.Should().Be("Microsoft-Windows-International-Core-WinPE");

        var oobe = document.Descendants(ns + "settings")
            .Single(element => (string?)element.Attribute("pass") == "oobeSystem");
        oobe.Descendants(ns + "component")
            .Select(element => (string?)element.Attribute("name"))
            .Should().Contain("Microsoft-Windows-International-Core")
            .And.NotContain("Microsoft-Windows-International-Core-WinPE");
    }

    [Fact]
    public void Unattend_Specialize_RunSynchronous_Uses_Deployment_Component()
    {
        var document = XDocument.Parse(UnattendGenerator.BuildXml());

        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        var specialize = document.Descendants(ns + "settings")
            .Single(element => (string?)element.Attribute("pass") == "specialize");

        var deployment = specialize.Elements(ns + "component")
            .Single(element => (string?)element.Attribute("name") == "Microsoft-Windows-Deployment");
        deployment.Descendants(ns + "RunSynchronousCommand")
            .Select(command => command.Element(ns + "Path")!.Value)
            .Should().Contain("cmd /c net user Administrator /active:yes");

        var shell = specialize.Elements(ns + "component")
            .Single(element => (string?)element.Attribute("name") == "Microsoft-Windows-Shell-Setup");
        shell.Element(ns + "RunSynchronous").Should().BeNull();
    }

    [Fact]
    public async Task Unattend_DryRun_Does_Not_Write()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");

        var step = await UnattendGenerator.RunAsync(target, new StageExecutionOptions());

        step.Outcome.Should().Be(StageStepOutcome.Planned);
        step.Detail.Should().Contain("<unattend");
        File.Exists(target).Should().BeFalse();
    }

    [Fact]
    public async Task Unattend_Real_Writes_File()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");

        var step = await UnattendGenerator.RunAsync(
            target,
            new StageExecutionOptions { DryRun = false, AllowMutatingOperations = true });

        step.Outcome.Should().Be(StageStepOutcome.Executed);
        File.Exists(target).Should().BeTrue();
        File.ReadAllText(target).Should().Contain("WORKGROUP");
    }

    [Fact]
    public async Task Probe_Pe_And_Elevation_Are_Read_From_ReadOnly_Commands()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(
                It.Is<ProcessRequest>(request => request.FileName == "reg.exe"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "", "", TimeSpan.Zero));
        runner.Setup(item => item.RunAsync(
                It.Is<ProcessRequest>(request => request.FileName == "whoami.exe"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "Mandatory Label\\High Mandatory Level S-1-16-12288", "", TimeSpan.Zero));

        var probe = new ProcessEnvironmentProbe(runner.Object);

        (await probe.IsWinPeAsync()).Should().BeTrue();
        (await probe.IsElevatedAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task Probe_NonElevated_When_Sid_Missing()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "Mandatory Label\\Medium Mandatory Level S-1-16-8192", "", TimeSpan.Zero));

        var probe = new ProcessEnvironmentProbe(runner.Object);

        (await probe.IsElevatedAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task Probe_Elevation_Falls_Back_To_Fltmc_When_Whoami_Missing()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(
                It.Is<ProcessRequest>(request => request.FileName == "whoami.exe"),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new System.ComponentModel.Win32Exception(2, "系统找不到指定的文件。"));
        runner.Setup(item => item.RunAsync(
                It.Is<ProcessRequest>(request => request.FileName == "fltmc.exe"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "", "", TimeSpan.Zero));

        var probe = new ProcessEnvironmentProbe(runner.Object);

        (await probe.IsElevatedAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task Probe_Elevation_Fltmc_Failure_Means_Not_Elevated()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(
                It.Is<ProcessRequest>(request => request.FileName == "whoami.exe"),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new System.ComponentModel.Win32Exception(2, "系统找不到指定的文件。"));
        runner.Setup(item => item.RunAsync(
                It.Is<ProcessRequest>(request => request.FileName == "fltmc.exe"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(5, "", "拒绝访问。", TimeSpan.Zero));

        var probe = new ProcessEnvironmentProbe(runner.Object);

        (await probe.IsElevatedAsync()).Should().BeFalse();
    }

    [Theory]
    [InlineData("磁盘 0 现在是所选磁盘。\n分区 3 现在是所选分区。\n分区 1 现在是所选分区。")]
    [InlineData("Disk 0 is now the selected disk.\nPartition 3 is now the selected partition.\nPartition 1 is now the selected partition.")]
    public void Layout_Verifier_Accepts_Zh_And_En_Echoes(string output)
    {
        EspLayoutVerifier.Verify(output, 0, 3, 1).Should().BeTrue();
    }

    [Fact]
    public void Layout_Verifier_Fails_Closed_On_Mismatch()
    {
        const string Output = "磁盘 0 现在是所选磁盘。\n分区 2 现在是所选分区。";

        EspLayoutVerifier.Verify(Output, 0, 3, 1).Should().BeFalse();
    }

    [Fact]
    public void Layout_Verifier_Legacy_Accepts_Disk_And_Windows_Echoes_Only()
    {
        const string Output = "磁盘 0 现在是所选磁盘。\n分区 3 现在是所选分区。";

        EspLayoutVerifier.Verify(Output, 0, 3).Should().BeTrue();
    }

    [Fact]
    public void Layout_Verifier_Legacy_Fails_Closed_On_Missing_Disk_Echo()
    {
        const string Output = "分区 3 现在是所选分区。";

        EspLayoutVerifier.Verify(Output, 0, 3).Should().BeFalse();
    }

    [Fact]
    public void Vmx_Editor_Replaces_Existing_Boot_Order()
    {
        using var workspace = new TestWorkspace();
        var vmx = workspace.CreateFile("vm.vmx", "memsize = \"4096\"\nbios.bootOrder = \"hdd\"\nextra = \"1\"\n");

        VmxConfigEditor.ApplyCdromFirstBoot(vmx);

        var lines = File.ReadAllLines(vmx);
        lines.Count(line => line.StartsWith(VmxConfigEditor.BootOrderKey, StringComparison.OrdinalIgnoreCase))
            .Should().Be(1);
        lines.Should().Contain("bios.bootOrder = \"cdrom,hdd\"");
        lines.Should().Contain("memsize = \"4096\"").And.Contain("extra = \"1\"");
    }

    [Fact]
    public void Vmx_Editor_Appends_When_Absent()
    {
        using var workspace = new TestWorkspace();
        var vmx = workspace.CreateFile("vm.vmx", "memsize = \"4096\"\n");

        VmxConfigEditor.ApplyCdromFirstBoot(vmx);

        File.ReadAllText(vmx).Should().Contain("bios.bootOrder = \"cdrom,hdd\"");
    }

    [Fact]
    public void Vmx_Cdrom_Mount_Detection_Matches_Only_Target_Iso()
    {
        using var workspace = new TestWorkspace();
        var iso = workspace.CreateFile("install.iso", "iso");
        var other = workspace.CreateFile("other.iso", "iso");
        var vmx = workspace.CreateFile(
            "vm.vmx",
            "sata0:0.deviceType = \"cdrom-image\"\n"
            + "sata0:0.fileName = \"" + iso + "\"\n"
            + "sata0:0.present = \"TRUE\"\n");

        VmxConfigEditor.IsCdromImageMounted(vmx, iso).Should().BeTrue();
        VmxConfigEditor.IsCdromImageMounted(vmx, other).Should().BeFalse();
    }

    [Fact]
    public void Vmx_Cdrom_Mount_Detection_Requires_Cdrom_Device_Type()
    {
        using var workspace = new TestWorkspace();
        var iso = workspace.CreateFile("install.iso", "iso");
        var vmx = workspace.CreateFile("vm.vmx", "sata0:0.fileName = \"" + iso + "\"\n");

        VmxConfigEditor.IsCdromImageMounted(vmx, iso).Should().BeFalse();
    }

    [Fact]
    public void Vmx_GetBootOrder_Returns_Current_Value()
    {
        using var workspace = new TestWorkspace();
        var vmx = workspace.CreateFile("vm.vmx", "memsize = \"4096\"\nbios.bootOrder = \"hdd\"\n");

        VmxConfigEditor.GetBootOrder(vmx).Should().Be("hdd");
    }

    [Fact]
    public void Vmx_GetBootOrder_Returns_Null_When_Key_Absent()
    {
        using var workspace = new TestWorkspace();
        var vmx = workspace.CreateFile("vm.vmx", "memsize = \"4096\"\n");

        VmxConfigEditor.GetBootOrder(vmx).Should().BeNull();
    }

    [Fact]
    public void FailureMessage_Prefers_Stderr_And_Appends_Stdout()
    {
        var message = StageRunner.FailureMessage(new ProcessResult(
            1, "磁盘 0 出现错误", "拒绝访问。", TimeSpan.Zero));

        message.Should().Contain("stderr：拒绝访问。").And.Contain("stdout：磁盘 0 出现错误");
        message.IndexOf("stderr", StringComparison.Ordinal)
            .Should().BeLessThan(message.IndexOf("stdout", StringComparison.Ordinal));
    }

    [Fact]
    public void FailureMessage_Falls_Back_To_Stdout_When_Stderr_Empty()
    {
        StageRunner.FailureMessage(new ProcessResult(
                1, "Virtual Disk Service 错误", "", TimeSpan.Zero))
            .Should().Be("stdout：Virtual Disk Service 错误");
    }

    [Fact]
    public void FailureMessage_Returns_Placeholder_When_No_Output()
    {
        StageRunner.FailureMessage(new ProcessResult(1, "", "  ", TimeSpan.Zero))
            .Should().Be("（无输出）");
    }
}
