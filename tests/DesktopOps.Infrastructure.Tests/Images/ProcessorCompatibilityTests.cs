using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class ProcessorCompatibilityTests
{
    [Theory]
    [InlineData("AMD Ryzen 5 3600 6-Core Processor")]
    [InlineData("AMD Ryzen 7 5800X3D 8-Core Processor")]
    [InlineData("AMD Ryzen 9 7950X 16-Core Processor")]
    [InlineData("AMD Ryzen AI 9 HX 370 w/ Radeon 890M")]
    public void Ryzen_Is_Detected_As_Unsupported_For_Legacy_Windows(string brand)
    {
        var processor = ProcessorBrandParser.Parse(brand);

        processor.IsAmdRyzen.Should().BeTrue();
        processor.LacksLegacyWindowsDrivers.Should().BeTrue();
        processor.FamilyText.Should().Contain("锐龙");
    }

    [Theory]
    [InlineData("Intel(R) Core(TM) i7-8700K CPU @ 3.70GHz", 8)]
    [InlineData("Intel(R) Core(TM) i9-9900K CPU @ 3.60GHz", 9)]
    [InlineData("Intel(R) Core(TM) i5-8265U CPU @ 1.60GHz", 8)]
    [InlineData("Intel(R) Core(TM) i5-1035G1 CPU @ 1.00GHz", 10)]
    [InlineData("Intel(R) Core(TM) i5-10400 CPU @ 2.90GHz", 10)]
    [InlineData("11th Gen Intel(R) Core(TM) i7-1165G7 @ 2.80GHz", 11)]
    [InlineData("Intel(R) Core(TM) i7-1260P", 12)]
    [InlineData("12th Gen Intel(R) Core(TM) i7-12700K", 12)]
    [InlineData("13th Gen Intel(R) Core(TM) i5-13600K", 13)]
    [InlineData("Intel(R) Core(TM) i7-14700K", 14)]
    public void Intel_Core_Eighth_Gen_And_Above_Is_Unsupported(string brand, int generation)
    {
        var processor = ProcessorBrandParser.Parse(brand);

        processor.IntelCoreGeneration.Should().Be(generation);
        processor.LacksLegacyWindowsDrivers.Should().Be(generation >= 8);
    }

    [Theory]
    [InlineData("Intel(R) Core(TM) i7-4790K CPU @ 4.00GHz", 4)]
    [InlineData("Intel(R) Core(TM) i3-6100 CPU @ 3.70GHz", 6)]
    [InlineData("Intel(R) Core(TM) i7-7600U CPU @ 2.80GHz", 7)]
    public void Older_Intel_Core_Is_Not_Affected(string brand, int generation)
    {
        var processor = ProcessorBrandParser.Parse(brand);

        processor.IntelCoreGeneration.Should().Be(generation);
        processor.LacksLegacyWindowsDrivers.Should().BeFalse();
    }

    [Fact]
    public void Core_Ultra_Is_Detected_As_Unsupported()
    {
        var processor = ProcessorBrandParser.Parse("Intel(R) Core(TM) Ultra 7 155H");

        processor.IsIntelCoreUltra.Should().BeTrue();
        processor.LacksLegacyWindowsDrivers.Should().BeTrue();
        processor.FamilyText.Should().Contain("Ultra");
    }

    [Theory]
    [InlineData("AMD Athlon Silver 3050U with Radeon Graphics")]
    [InlineData("Intel(R) Xeon(R) W-2295 CPU @ 3.00GHz")]
    [InlineData("Intel(R) Pentium(R) Gold G6400 CPU @ 4.00GHz")]
    public void Non_Ryzen_Non_Core_Processors_Are_Not_Affected(string brand)
    {
        ProcessorBrandParser.Parse(brand).LacksLegacyWindowsDrivers.Should().BeFalse();
    }

    [Fact]
    public void Warning_For_Win81_Mentions_No_Driver_And_Caution()
    {
        var processor = ProcessorBrandParser.Parse("AMD Ryzen 5 3600 6-Core Processor");

        var message = processor.LegacyWindowsInstallWarning(new ImageOsInfo(6, 3, 9600));

        message.Should().Contain("Windows 8.1")
            .And.Contain("没有可用的官方驱动程序")
            .And.Contain("请谨慎选择");
    }

    [Fact]
    public void Warning_For_Win7_Mentions_Driver_Injection_And_Csm()
    {
        var processor = ProcessorBrandParser.Parse("Intel(R) Core(TM) i5-10400 CPU @ 2.90GHz");

        var message = processor.LegacyWindowsInstallWarning(new ImageOsInfo(6, 1, 7601));

        message.Should().Contain("Windows 7").And.Contain("USB 3.0").And.Contain("CSM");
    }

    [Fact]
    public void Reg_Output_Brand_Value_Is_Extracted()
    {
        const string Output = """

            HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0
                ProcessorNameString    REG_SZ    AMD Ryzen 7 5800X 8-Core Processor
                Identifier    REG_SZ    AuthenticAMD Family 0x19

            """;

        ProcessorBrandParser.ParseProcessorNameString(Output)
            .Should().Be("AMD Ryzen 7 5800X 8-Core Processor");
    }

    [Fact]
    public void Reg_Output_Without_Name_Returns_Null()
    {
        ProcessorBrandParser.ParseProcessorNameString("错误: 系统找不到指定的注册表项或值。")
            .Should().BeNull();
    }

    [Fact]
    public async Task Probe_Reads_Brand_Via_Reg_Query()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(
                It.Is<ProcessRequest>(request => request.FileName == "reg.exe"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(
                0,
                @"    ProcessorNameString    REG_SZ    Intel(R) Core(TM) i7-8700K CPU @ 3.70GHz",
                string.Empty,
                TimeSpan.Zero));

        var processor = await new ProcessorProbe(runner.Object).TryGetAsync();

        processor.Should().NotBeNull();
        processor!.IntelCoreGeneration.Should().Be(8);
        processor.LacksLegacyWindowsDrivers.Should().BeTrue();
    }

    [Fact]
    public async Task Probe_Failure_Returns_Null()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(1, string.Empty, "拒绝访问", TimeSpan.Zero));

        var processor = await new ProcessorProbe(runner.Object).TryGetAsync();

        processor.Should().BeNull();
    }

    [Theory]
    [InlineData(6, 1, true)]
    [InlineData(6, 2, true)]
    [InlineData(6, 3, true)]
    [InlineData(6, 0, false)]
    [InlineData(10, 0, false)]
    public void Legacy_Platform_Window_Is_Seven_Through_Eight_One(int major, int minor, bool expected)
    {
        new ImageOsInfo(major, minor, 0).IsLegacyWindowsPlatform.Should().Be(expected);
    }
}
