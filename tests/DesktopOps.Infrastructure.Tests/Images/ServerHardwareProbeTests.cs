using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class ServerHardwareProbeTests
{
    private const string DesktopOutput = """
        DESKTOPOPS_HW_CPU=Intel(R) Core(TM) i9-9900K CPU @ 3.60GHz
        DESKTOPOPS_HW_CS_MFR=ASUSTeK COMPUTER INC.
        DESKTOPOPS_HW_CS_MODEL=System Product Name
        DESKTOPOPS_HW_BB_MFR=ASUSTeK COMPUTER INC.
        DESKTOPOPS_HW_BB_PRODUCT=PRIME Z790-P
        DESKTOPOPS_HW_BIOS_MFR=American Megatrends Inc.
        """;

    private const string ServerOutput = """
        DESKTOPOPS_HW_CPU=Intel(R) Xeon(R) Gold 6230R CPU @ 2.10GHz
        DESKTOPOPS_HW_CS_MFR=Dell Inc.
        DESKTOPOPS_HW_CS_MODEL=PowerEdge R740
        DESKTOPOPS_HW_BB_MFR=Dell Inc.
        DESKTOPOPS_HW_BB_PRODUCT=0H5C5F
        DESKTOPOPS_HW_BIOS_MFR=Dell Inc.
        """;

    private const string VmwareOutput = """
        DESKTOPOPS_HW_CPU=Intel(R) Xeon(R) Gold 6230R CPU @ 2.10GHz
        DESKTOPOPS_HW_CS_MFR=VMware, Inc.
        DESKTOPOPS_HW_CS_MODEL=VMware Virtual Platform
        DESKTOPOPS_HW_BB_MFR=Intel Corporation
        DESKTOPOPS_HW_BB_PRODUCT=440BX Desktop Reference Platform
        DESKTOPOPS_HW_BIOS_MFR=VMware, Inc.
        """;

    [Fact]
    public void Parse_Extracts_All_Fields()
    {
        var info = HardwarePlatformParser.ParsePowerShellOutput(ServerOutput);

        info.Should().NotBeNull();
        info!.CpuName.Should().Contain("Xeon");
        info.SystemProduct.Should().Be("PowerEdge R740");
        info.BoardProduct.Should().Be("0H5C5F");
        info.BiosVendor.Should().Be("Dell Inc.");
    }

    [Fact]
    public void Parse_Returns_Null_On_Garbage()
    {
        HardwarePlatformParser.ParsePowerShellOutput("hello world").Should().BeNull();
        HardwarePlatformParser.ParsePowerShellOutput(null).Should().BeNull();
        HardwarePlatformParser.ParsePowerShellOutput(string.Empty).Should().BeNull();
    }

    [Theory]
    [InlineData("VMware, Inc.")]
    [InlineData("VMware Virtual Platform")]
    [InlineData("Microsoft Corporation Virtual Machine")]
    [InlineData("innotek GmbH")]
    [InlineData("QEMU")]
    [InlineData("Oracle VirtualBox")]
    [InlineData("Xen")]
    [InlineData("KVM")]
    [InlineData("Parallels Software International")]
    [InlineData("QEMU Virtual CPU version 2.5+")]
    public void Virtual_Platforms_Are_Detected(string text)
    {
        HardwarePlatformParser.IsVirtualPlatform(text).Should().BeTrue();
    }

    [Theory]
    [InlineData("ASUSTeK COMPUTER INC.")]
    [InlineData("System Product Name")]
    [InlineData("Intel(R) Core(TM) i9-9900K")]
    public void Non_Virtual_Texts_Are_Not_Detected(string text)
    {
        HardwarePlatformParser.IsVirtualPlatform(text).Should().BeFalse();
    }

    [Theory]
    [InlineData("Intel(R) Xeon(R) Gold 6230R CPU @ 2.10GHz")]
    [InlineData("AMD EPYC 7302 16-Core Processor")]
    [InlineData("AMD Opteron 6344")]
    [InlineData("Intel(R) Itanium(R) Processor 9760")]
    public void Server_Cpus_Are_Detected(string cpu)
    {
        HardwarePlatformParser.IsServerProcessor(cpu).Should().BeTrue();
    }

    [Theory]
    [InlineData("Intel(R) Core(TM) i9-9900K CPU @ 3.60GHz")]
    [InlineData("AMD Ryzen 5 3600 6-Core Processor")]
    [InlineData("Intel(R) Pentium(R) Gold G6400")]
    public void Consumer_Cpus_Are_Not_Server(string cpu)
    {
        HardwarePlatformParser.IsServerProcessor(cpu).Should().BeFalse();
    }

    [Theory]
    [InlineData("Supermicro", "X11DPH-T")]
    [InlineData("Intel Corporation", "S2600CW2")]
    [InlineData("Dell Inc.", "PowerEdge R740")]
    [InlineData("HP", "ProLiant DL380 Gen10")]
    [InlineData("Lenovo", "ThinkSystem SR650")]
    [InlineData("TYAN", "S7100AG2NR")]
    public void Server_Boards_Are_Detected(string manufacturer, string product)
    {
        HardwarePlatformParser.IsServerMotherboard(manufacturer, product).Should().BeTrue();
    }

    [Theory]
    [InlineData("ASUSTeK COMPUTER INC.", "PRIME Z790-P")]
    [InlineData("Gigabyte Technology Co., Ltd.", "B760M AORUS ELITE AX")]
    [InlineData("MSI", "MPG B550 GAMING PLUS")]
    public void Consumer_Boards_Are_Not_Server(string manufacturer, string product)
    {
        HardwarePlatformParser.IsServerMotherboard(manufacturer, product).Should().BeFalse();
    }

    [Fact]
    public void Desktop_Platform_Is_Not_Server()
    {
        var info = HardwarePlatformParser.ParsePowerShellOutput(DesktopOutput)!;

        info.IsVirtualMachine.Should().BeFalse();
        info.IsServerProcessor.Should().BeFalse();
        info.IsServerMotherboard.Should().BeFalse();
        info.IsServerPlatform.Should().BeFalse();
    }

    [Fact]
    public void Server_Platform_Is_Detected()
    {
        var info = HardwarePlatformParser.ParsePowerShellOutput(ServerOutput)!;

        info.IsVirtualMachine.Should().BeFalse();
        info.IsServerProcessor.Should().BeTrue();
        info.IsServerMotherboard.Should().BeTrue();
        info.IsServerPlatform.Should().BeTrue();
    }

    [Fact]
    public void Vmware_Platform_Is_Detected_As_Virtual_Even_With_Xeon_Cpu()
    {
        var info = HardwarePlatformParser.ParsePowerShellOutput(VmwareOutput)!;

        info.IsVirtualMachine.Should().BeTrue();
        info.IsServerProcessor.Should().BeTrue();
    }

    [Fact]
    public async Task Probe_Returns_Parsed_Info_From_Runner()
    {
        var runner = new Mock<IProcessRunner>();
        runner
            .Setup(instance => instance.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, ServerOutput, string.Empty, TimeSpan.Zero));
        var probe = new ServerHardwareProbe(runner.Object);

        var info = await probe.TryGetAsync();

        info.Should().NotBeNull();
        info!.IsServerPlatform.Should().BeTrue();
    }

    [Fact]
    public async Task Probe_Returns_Null_On_Failed_Run()
    {
        var runner = new Mock<IProcessRunner>();
        runner
            .Setup(instance => instance.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(1, string.Empty, "boom", TimeSpan.Zero));
        var probe = new ServerHardwareProbe(runner.Object);

        var info = await probe.TryGetAsync();

        info.Should().BeNull();
    }
}
