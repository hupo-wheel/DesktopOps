using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using DesktopOps.Core.Software;
using FluentAssertions;
using Moq;

namespace DesktopOps.App.Tests;

public sealed class SoftwareInstallViewModelTests
{
    [Fact]
    public async Task Unavailable_Catalog_Blocks_Install_Plan_Download_Update_And_Status_Calls()
    {
        var provider = new Mock<ISoftwareCatalogProvider>();
        provider.Setup(p => p.GetCatalogAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SoftwareCatalogResult(false, "软件目录加载失败：timeoutMinutes 必须在 1-240", []));
        var planner = new Mock<ISoftwarePlanner>(MockBehavior.Strict);
        var install = new Mock<ISoftwareInstallService>(MockBehavior.Strict);
        var status = new Mock<ISoftwareStatusService>(MockBehavior.Strict);
        var vm = new SoftwareInstallViewModel(
            provider.Object,
            planner.Object,
            install.Object,
            status.Object,
            new StringResources());

        await vm.LoadAsync();

        vm.IsCatalogAvailable.Should().BeFalse();
        vm.CatalogError.Should().Contain("timeoutMinutes");
        vm.Items.Should().BeEmpty();
        vm.CanOperate.Should().BeFalse();
        vm.StatusText.Should().Contain("timeoutMinutes");

        await vm.InstallAsync();
        await vm.PlanAsync();
        await vm.DownloadSelectedAsync();
        await vm.UpdateAllAsync();
        var summary = await vm.InstallPostDeploySelectionAsync(["demo"]);

        summary.Installed.Should().Be(0);
        summary.Message.Should().Contain("timeoutMinutes");
        provider.Verify(p => p.GetCatalogAsync(It.IsAny<CancellationToken>()), Times.Once);
        planner.VerifyNoOtherCalls();
        install.VerifyNoOtherCalls();
        status.VerifyNoOtherCalls();
    }
}
