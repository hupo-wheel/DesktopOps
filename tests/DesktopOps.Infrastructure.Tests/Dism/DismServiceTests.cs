using DesktopOps.Infrastructure.Dism;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Dism;

public sealed class DismServiceTests
{
    [Fact]
    public async Task GetWimInfo_Builds_Arguments_And_Parses_Output()
    {
        using var workspace = new TestWorkspace();
        var wimPath = workspace.CreateFile("install.wim");
        ProcessRequest? captured = null;
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ProcessRequest, CancellationToken>((request, _) => captured = request)
            .ReturnsAsync(new ProcessResult(0, SampleWimOutput.TwoImages, string.Empty, TimeSpan.FromMilliseconds(10)));
        var service = new DismService(runner.Object);

        var info = await service.GetWimInfoAsync(wimPath);

        captured.Should().NotBeNull();
        captured!.FileName.Should().Be("dism.exe");
        captured.Arguments.Should().Equal("/English", "/Get-WimInfo", $"/WimFile:{wimPath}");
        info.WimPath.Should().Be(wimPath);
        info.Images.Should().HaveCount(2);
        info.Images[0].Name.Should().Be("Windows 11 Pro");
    }

    [Fact]
    public async Task GetWimInfo_With_Index_Adds_Index_Argument()
    {
        using var workspace = new TestWorkspace();
        var wimPath = workspace.CreateFile("install.wim");
        ProcessRequest? captured = null;
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ProcessRequest, CancellationToken>((request, _) => captured = request)
            .ReturnsAsync(new ProcessResult(0, SampleWimOutput.TwoImages, string.Empty, TimeSpan.FromMilliseconds(5)));
        var service = new DismService(runner.Object);

        await service.GetWimInfoAsync(wimPath, imageIndex: 2);

        captured.Should().NotBeNull();
        captured!.Arguments.Should().Contain("/Index:2");
    }

    [Fact]
    public async Task GetWimInfo_Throws_DismException_On_Failure()
    {
        using var workspace = new TestWorkspace();
        var wimPath = workspace.CreateFile("install.wim");
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(87, string.Empty, "image not found", TimeSpan.FromMilliseconds(5)));
        var service = new DismService(runner.Object);

        Func<Task> action = () => service.GetWimInfoAsync(wimPath);

        await action.Should().ThrowAsync<DismException>()
            .Where(exception => exception.ExitCode == 87);
    }

    [Fact]
    public async Task AddDriver_DryRun_Returns_Plan_Without_Executing()
    {
        using var workspace = new TestWorkspace();
        var mountPath = workspace.CreateDirectory("mount");
        var driverPath = workspace.CreateDirectory("drivers");
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var service = new DismService(runner.Object);

        var result = await service.AddDriverAsync(
            mountPath,
            driverPath,
            recurse: true,
            new DismExecutionOptions());

        result.Executed.Should().BeFalse();
        result.DryRun.Should().BeTrue();
        result.Blocked.Should().BeFalse();
        result.Succeeded.Should().BeTrue();
        result.CommandLine.Should().Contain("/Add-Driver");
        result.CommandLine.Should().Contain("/Recurse");
        result.CommandLine.Should().Contain($"/Driver:{driverPath}");
        runner.Verify(
            item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task AddDriver_Blocks_When_Mutation_Not_Authorized()
    {
        using var workspace = new TestWorkspace();
        var mountPath = workspace.CreateDirectory("mount");
        var driverPath = workspace.CreateFile("driver.inf", "; test");
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var service = new DismService(runner.Object);

        var result = await service.AddDriverAsync(
            mountPath,
            driverPath,
            recurse: false,
            new DismExecutionOptions(DryRun: false, AllowMutatingOperations: false));

        result.Executed.Should().BeFalse();
        result.Blocked.Should().BeTrue();
        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("AllowMutatingOperations");
        runner.Verify(
            item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task AddDriver_Executes_When_Explicitly_Authorized()
    {
        using var workspace = new TestWorkspace();
        var mountPath = workspace.CreateDirectory("mount");
        var driverPath = workspace.CreateDirectory("drivers");
        ProcessRequest? captured = null;
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ProcessRequest, CancellationToken>((request, _) => captured = request)
            .ReturnsAsync(new ProcessResult(0, "driver added", string.Empty, TimeSpan.FromMilliseconds(12)));
        var service = new DismService(runner.Object);

        var result = await service.AddDriverAsync(
            mountPath,
            driverPath,
            recurse: true,
            new DismExecutionOptions(DryRun: false, AllowMutatingOperations: true));

        result.Executed.Should().BeTrue();
        result.Succeeded.Should().BeTrue();
        result.ExitCode.Should().Be(0);
        captured.Should().NotBeNull();
        captured!.Arguments.Should().Contain("/Add-Driver");
        captured.Arguments.Should().Contain("/Recurse");
    }

    [Fact]
    public async Task AddPackage_DryRun_Returns_Plan_Without_Executing()
    {
        using var workspace = new TestWorkspace();
        var mountPath = workspace.CreateDirectory("mount");
        var packagePath = workspace.CreateFile("update.msu", "test");
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var service = new DismService(runner.Object);

        var result = await service.AddPackageAsync(
            mountPath,
            packagePath,
            new DismExecutionOptions());

        result.Executed.Should().BeFalse();
        result.DryRun.Should().BeTrue();
        result.CommandLine.Should().Contain("/Add-Package");
        result.CommandLine.Should().Contain($"/PackagePath:{packagePath}");
        runner.Verify(
            item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task AddPackage_Executes_When_Explicitly_Authorized()
    {
        using var workspace = new TestWorkspace();
        var mountPath = workspace.CreateDirectory("mount");
        var packagePath = workspace.CreateFile("update.msu", "test");
        ProcessRequest? captured = null;
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ProcessRequest, CancellationToken>((request, _) => captured = request)
            .ReturnsAsync(new ProcessResult(0, "package added", string.Empty, TimeSpan.FromMilliseconds(8)));
        var service = new DismService(runner.Object);

        var result = await service.AddPackageAsync(
            mountPath,
            packagePath,
            new DismExecutionOptions(DryRun: false, AllowMutatingOperations: true));

        result.Executed.Should().BeTrue();
        result.Succeeded.Should().BeTrue();
        captured.Should().NotBeNull();
        captured!.Arguments.Should().Contain("/Add-Package");
        captured.Arguments.Should().Contain($"/PackagePath:{packagePath}");
    }
}
