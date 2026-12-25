using DesktopOps.Core.Software;
using DesktopOps.Infrastructure.Software;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Software;

public sealed class SoftwareCatalogTests
{
    [Fact]
    public void Loads_Repository_Catalog_With_Required_Rules()
    {
        var document = SoftwareCatalogManifestLoader.Load(FindCatalogPath());

        document.Kind.Should().Be("desktopops.software-catalog");
        document.Items.Should().HaveCountGreaterThan(40);
        document.Items.Select(item => item.Id).Should().Contain(
            ["vcredist-2005-x86", "vcredist-2015-x64", "directx-runtime", "xna-framework", "openal-runtime",
             "physx-runtime", "dotnet-desktop-runtime-8", "windows-app-runtime", "virtualbox", "wireshark",
             "winpcap", "7zip", "vutron-music", "splayer-next", "piliplus", "mydouyin", "watt-toolkit",
             "starward", "haiyu", "ww-climanager", "steam", "ensp", "ensp-vbox-shim", "python", "vscode",
             "adb-platform-tools", "nyaterm", "mobaXterm".ToLowerInvariant(), "xshell", "securecrt"]);
        document.Items.Select(item => item.Id).Should().NotContain("grlpackage");

        var defaults = document.Items.Where(item => item.DefaultSelected == true).Select(item => item.Id).ToList();
        defaults.Should().BeEquivalentTo(
            ["vcredist-2005-x86", "vcredist-2005-x64", "vcredist-2008-x86", "vcredist-2008-x64",
             "vcredist-2010-x86", "vcredist-2010-x64", "vcredist-2012-x86", "vcredist-2012-x64",
             "vcredist-2013-x86", "vcredist-2013-x64", "vcredist-2015-x86", "vcredist-2015-x64",
             "directx-runtime", "xna-framework", "openal-runtime", "physx-runtime",
             "dotnet-desktop-runtime-8", "dotnet-desktop-runtime-10", "windows-app-runtime", "watt-toolkit"]);

        var devTools = document.Items.Where(item => item.IsDeveloperTool == true).ToList();
        devTools.Should().NotBeEmpty();
        devTools.Should().OnlyContain(item => item.Phase >= 6 && item.DefaultSelected != true);
        devTools.Select(item => item.Id).Should().Contain(["python", "vscode", "visual-studio-2026-community", "jetbrains", "nodejs", "coreutils", "powershell-7", "clink", "adb-platform-tools", "nyaterm", "mobaXterm".ToLowerInvariant(), "xshell", "securecrt"]);

        var ww = document.Items.Single(item => item.Id == "ww-climanager");
        ww.Phase.Should().Be(7);
        ww.DependsOn.Should().Contain(["python", "haiyu"]);
        ww.AutoSelectWith.Should().Contain("haiyu");

        var ensp = document.Items.Single(item => item.Id == "ensp");
        ensp.Phase.Should().Be(5);
        ensp.DependsOn.Should().Contain(["virtualbox", "wireshark", "winpcap"]);

        document.RoutePolicy!.GithubMirrors.Should().Contain(mirror => mirror.Id == "direct" && mirror.Prefix == string.Empty);
        document.RoutePolicy.GithubMirrors.Should().HaveCountGreaterThanOrEqualTo(2);
        document.RoutePolicy.Mirrors.Should().NotBeEmpty("BGP 选路需要通用镜像候选");
        document.Items.Single(item => item.Id == "ensp-vbox-shim").Install!.Kind.Should().Be("powershellBundle");
        document.Items.Single(item => item.Id == "nte-official").PostInstall!.DesktopShortcutRenames
            .Should().ContainSingle(rename => rename.From == "异环" && rename.To == "異環");
    }

    [Fact]
    public async Task Provider_Returns_Ordered_Catalog()
    {
        var provider = new ManifestSoftwareCatalogProvider(FindCatalogPath());

        var result = await provider.GetCatalogAsync();

        result.Available.Should().BeTrue();
        result.Items.Should().NotBeEmpty();
        result.Items.Select(item => item.Phase).Should().BeInAscendingOrder();
        result.Items.Should().OnlyContain(item => !string.IsNullOrWhiteSpace(item.PhaseName));
        result.Items.Single(item => item.Id == "nyaterm").IsDeveloperTool.Should().BeTrue();
        result.Items.Single(item => item.Id == "steam").Group.Should().Be("游戏平台");
        result.Items.Single(item => item.Id == "potplayer").DownloadKind.Should().Be("direct");
        result.Items.Single(item => item.Id == "steam").DownloadKind.Should().Be("direct");
        result.Items.Single(item => item.Id == "vmware-workstation").ManualDownload.Should().BeTrue();
        result.Items.Single(item => item.Id == "vmware-workstation").ManualUrl.Should().Contain("vmware.com");
    }

