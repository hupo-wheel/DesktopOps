using DesktopOps.App.Services;
using DesktopOps.App.ViewModels;
using DesktopOps.Core.Software;
using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;
using Moq;

namespace DesktopOps.App.Tests;

public sealed class PostInstallSoftwareViewModelTests
{
    [Fact]
    public async Task LoadAsync_Is_NonBlocking_And_Seeds_Only_AutoInstallable_Defaults()
    {
        var items = new[]
        {
            Item("auto", defaultSelected: true),
            Item("manual", downloadKind: "manual", installKind: "manual", defaultSelected: true),
            Item("dep", defaultSelected: false)
        };
        var gate = new TaskCompletionSource<SoftwareCatalogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new Mock<ISoftwareCatalogProvider>();
        provider.Setup(p => p.GetCatalogAsync(It.IsAny<CancellationToken>())).Returns(gate.Task);
        using var temp = new TempDirectory();
        var session = new WizardSession();
        var vm = new PostInstallSoftwareViewModel(session, new DeploymentDraftStore(temp.Path), provider.Object);

        var loading = vm.LoadAsync();
        vm.IsBusy.Should().BeTrue("目录任务未完成时 LoadAsync 应立即返回而不阻塞调用线程");
        vm.Groups.Should().BeEmpty();

        gate.SetResult(new SoftwareCatalogResult(true, "ok", items));
        await loading;

        vm.IsBusy.Should().BeFalse();
        vm.Groups.Should().ContainSingle().Which.Items.Should().HaveCount(3);
        vm.Groups[0].Items.Single(i => i.Id == "auto").IsChecked.Should().BeTrue();
        vm.Groups[0].Items.Single(i => i.Id == "manual").IsChecked.Should().BeFalse();
        vm.Groups[0].Items.Single(i => i.Id == "manual").CanToggle.Should().BeFalse();
    }

    [Fact]
    public async Task Toggle_MutualExclusion_And_DependencyClosure_Update_Session_And_Draft()
    {
        var items = new[]
        {
            Item("browser-a", selectionGroup: "browser"),
            Item("browser-b", selectionGroup: "browser"),
            Item("dep", defaultSelected: false)
        };
        var provider = new Mock<ISoftwareCatalogProvider>();
        provider.Setup(p => p.GetCatalogAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SoftwareCatalogResult(true, "ok", items));
        using var temp = new TempDirectory();
        var session = new WizardSession { SoftwareSelection = ["browser-a"] };
        var drafts = new DeploymentDraftStore(temp.Path);
        var vm = new PostInstallSoftwareViewModel(session, drafts, provider.Object);
        await vm.LoadAsync();

        var byId = vm.Groups.SelectMany(g => g.Items).ToDictionary(i => i.Id);
        byId["browser-b"].IsChecked = true;

        session.SoftwareSelection.Should().Contain("browser-b").And.NotContain("browser-a");
        byId["browser-a"].IsChecked.Should().BeFalse();
        byId["dep"].IsChecked.Should().BeTrue("依赖闭包应自动带上 dep");
        byId["dep"].CanToggle.Should().BeFalse("自动随带依赖不能单独取消");

        byId["browser-b"].IsChecked = false;
        session.SoftwareSelection.Should().NotContain("browser-b").And.NotContain("dep");
    }

    [Fact]
    public async Task ResolveEffectiveSelection_Preserves_Explicit_Empty_Selection()
    {
        var provider = new Mock<ISoftwareCatalogProvider>();
        var session = new WizardSession { SoftwareSelection = [] };

        var selected = await PostInstallSoftwareViewModel.ResolveEffectiveSelectionAsync(session, provider.Object);

        selected.Should().BeEmpty();
        provider.Verify(p => p.GetCatalogAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task LoadAsync_Records_Unavailable_Catalog_And_Does_Not_Overwrite_Selection()
    {
        var provider = new Mock<ISoftwareCatalogProvider>();
        provider.Setup(p => p.GetCatalogAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SoftwareCatalogResult(false, "软件目录加载失败：清单损坏", []));
        using var temp = new TempDirectory();
        var session = new WizardSession { SoftwareSelection = ["keep-me"] };
        var vm = new PostInstallSoftwareViewModel(session, new DeploymentDraftStore(temp.Path), provider.Object);

        await vm.LoadAsync();

        vm.IsCatalogAvailable.Should().BeFalse();
        vm.CatalogError.Should().Contain("清单损坏");
        vm.StatusText.Should().Contain("清单损坏");
        vm.CanOperate.Should().BeFalse();
        vm.Groups.Should().BeEmpty();
        vm.SaveSelection().Should().Equal("keep-me");
        provider.Verify(p => p.GetCatalogAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    private static SoftwareCatalogItem Item(
        string id,
        string downloadKind = "direct",
        string installKind = "exe",
        bool defaultSelected = false,
        string? selectionGroup = null)
        => new(id, id, "publisher", "1.0", "工具", "desc", "direct")
        {
            DownloadKind = downloadKind,
            InstallKind = installKind,
            DefaultSelected = defaultSelected,
            SelectionGroup = selectionGroup,
            DependsOn = id == "browser-b" ? ["dep"] : []
        };

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "desktopops-vm-tests-" + Guid.NewGuid().ToString("N"));
        public TempDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true); }
    }
}
