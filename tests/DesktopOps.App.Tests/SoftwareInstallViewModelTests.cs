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

    [Fact]
    public void Api_Download_With_ManualDownload_Install_Shows_Download_Button_And_Is_Not_Auto_Installable()
    {
        var catalogItem = CreateItem(downloadKind: "api", installKind: "manualDownload", manualDownload: true);
        var vm = new SoftwareItemViewModel(catalogItem, new StringResources(), (_, _) => { });

        vm.NeedsDownload.Should().BeTrue();
        vm.IsManualEntry.Should().BeFalse();
        vm.ActionText.Should().Be("Software.DownloadButton");
        SoftwareInstallViewModel.IsAutoInstallable(catalogItem).Should().BeFalse();
    }

    [Fact]
    public void Api_Download_With_Exe_Install_Shows_Download_Button_And_Is_Auto_Installable()
    {
        var catalogItem = CreateItem(downloadKind: "api", installKind: "exe", manualDownload: false);
        var vm = new SoftwareItemViewModel(catalogItem, new StringResources(), (_, _) => { });

        vm.NeedsDownload.Should().BeTrue();
        vm.IsManualEntry.Should().BeFalse();
        vm.ActionText.Should().Be("Software.DownloadButton");
        SoftwareInstallViewModel.IsAutoInstallable(catalogItem).Should().BeTrue();
    }

    [Fact]
    public async Task Selecting_Input_Method_Deselects_Other_Input_Methods_In_Same_Selection_Group()
    {
        var items = new[]
        {
            CreateItem("wechat-input", "微信输入法", downloadKind: "direct", installKind: "manualDownload", manualDownload: true, selectionGroup: "input-method"),
            CreateItem("qianwen-ime", "千问输入法", downloadKind: "api", installKind: "manualDownload", manualDownload: true, selectionGroup: "input-method"),
            CreateItem("doubao-ime", "豆包输入法", downloadKind: "api", installKind: "manualDownload", manualDownload: true, selectionGroup: "input-method"),
            CreateItem("7zip", "7-Zip", downloadKind: "winget", installKind: "winget")
        };
        var provider = new Mock<ISoftwareCatalogProvider>();
        provider.Setup(p => p.GetCatalogAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SoftwareCatalogResult(true, "已加载 4 项", items));
        var planner = new Mock<ISoftwarePlanner>(MockBehavior.Strict);
        var install = new Mock<ISoftwareInstallService>(MockBehavior.Strict);
        var status = new Mock<ISoftwareStatusService>();
        status.Setup(s => s.InspectAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SoftwareInspectionResult(true, "检测完成", []));
        var vm = new SoftwareInstallViewModel(
            provider.Object,
            planner.Object,
            install.Object,
            status.Object,
            new StringResources());

        await vm.LoadAsync();

        var wechat = vm.Items.Single(item => item.Id == "wechat-input");
        var qianwen = vm.Items.Single(item => item.Id == "qianwen-ime");
        var doubao = vm.Items.Single(item => item.Id == "doubao-ime");

        wechat.IsSelected = true;
        wechat.IsSelected.Should().BeTrue();
        qianwen.IsSelected.Should().BeFalse();
        doubao.IsSelected.Should().BeFalse();

        qianwen.IsSelected = true;
        wechat.IsSelected.Should().BeFalse("同一互斥单选组只能保留一项");
        doubao.IsSelected.Should().BeFalse();
        qianwen.IsSelected.Should().BeTrue();

        doubao.IsSelected = true;
        wechat.IsSelected.Should().BeFalse();
        qianwen.IsSelected.Should().BeFalse();
        doubao.IsSelected.Should().BeTrue();
    }

    private static SoftwareCatalogItem CreateItem(
        string id = "demo",
        string name = "Demo",
        string downloadKind = "api",
        string installKind = "manualDownload",
        bool manualDownload = false,
        string? selectionGroup = null)
        => new(id, name, "Test", "latest", "办公与 AI", "desc", "src")
        {
            Group = "AI 编程",
            Phase = 2,
            PhaseName = "P2 办公与 AI",
            SelectionGroup = selectionGroup,
            DownloadKind = downloadKind,
            InstallKind = installKind,
            ManualDownload = manualDownload
        };
}