    [Fact]
    public async Task Planner_Adds_Ensp_Prerequisites_And_Sorts_By_Phase()
    {
        var plan = await new SoftwarePlanner(FindCatalogPath())
            .PlanAsync(new SoftwareSelectionRequest(["ensp"]));

        plan.Valid.Should().BeTrue();
        plan.Steps.Select(step => step.PackageId).Should().Contain(
            ["virtualbox", "wireshark", "winpcap", "ensp", "ensp-vbox-shim", "ensp-loopback"]);
        plan.Steps.Select(step => step.Phase).Should().BeInAscendingOrder();
        plan.Steps.Where(step => step.Phase == 1).Select(step => step.PackageId)
            .Should().Equal(["virtualbox", "wireshark", "winpcap"]);
    }

    [Fact]
    public async Task Planner_Defers_Ww_CliManager_After_Development_And_Adds_Python()
    {
        var plan = await new SoftwarePlanner(FindCatalogPath())
            .PlanAsync(new SoftwareSelectionRequest(["haiyu"]));

        plan.Valid.Should().BeTrue();
        var ids = plan.Steps.Select(step => step.PackageId).ToList();
        ids.Should().Contain(["haiyu", "python", "ww-climanager"]);
        ids.IndexOf("haiyu").Should().BeLessThan(ids.IndexOf("python"));
        ids.IndexOf("python").Should().BeLessThan(ids.IndexOf("ww-climanager"));
        plan.Steps.Single(step => step.PackageId == "python").Phase.Should().Be(6);
        plan.Steps.Single(step => step.PackageId == "ww-climanager").Phase.Should().Be(7);
    }

    [Fact]
    public async Task Planner_Allows_Excluding_Auto_Ww_CliManager()
    {
        var plan = await new SoftwarePlanner(FindCatalogPath())
            .PlanAsync(new SoftwareSelectionRequest(["haiyu"], ExcludedIds: ["ww-climanager"]));

        plan.Valid.Should().BeTrue();
        plan.Steps.Select(step => step.PackageId).Should().Contain("haiyu");
        plan.Steps.Select(step => step.PackageId).Should().NotContain(["ww-climanager", "python"]);
    }

    [Fact]
    public async Task Planner_Rejects_Both_Music_Players()
    {
        var plan = await new SoftwarePlanner(FindCatalogPath())
            .PlanAsync(new SoftwareSelectionRequest(["vutron-music", "splayer-next"]));

        plan.Valid.Should().BeFalse();
        plan.Message.Should().Contain("互斥");
    }

    [Fact]
    public async Task Planner_Puts_Development_Last()
    {
        var plan = await new SoftwarePlanner(FindCatalogPath())
            .PlanAsync(new SoftwareSelectionRequest(["vscode", "7zip", "ensp"]));

        plan.Valid.Should().BeTrue();
        plan.Steps[plan.Steps.Count - 1].PackageId.Should().Be("vscode");
        plan.Steps.Select(step => step.Phase).Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task Planner_Rejects_Unknown_Ids()
    {
        var plan = await new SoftwarePlanner(FindCatalogPath())
            .PlanAsync(new SoftwareSelectionRequest(["not-a-real-package"]));

        plan.Valid.Should().BeFalse();
        plan.Message.Should().Contain("未知");
    }

    [Fact]
    public void Loader_Rejects_Developer_Default_Selected()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.yaml", MinimalCatalog(
            """
              - id: devtool
                name: Dev
                publisher: Test
                version: latest
                category: 开发
                phase: 6
                isDeveloperTool: true
                defaultSelected: true
                download:
                  type: manual
                install:
                  kind: manual
                  successExitCodes: [0]
            """));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*默认勾选*");
    }

    private static string MinimalCatalog(string items)
        => $$"""
            schemaVersion: 1
            kind: desktopops.software-catalog
            metadata:
              id: test
              requiresApproval: true
            items:
            {{items}}
            """;

    internal static string FindCatalogPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "software", "catalog.yaml");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/software/catalog.yaml");
    }
}
