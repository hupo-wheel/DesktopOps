using System.Text.RegularExpressions;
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
             "adb-platform-tools", "nyaterm", "mobaXterm".ToLowerInvariant(), "xshell", "securecrt", "scoop", "uv",
             "silverpalace-official", "stellasora-official", "bcut", "jianying-pro", "doubao", "workbuddy",
             "qoder", "qoder-cn", "trae", "trae-cn", "deepseek-harness", "webview2-runtime", "qianwen-ime", "doubao-ime",
             "azurpromilia-official", "teamviewer-official", "sunlogin-official", "uu-remote-official"]);
        document.Items.Select(item => item.Id).Should().NotContain(["grlpackage", "snowbreak-official", "snowbreak-switcher", "baijing-official"]);

        var defaults = document.Items.Where(item => item.DefaultSelected == true).Select(item => item.Id).ToList();
        defaults.Should().BeEquivalentTo(
            ["vcredist-2005-x86", "vcredist-2005-x64", "vcredist-2008-x86", "vcredist-2008-x64",
             "vcredist-2010-x86", "vcredist-2010-x64", "vcredist-2012-x86", "vcredist-2012-x64",
             "vcredist-2013-x86", "vcredist-2013-x64", "vcredist-2015-x86", "vcredist-2015-x64",
             "directx-runtime", "xna-framework", "openal-runtime", "physx-runtime",
             "dotnet-desktop-runtime-8", "dotnet-desktop-runtime-10", "windows-app-runtime", "webview2-runtime", "watt-toolkit"]);

        var devTools = document.Items.Where(item => item.IsDeveloperTool == true).ToList();
        devTools.Should().NotBeEmpty();
        devTools.Should().OnlyContain(item => item.Phase >= 6 && item.DefaultSelected != true);
        devTools.Select(item => item.Id).Should().Contain(["python", "vscode", "visual-studio-2026-community", "jetbrains", "nodejs", "coreutils", "powershell-7", "clink", "adb-platform-tools", "nyaterm", "mobaXterm".ToLowerInvariant(), "xshell", "securecrt", "scoop", "uv"]);

        var ww = document.Items.Single(item => item.Id == "ww-climanager");
        ww.Phase.Should().Be(4);
        ww.Category.Should().Be("游戏与娱乐");
        ww.Group.Should().Be("二游工具");
        ww.DependsOn.Should().Contain(["python", "uv", "haiyu"]);
        ww.AutoSelectWith.Should().Contain("haiyu");

        document.Items.Where(item => item.Id is "virtualbox" or "wireshark" or "winpcap")
            .Should().OnlyContain(item => item.Phase == 5);

        var uv = document.Items.Single(item => item.Id == "uv");
        uv.Phase.Should().Be(6);
        uv.IsDeveloperTool.Should().BeTrue();
        uv.DependsOn.Should().Contain("python");
        uv.Download!.Type.Should().Be("command");
        uv.Download.Command.Should().Be("python");
        uv.Download.Args.Should().ContainInOrder("-m", "pip", "install");
        uv.Download.Args.Should().Contain("uv");
        uv.Install!.Kind.Should().Be("pip");
        uv.Uninstall.Should().NotBeNull();
        uv.Uninstall!.Kind.Should().Be("pip");
        uv.Uninstall.PackageName.Should().Be("uv");
        ww.Detect!.FilePaths.Should().ContainSingle(path => path.Contains("ww.exe", StringComparison.Ordinal));
        ww.Uninstall!.Kind.Should().Be("uvTool");
        ww.Uninstall.PackageName.Should().Be("ww-manager");
        document.Items.Single(item => item.Id == "scoop").Uninstall.Should().BeNull("Scoop 本体必须保留为手动卸载");
        uv.Install.SourceMirrorGroups.Should().Contain("pip-index");
        uv.PostInstall!.PwshCompletion.Should().NotBeNull();
        uv.PostInstall!.PwshCompletion!.Tools.Should().Contain("uv");
        uv.Detect!.FilePaths.Should().Contain(path => path.EndsWith("uv.exe", StringComparison.OrdinalIgnoreCase));

        var python = document.Items.Single(item => item.Id == "python");
        python.PostInstall!.SourceMirrors.Should().Contain(mirror => mirror.PipConfigKey == "global.index-url" && mirror.Group == "pip-index");
        python.PostInstall.PwshCompletion!.Tools.Should().Contain("pip");
        document.Items.Single(item => item.Id == "clink").PostInstall!.PwshCompletion!.ZshStyle.Should().BeTrue();
        document.Items.Single(item => item.Id == "powershell-7").PostInstall!.PwshCompletion!.ZshStyle.Should().BeTrue();
        ww.Install!.SourceMirrorGroups.Should().Contain("pip-index");
        ww.PostInstall!.PwshCompletion!.Tools.Should().Contain("ww");

        var pipGroup = document.RoutePolicy!.SourceMirrorGroups.Single(group => group.Id == "pip-index");
        pipGroup.Candidates.Should().ContainSingle(candidate => candidate.Official == true);
        pipGroup.Candidates.Count(candidate => candidate.Official != true).Should().BeGreaterThanOrEqualTo(3);
        pipGroup.Candidates.Should().OnlyContain(candidate => candidate.ProbeUrl != null && candidate.ProbeUrl.StartsWith("https://", StringComparison.Ordinal));

        var ensp = document.Items.Single(item => item.Id == "ensp");
        ensp.Phase.Should().Be(5);
        ensp.DependsOn.Should().Contain(["virtualbox", "wireshark", "winpcap"]);

        document.RoutePolicy!.GithubMirrors.Should().Contain(mirror => mirror.Id == "direct" && mirror.Prefix == string.Empty);
        document.RoutePolicy.GithubMirrors.Should().HaveCountGreaterThanOrEqualTo(2);
        document.RoutePolicy.Mirrors.Should().NotBeEmpty("BGP 选路需要通用镜像候选");
        document.RoutePolicy.Mirrors.Should().OnlyContain(mirror => mirror.Hosts.Contains("github.com"),
            "前缀镜像只应对 GitHub 系地址生成候选");

        var watt = document.Items.Single(item => item.Id == "watt-toolkit");
        watt.Download!.AssetRegex.Should().Be(".*_win_x64_aot\\.exe$");
        watt.Download.Urls.Should().ContainSingle()
            .Which.Should().Be("https://gitee.com/rmbgame/SteamTools/releases/download/{tag}/Steam%20%20_v{tag}_win_x64_aot.exe");
        var starward = document.Items.Single(item => item.Id == "starward");
        starward.Download!.AssetRegex.Should().Be("Starward_Setup_.*_x64\\.exe$");
        starward.Download.Urls.Should().Contain("https://starward-static.scighost.com/release/package/Starward_Setup_{tag}_x64.exe");
        document.Items.Single(item => item.Id == "python").Download!.Urls.Should().Contain([
            "https://mirrors.huaweicloud.com/python/3.15.3/python-3.15.3-amd64.exe",
            "https://mirrors.aliyun.com/python-release/windows/python-3.15.3-amd64.exe"]);
        document.Items.Single(item => item.Id == "nodejs").Download!.Urls.Should().Contain(
            "https://cdn.npmmirror.com/binaries/node/v26.15.1/node-v26.15.1-x64.msi");
        document.Items.Single(item => item.Id == "adb-platform-tools").Download!.Urls.Should().Contain(
            "https://mirrors.cloud.tencent.com/AndroidSDK/platform-tools-latest-windows.zip");
        document.Items.Single(item => item.Id == "ensp-vbox-shim").Install!.Kind.Should().Be("powershellBundle");
        document.Items.Single(item => item.Id == "nte-official").PostInstall!.DesktopShortcutRenames
            .Should().ContainSingle(rename => rename.From == "异环" && rename.To == "異環");

        var scoop = document.Items.Single(item => item.Id == "scoop");
        scoop.Install!.Kind.Should().Be("scoop");
        scoop.Install.SourceMirrorGroups.Should().Equal("scoop-source", "scoop-main-bucket");
        scoop.Detect!.FilePaths.Should().Contain("%USERPROFILE%\\scoop\\shims\\scoop.cmd");
        scoop.PostInstall!.SourceMirrors.Should().ContainSingle(mirror => mirror.ConfigKey == "SCOOP_REPO");
        scoop.PostInstall.SourceMirrors.Should().ContainSingle(mirror => mirror.Bucket == "main");
        document.RoutePolicy!.SourceMirrorGroups.Select(group => group.Id).Should().Equal("scoop-source", "scoop-main-bucket", "pip-index");
        document.RoutePolicy.SourceMirrorGroups.Should().OnlyContain(group =>
            group.Candidates.Count(candidate => candidate.Official == true) == 1 && group.Candidates.Count > 1);
    }

    [Fact]
    public void P0_Runtimes_Use_Verified_Official_Direct_Links_Without_Winget()
    {
        var document = SoftwareCatalogManifestLoader.Load(FindCatalogPath());

        var p0 = document.Items.Where(item => item.Phase == 0).ToList();
        p0.Should().HaveCount(20);
        foreach (var item in p0)
        {
            item.Download!.Type.Should().Be("direct", $"{item.Id} 不应依赖系统 winget.exe");
            item.Download.Url.Should().StartWith("https://");
            item.Download.Sha256.Should().MatchRegex("^[0-9a-f]{64}$");
            item.Version.Should().NotBe("latest");
            item.Install!.Kind.Should().BeOneOf("exe", "msi", "zip");
            item.Install.Args.Should().NotBeNullOrWhiteSpace();
        }

        document.Items.Single(item => item.Id == "windows-app-runtime").Download!.Url
            .Should().StartWith("https://aka.ms/windowsappsdk/");
        document.Items.Single(item => item.Id == "openal-runtime").Install!.EntryFile.Should().Be("oalinst.exe");
        document.Items.Single(item => item.Id == "physx-runtime").Download!.Headers["Referer"]
            .Should().Be("https://www.nvidia.com/");
    }

    [Theory]
    [InlineData("zip", "entryFile: '../evil.exe'")]
    [InlineData("zip", "entryFile: '/abs/oalinst.exe'")]
    [InlineData("exe", "entryFile: 'oalinst.exe'")]
    public void Loader_Rejects_Invalid_Zip_EntryFile(string kind, string entryLine)
    {
        using var workspace = new TestWorkspace();
        var yaml = MinimalCatalog($"""
              - id: sample
                name: Sample
                publisher: Test
                version: '1.0.0'
                category: 运行库
                phase: 0
                download:
                  type: direct
                  url: 'https://example.com/pkg.zip'
                install:
                  kind: {kind}
                  {entryLine}
                  successExitCodes: [0]
            """);
        var path = workspace.CreateFile("entry.yaml", yaml);

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*entryFile*");
    }

    [Fact]
    public void Loader_Rejects_Direct_Headers_With_Host()
    {
        using var workspace = new TestWorkspace();
        var yaml = MinimalCatalog("""
              - id: sample
                name: Sample
                publisher: Test
                version: '1.0.0'
                category: 运行库
                phase: 0
                download:
                  type: direct
                  url: 'https://example.com/a.exe'
                  headers:
                    Host: evil.example
                install:
                  kind: exe
                  successExitCodes: [0]
            """);
        var path = workspace.CreateFile("headers.yaml", yaml);

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*direct.headers*");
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
        result.Items.Single(item => item.Id == "bcut").Category.Should().Be("影音与创作");
        result.Items.Single(item => item.Id == "bcut").Group.Should().Be("视频剪辑");
        result.Items.Single(item => item.Id == "qoder-cn").Group.Should().Be("AI 编程");
        result.Items.Single(item => item.Id == "doubao").Group.Should().Be("AI 助手");
        result.Items.Single(item => item.Id == "potplayer").Group.Should().Be("播放与解码");
        result.Items.Single(item => item.Id == "7zip").Group.Should().Be("系统工具");
        var ime = result.Items.Where(item => item.Id is "wechat-input" or "qianwen-ime" or "doubao-ime").ToList();
        ime.Should().OnlyContain(item => item.Category == "日常桌面应用" && item.Group == "输入法" && item.Phase == 3);
        ime.Select(item => item.Id).Should().Equal(["wechat-input", "qianwen-ime", "doubao-ime"]);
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
        plan.Steps.Where(step => step.Phase == 5).Select(step => step.PackageId)
            .Should().Equal(["virtualbox", "wireshark", "winpcap", "ensp", "ensp-vbox-shim", "ensp-loopback"]);
    }

    [Fact]
    public async Task Planner_Defers_Ww_CliManager_After_Development_And_Adds_Python()
    {
        var plan = await new SoftwarePlanner(FindCatalogPath())
            .PlanAsync(new SoftwareSelectionRequest(["haiyu"]));

        plan.Valid.Should().BeTrue();
        var ids = plan.Steps.Select(step => step.PackageId).ToList();
        ids.Should().Contain(["haiyu", "python", "uv", "ww-climanager"]);
        ids.IndexOf("haiyu").Should().BeLessThan(ids.IndexOf("python"));
        ids.IndexOf("python").Should().BeLessThan(ids.IndexOf("uv"));
        ids.IndexOf("uv").Should().BeLessThan(ids.IndexOf("ww-climanager"));
        plan.Steps.Single(step => step.PackageId == "python").Phase.Should().Be(6);
        plan.Steps.Single(step => step.PackageId == "uv").Phase.Should().Be(6);
        plan.Steps.Single(step => step.PackageId == "ww-climanager").Phase.Should().Be(4);
        plan.Warnings.Should().Contain(warning => warning.Contains("依赖延后") && warning.Contains("ww-climanager"));
        plan.Warnings.Should().NotContain(warning => warning.Contains("依赖收尾"));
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
    public void Loads_Repository_Catalog_With_Expanded_Items_And_Api_Downloads()
    {
        var document = SoftwareCatalogManifestLoader.Load(FindCatalogPath());
        var byId = document.Items.ToDictionary(item => item.Id!);

        byId["wuwa-tappo"].Download!.Url.Should()
            .EndWith("1d026f88-ce21-4f51-8591-2ba9eb9c7a54/WuwaTappo-cn_1.0.7_x64-setup.exe");

        var apiIds = new[]
        {
            "netease-uu", "qiyou-accelerator", "dolphin-accelerator", "gf2-official", "bcut",
            "doubao", "workbuddy", "trae", "trae-cn", "qianwen-ime", "doubao-ime",
            "azurpromilia-official", "sunlogin-official"
        };
        document.Items.Where(item => string.Equals(item.Download?.Type, "api", StringComparison.Ordinal))
            .Select(item => item.Id).Should().BeEquivalentTo(apiIds);
        foreach (var id in apiIds)
        {
            var item = byId[id];
            item.Download!.ExtractRegex.Should().NotBeNullOrWhiteSpace(id);
            if (id is "trae" or "trae-cn")
            {
                item.Install!.Kind.Should().Be("exe", $"{id} 以管理员静默方式系统级安装");
            }
            else
            {
                item.Install!.Kind.Should().Be("manualDownload", id);
            }
        }

        var qiyou = byId["qiyou-accelerator"].Download!;
        qiyou.Method.Should().Be("POST");
        qiyou.Body.Should().Be("{\"channel_id\":\"1\"}");
        qiyou.Headers.Should().Contain("Origin", "https://www.qiyou.cn").And.Contain("Referer", "https://www.qiyou.cn/");
        byId["gf2-official"].Download!.Url.Should().Contain("{md5(nonce={nonce}&timestamp={timestamp})}");
        byId["qianwen-ime"].Download!.Url.Should().Be("https://ime.qianwen.com/api/download-config");
        byId["doubao-ime"].Download!.Url.Should().Be("https://shurufa.doubao.com/api/v1/app/download_url?platform=windows");

        foreach (var id in new[] { "wechat-input", "qianwen-ime", "doubao-ime" })
        {
            var item = byId[id];
            item.Phase.Should().Be(3, id);
            item.Category.Should().Be("日常桌面应用", id);
            item.Group.Should().Be("输入法", id);
            item.SelectionGroup.Should().Be("input-method", id);
            item.RequiresAdmin.Should().BeTrue(id);
        }

        Matches(byId["doubao"], "豆包输入法").Should().BeFalse();
        Matches(byId["doubao"], "豆包").Should().BeTrue();
        Matches(byId["doubao-ime"], "豆包输入法").Should().BeTrue();
        Matches(byId["doubao-ime"], "Doubao IME").Should().BeTrue();
        Matches(byId["tongyi-qianwen"], "千问输入法").Should().BeFalse();
        Matches(byId["qianwen-ime"], "千问输入法").Should().BeTrue();
        Matches(byId["qianwen-ime"], "QianwenIME").Should().BeTrue();

        var qoder = byId["qoder"];
        qoder.Download!.Url.Should().EndWith("Qoder-win-x64-system.exe");
        qoder.Install!.Kind.Should().Be("manualDownload");
        qoder.RequiresAdmin.Should().BeTrue();
        var qoderCn = byId["qoder-cn"];
        qoderCn.Download!.Url.Should().EndWith("Qoder-CN-win-x64-system.exe");
        qoderCn.Install!.Kind.Should().Be("manualDownload");
        qoderCn.RequiresAdmin.Should().BeTrue();
        foreach (var (id, dir) in new[]
                 {
                     ("trae", "/DIR=\"expand:{commonpf}\\Trae\""),
                     ("trae-cn", "/DIR=\"expand:{commonpf}\\Trae CN\"")
                 })
        {
            var item = byId[id];
            item.RequiresAdmin.Should().BeTrue(id);
            item.Install!.Kind.Should().Be("exe", id);
            item.Install.Args.Should().Contain("/VERYSILENT", id).And.Contain("/SUPPRESSMSGBOXES", id)
                .And.Contain("/NORESTART", id).And.Contain("/SP-", id).And.Contain("/MERGETASKS=!runcode", id)
                .And.Contain(dir, id);
        }

        foreach (var id in new[] { "qoder", "qoder-cn", "trae", "trae-cn" })
        {
            byId[id].Download!.Url.Should().NotContain("-user", id);
            byId[id].Install!.Args.Should().NotContain("-user", id);
            byId[id].Description.Should().Contain("不互通", id);
        }

        byId["qoder"].Description.Should().Contain("国际模型");
        byId["trae"].Description.Should().Contain("国际模型");
        byId["qoder-cn"].Description.Should().Contain("仅可使用国内模型");
        byId["trae-cn"].Description.Should().Contain("仅可使用国内模型");

        byId["bcut"].SelectionGroup.Should().Be("video-editor");
        byId["jianying-pro"].SelectionGroup.Should().Be("video-editor");
        byId["bcut"].Group.Should().Be("视频剪辑");
        byId["jianying-pro"].Group.Should().Be("视频剪辑");

        var webview2 = byId["webview2-runtime"];
        webview2.Phase.Should().Be(0);
        webview2.DefaultSelected.Should().BeTrue();
        webview2.Download!.Type.Should().Be("direct");
        webview2.Download.Sha256.Should().NotBeNullOrWhiteSpace();

        foreach (var id in new[] { "silverpalace-official", "stellasora-official" })
        {
            var item = byId[id];
            item.Phase.Should().Be(4, id);
            item.Group.Should().Be("二游软件启动器", id);
            item.Download!.Type.Should().Be("direct", id);
            item.Install!.Kind.Should().Be("manualDownload", id);
        }

        var azur = byId["azurpromilia-official"];
        azur.Phase.Should().Be(4);
        azur.Category.Should().Be("游戏与娱乐");
        azur.Group.Should().Be("二游软件启动器");
        azur.Download!.Url.Should().Be("https://api-grp.manjuu.com/activity/web/download/info?gameId=35");
        azur.Download.Headers.Should().Contain("timestamp", "{timestamp_ms}")
            .And.Contain("sign", "{md5({timestamp_ms}gameId=35)}")
            .And.Contain("grp-app-id", "350010");
        azur.Download.ExtractRegex.Should().Contain("nativeLauncherDownloadUrl");
        azur.Install!.Kind.Should().Be("manualDownload");
        Matches(azur, "蓝色星原：旅谣").Should().BeTrue();
        Matches(azur, "Azur Promilia").Should().BeTrue();
        Matches(azur, "AzurPromilia Launcher").Should().BeTrue();
        byId["azurpromilia-official"].Order.Should().Be(150);
        byId["ww-climanager"].Order.Should().Be(160);
        byId["wuwa-tappo"].Order.Should().Be(170);

        foreach (var (id, order) in new[] { ("teamviewer-official", 110), ("sunlogin-official", 120), ("uu-remote-official", 130) })
        {
            var item = byId[id];
            item.Phase.Should().Be(3, id);
            item.Category.Should().Be("日常桌面应用", id);
            item.Group.Should().Be("远程控制", id);
            item.Order.Should().Be(order, id);
            item.DefaultSelected.Should().BeFalse(id);
            item.RequiresAdmin.Should().BeTrue(id);
            item.SelectionGroup.Should().BeNull(id);
        }
        byId["teamviewer-official"].Download!.Type.Should().Be("direct");
        byId["teamviewer-official"].Install!.Kind.Should().Be("exe");
        byId["teamviewer-official"].Install!.Args.Should().Be("/S");
        byId["sunlogin-official"].Download!.Type.Should().Be("api");
        byId["sunlogin-official"].Install!.Kind.Should().Be("manualDownload");
        const string sunJson = "{\"downloadurl\":\"https:\\/\\/dw.oray.com\\/sl\\/windows\\/AweSun_16.8.0.34767_x64.exe\"}";
        var sunMatch = System.Text.RegularExpressions.Regex.Match(sunJson, byId["sunlogin-official"].Download!.ExtractRegex!);
        sunMatch.Success.Should().BeTrue();
        sunMatch.Groups[1].Value.Replace("\\/", "/", StringComparison.Ordinal)
            .Should().Be("https://dw.oray.com/sl/windows/AweSun_16.8.0.34767_x64.exe");
        byId["uu-remote-official"].Download!.Type.Should().Be("direct");
        byId["uu-remote-official"].Download!.Url.Should().Contain("nie.163.com");
        byId["uu-remote-official"].Install!.Kind.Should().Be("manualDownload");
    }

    [Fact]
    public void Repository_Catalog_Follows_Purpose_Classification_Invariants()
    {
        var document = SoftwareCatalogManifestLoader.Load(FindCatalogPath());

        document.Phases.Select(phase => (phase.Phase!.Value, phase.Name)).Should().Equal(
            (0, "P0 运行库"), (1, "P1 影音与创作"), (2, "P2 办公与 AI"), (3, "P3 日常桌面应用"),
            (4, "P4 游戏与娱乐"), (5, "P5 网络实验（eNSP）"), (6, "P6 开发工具"));

        var expected = new Dictionary<int, (string Category, string[] Groups)>
        {
            [0] = ("运行库", ["系统运行库"]),
            [1] = ("影音与创作", ["音乐播放", "视频剪辑", "录屏与直播", "播放与解码", "视频平台客户端"]),
            [2] = ("办公与 AI", ["办公软件", "AI 助手", "AI 编程"]),
            [3] = ("日常桌面应用", ["社交通讯", "输入法", "浏览器", "手机互联", "系统工具", "远程控制"]),
            [4] = ("游戏与娱乐", ["游戏加速器", "游戏平台", "二游软件启动器", "二游工具", "桌宠软件"]),
            [5] = ("网络实验（eNSP）", ["eNSP 前置依赖", "eNSP 本体"]),
            [6] = ("开发", ["开发工具", "安卓开发", "远程连接", "包管理器"])
        };

        document.Items.Should().HaveCount(91);
        document.Items.Should().OnlyContain(item => item.Phase.HasValue && item.Phase.Value >= 0 && item.Phase.Value <= 6);
        foreach (var item in document.Items)
        {
            var rule = expected[item.Phase!.Value];
            item.Category.Should().Be(rule.Category, item.Id);
            rule.Groups.Should().Contain(item.Group!, item.Id);
        }

        foreach (var phaseGroup in document.Items.GroupBy(item => item.Phase!.Value))
        {
            phaseGroup.Select(item => item.Order).Should().OnlyHaveUniqueItems($"阶段 {phaseGroup.Key} 内 order 不能重复");
        }
    }

    [Fact]
    public async Task Planner_Rejects_Both_Video_Editors()
    {
        var plan = await new SoftwarePlanner(FindCatalogPath())
            .PlanAsync(new SoftwareSelectionRequest(["bcut", "jianying-pro"]));

        plan.Valid.Should().BeFalse();
        plan.Message.Should().Contain("互斥");
    }

    [Theory]
    [InlineData("wechat-input", "qianwen-ime")]
    [InlineData("qianwen-ime", "doubao-ime")]
    [InlineData("wechat-input", "doubao-ime")]
    public async Task Planner_Rejects_Conflicting_Input_Methods(string first, string second)
    {
        var plan = await new SoftwarePlanner(FindCatalogPath())
            .PlanAsync(new SoftwareSelectionRequest([first, second]));

        plan.Valid.Should().BeFalse();
        plan.Message.Should().Contain("互斥");
    }

    [Theory]
    [InlineData("wechat-input")]
    [InlineData("qianwen-ime")]
    [InlineData("doubao-ime")]
    public async Task Planner_Accepts_Single_Input_Method(string id)
    {
        var plan = await new SoftwarePlanner(FindCatalogPath())
            .PlanAsync(new SoftwareSelectionRequest([id]));

        plan.Valid.Should().BeTrue(plan.Message);
        plan.Steps.Select(step => step.PackageId).Should().Contain(id);
    }

    [Fact]
    public void Loader_Accepts_Api_Get_And_Post_Downloads()
    {
        using var workspace = new TestWorkspace();
        var getItem = ApiDemoItem(
            """
            type: api
            url: 'https://example.com/api/download?ts={timestamp}&n={nonce}&sign={md5(nonce={nonce}&ts={timestamp})}'
            extractRegex: '"url"\s*:\s*"(https://[^"]+\.exe)"'
            fileName: 'Demo.exe'
            """);
        SoftwareCatalogManifestLoader.Load(workspace.CreateFile("get.yaml", MinimalCatalog(getItem)))
            .Items.Single().Download!.Type.Should().Be("api");

        var postItem = ApiDemoItem(
            """
            type: api
            url: 'https://example.com/api/last'
            method: POST
            body: '{"channel_id":"1"}'
            headers:
              Origin: 'https://example.com'
              Referer: 'https://example.com/'
              X-Timestamp: '{timestamp_ms}'
              X-Sign: '{md5({timestamp_ms}gameId=35)}'
            extractRegex: '"client_url"\s*:\s*"(https://[^"]+\.exe)"'
            fileName: 'Demo.exe'
            """);
        var loaded = SoftwareCatalogManifestLoader.Load(workspace.CreateFile("post.yaml", MinimalCatalog(postItem)))
            .Items.Single();
        loaded.Download!.Method.Should().Be("POST");
        loaded.Download.Body.Should().Be("{\"channel_id\":\"1\"}");
        loaded.Download.Headers.Should().Contain("Origin", "https://example.com")
            .And.Contain("Referer", "https://example.com/")
            .And.Contain("X-Timestamp", "{timestamp_ms}")
            .And.Contain("X-Sign", "{md5({timestamp_ms}gameId=35)}");
    }

    public static TheoryData<string, string> InvalidApiDownloadCases => new()
    {
        {
            "缺少 url",
            """
            type: api
            extractRegex: '"u"\s*:\s*"(https://[^"]+)"'
            """
        },
        {
            "非 HTTPS",
            """
            type: api
            url: 'http://example.com/api'
            extractRegex: '"u"\s*:\s*"(https://[^"]+)"'
            """
        },
        {
            "含 userinfo",
            """
            type: api
            url: 'https://user:pass@example.com/api'
            extractRegex: '"u"\s*:\s*"(https://[^"]+)"'
            """
        },
        {
            "未知占位符",
            """
            type: api
            url: 'https://example.com/api?x={foo}'
            extractRegex: '"u"\s*:\s*"(https://[^"]+)"'
            """
        },
        {
            "md5 未闭合",
            """
            type: api
            url: 'https://example.com/api?sign={md5(nonce={nonce}}'
            extractRegex: '"u"\s*:\s*"(https://[^"]+)"'
            """
        },
        {
            "extractRegex 无捕获组",
            """
            type: api
            url: 'https://example.com/api'
            extractRegex: 'https://[^"]+\.exe'
            """
        },
        {
            "extractRegex 非法",
            """
            type: api
            url: 'https://example.com/api'
            extractRegex: '(https://[^"]+'
            """
        },
        {
            "method 不支持 PUT",
            """
            type: api
            url: 'https://example.com/api'
            method: PUT
            extractRegex: '"u"\s*:\s*"(https://[^"]+)"'
            """
        },
        {
            "GET 带 body",
            """
            type: api
            url: 'https://example.com/api'
            method: GET
            body: '{"a":1}'
            extractRegex: '"u"\s*:\s*"(https://[^"]+)"'
            """
        },
        {
            "headers 含换行",
            """
            type: api
            url: 'https://example.com/api'
            headers:
              X-Test: "a\nb"
            extractRegex: '"u"\s*:\s*"(https://[^"]+)"'
            """
        },
        {
            "headers 含 Host",
            """
            type: api
            url: 'https://example.com/api'
            headers:
              Host: 'evil.example.com'
            extractRegex: '"u"\s*:\s*"(https://[^"]+)"'
            """
        },
        {
            "headers 模板非法",
            """
            type: api
            url: 'https://example.com/api'
            headers:
              X-Sign: '{foo}'
            extractRegex: '"u"\s*:\s*"(https://[^"]+)"'
            """
        },
        {
            "headers md5 未闭合",
            """
            type: api
            url: 'https://example.com/api'
            headers:
              X-Sign: '{md5({timestamp_ms}'
            extractRegex: '"u"\s*:\s*"(https://[^"]+)"'
            """
        }
    };

    [Theory]
    [MemberData(nameof(InvalidApiDownloadCases))]
    public void Loader_Rejects_Invalid_Api_Downloads(string caseName, string downloadBlock)
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile(
            $"api-{Guid.NewGuid():N}.yaml",
            MinimalCatalog(ApiDemoItem(downloadBlock)));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>(caseName);
    }

    [Theory]
    [InlineData("7")]
    [InlineData("-1")]
    public void Loader_Rejects_Phase_Outside_0_To_6(string phase)
    {
        using var workspace = new TestWorkspace();
        var item = string.Join("\n",
        [
            "  - id: phasedemo",
            "    name: Phase Demo",
            "    publisher: Test",
            "    version: latest",
            "    category: 其它",
            $"    phase: {phase}",
            "    download:",
            "      type: manual",
            "    install:",
            "      kind: manual",
            "      successExitCodes: [0]"
        ]);
        var path = workspace.CreateFile("phase.yaml", MinimalCatalog(item));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*items.phase 必须在 0-6*");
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

    [Fact]
    public void Loader_Accepts_GitHubRelease_Template_Urls_With_Tag_Only()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.yaml", MinimalCatalog(
            """
              - id: templated
                name: Templated
                publisher: Test
                version: latest
                category: 工具
                phase: 2
                download:
                  type: githubRelease
                  repo: acme/demo
                  assetRegex: '.*_x64\.exe$'
                  urls:
                    - 'https://gitee.com/acme/demo/releases/download/{tag}/Demo%20%20_v{tag}_x64.exe'
                install:
                  kind: exe
                  successExitCodes: [0]
            """));

        var document = SoftwareCatalogManifestLoader.Load(path);

        document.Items.Single().Download!.Urls.Should().ContainSingle();
    }

    [Theory]
    [InlineData("'https://cdn.example/Demo_x64.exe'", "缺占位符")]
    [InlineData("'https://cdn.example/Demo_{version}_x64.exe'", "未知占位符")]
    [InlineData("'http://cdn.example/Demo_{tag}_x64.exe'", "非 HTTPS")]
    public void Loader_Rejects_Invalid_GitHubRelease_Template(string template, string reason)
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.yaml", MinimalCatalog(
            $$"""
              - id: templated
                name: Templated
                publisher: Test
                version: latest
                category: 工具
                phase: 2
                download:
                  type: githubRelease
                  repo: acme/demo
                  assetRegex: '.*_x64\.exe$'
                  urls:
                    - {{template}}
                install:
                  kind: exe
                  successExitCodes: [0]
            """));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>($"模板{reason}应被拒绝");
    }

    [Fact]
    public void Loader_Rejects_Direct_Url_With_Placeholder()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.yaml", MinimalCatalog(
            """
              - id: directph
                name: Direct
                publisher: Test
                version: latest
                category: 工具
                phase: 2
                download:
                  type: direct
                  urls:
                    - 'https://example.test/App_{tag}.exe'
                install:
                  kind: exe
                  successExitCodes: [0]
            """));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*占位符*");
    }

    [Fact]
    public void Loader_Rejects_Mirror_With_Invalid_Host()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.yaml", $$"""
            schemaVersion: 1
            kind: desktopops.software-catalog
            metadata:
              id: test
              requiresApproval: true
            routePolicy:
              probeTimeoutMilliseconds: 2500
              latencyWeight: 0.6
              throughputWeight: 0.4
              mirrors:
                - id: proxy
                  prefix: 'https://mirror.example/'
                  hosts: ['https://github.com/']
            items:
              - id: manualtool
                name: Manual
                publisher: Test
                version: latest
                category: 工具
                phase: 2
                download:
                  type: manual
                install:
                  kind: manual
                  successExitCodes: [0]
            """);

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*hosts*");
    }

    [Fact]
    public void Loader_Rejects_SourceMirror_Group_Without_Official_Candidate()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.yaml", $$"""
            schemaVersion: 1
            kind: desktopops.software-catalog
            metadata:
              id: test
              requiresApproval: true
            routePolicy:
              probeTimeoutMilliseconds: 2500
              latencyWeight: 0.6
              throughputWeight: 0.4
              sourceMirrorGroups:
                - id: g1
                  kind: gitRepo
                  candidates:
                    - id: only-mirror
                      url: 'https://a.example/repo.git'
            items:
              - id: manualtool
                name: Manual
                publisher: Test
                version: latest
                category: 工具
                phase: 2
                download:
                  type: manual
                install:
                  kind: manual
                  successExitCodes: [0]
            """);

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*official*");
    }

    [Fact]
    public void Loader_Rejects_SourceMirror_Group_With_NonHttps_Candidate()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.yaml", $$"""
            schemaVersion: 1
            kind: desktopops.software-catalog
            metadata:
              id: test
              requiresApproval: true
            routePolicy:
              probeTimeoutMilliseconds: 2500
              latencyWeight: 0.6
              throughputWeight: 0.4
              sourceMirrorGroups:
                - id: g1
                  kind: gitRepo
                  candidates:
                    - id: official
                      url: 'https://a.example/repo.git'
                      official: true
                    - id: bad
                      url: 'http://insecure.example/repo.git'
            items:
              - id: manualtool
                name: Manual
                publisher: Test
                version: latest
                category: 工具
                phase: 2
                download:
                  type: manual
                install:
                  kind: manual
                  successExitCodes: [0]
            """);

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*HTTPS*");
    }

    [Fact]
    public void Loader_Rejects_Scoop_With_Unknown_Mirror_Group()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.yaml", $$"""
            schemaVersion: 1
            kind: desktopops.software-catalog
            metadata:
              id: test
              requiresApproval: true
            routePolicy:
              probeTimeoutMilliseconds: 2500
              latencyWeight: 0.6
              throughputWeight: 0.4
              sourceMirrorGroups:
                - id: g1
                  kind: gitRepo
                  candidates:
                    - id: official
                      url: 'https://a.example/repo.git'
                      official: true
                    - id: mirror
                      url: 'https://b.example/repo.git'
            items:
              - id: scoop
                name: Scoop
                publisher: Test
                version: latest
                category: 开发
                phase: 6
                isDeveloperTool: true
                download:
                  type: direct
                  url: 'https://a.example/install.ps1'
                  sha256: '0000000000000000000000000000000000000000000000000000000000000000'
                  fileName: install.ps1
                install:
                  kind: scoop
                  sourceMirrorGroups: [g1, missing-group]
                  successExitCodes: [0]
            """);

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*镜像组*");
    }

    [Fact]
    public void Loader_Rejects_Detect_FilePaths_With_Parent_Traversal()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.yaml", MinimalCatalog(
            """
              - id: clitool
                name: CLI Tool
                publisher: Test
                version: latest
                category: 开发
                phase: 6
                isDeveloperTool: true
                detect:
                  filePaths: ['%USERPROFILE%\scoop\..\evil\scoop.cmd']
                download:
                  type: manual
                install:
                  kind: manual
                  successExitCodes: [0]
            """));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*filePaths*");
    }

    [Fact]
    public void Loader_Rejects_Incompatible_Download_And_Install_Kind()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.yaml", MinimalCatalog(
            """
              - id: badcombo
                name: Bad Combo
                publisher: Test
                version: latest
                category: 工具
                phase: 2
                download:
                  type: winget
                  packageId: acme.tool
                install:
                  kind: exe
                  successExitCodes: [0]
            """));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*不兼容*");
    }

    [Fact]
    public void Loader_Rejects_Unknown_PwshCompletion_Tool()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.yaml", MinimalCatalog(
            """
              - id: badpwsh
                name: Bad Pwsh
                publisher: Test
                version: latest
                category: 工具
                phase: 2
                download:
                  type: direct
                  url: 'https://example.com/tool.zip'
                  fileName: tool.zip
                install:
                  kind: zip
                  successExitCodes: [0]
                postInstall:
                  pwshCompletion:
                    tools: [unknown-shell]
            """));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*pwshCompletion*tools*");
    }

    [Fact]
    public void Loader_Rejects_Pip_Kind_Without_Source_Mirror_Groups()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.yaml", MinimalCatalog(
            """
              - id: badpip
                name: Bad Pip
                publisher: Test
                version: latest
                category: 工具
                phase: 2
                download:
                  type: command
                  command: python
                  args: ['-m', 'pip', 'install', 'demo']
                install:
                  kind: pip
                  successExitCodes: [0]
            """));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*pip kind*sourceMirrorGroups*");
    }

    [Fact]
    public void Loader_Rejects_Invalid_Pip_Config_Key()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.yaml", """
            schemaVersion: 1
            kind: desktopops.software-catalog
            metadata:
              id: test
              requiresApproval: true
            routePolicy:
              probeTimeoutMilliseconds: 2500
              probeBytes: 65536
              latencyWeight: 0.6
              throughputWeight: 0.4
              cacheMinutes: 0
              sourceMirrorGroups:
                - id: pip-index
                  kind: pypiIndex
                  candidates:
                    - id: official
                      url: 'https://pypi.org/simple'
                      official: true
                    - id: tuna
                      url: 'https://pypi.tuna.tsinghua.edu.cn/simple'
            items:
              - id: badpipconfig
                name: Bad Pip Config
                publisher: Test
                version: latest
                category: 工具
                phase: 2
                download:
                  type: direct
                  url: 'https://example.com/tool.zip'
                  fileName: tool.zip
                install:
                  kind: zip
                  successExitCodes: [0]
                postInstall:
                  sourceMirrors:
                    - group: pip-index
                      pipConfigKey: index-url
            """);

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*pipConfigKey*");
    }

    [Fact]
    public void Loader_Rejects_Direct_Command_Pair_Because_Command_Does_Not_Consume_Download()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.yaml", MinimalCatalog(
            """
              - id: directcommand
                name: Direct Command
                publisher: Test
                version: latest
                category: 工具
                phase: 2
                download:
                  type: direct
                  url: 'https://example.com/tool.ps1'
                install:
                  kind: command
                  successExitCodes: [0]
            """));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*不兼容*");
    }

    [Theory]
    [InlineData("kind: badkind", "*uninstall.kind*")]
    [InlineData("kind: pip|packageName: '-x'", "*packageName*")]
    public void Loader_Rejects_Invalid_Uninstall_Rules(string uninstallFields, string expectedMessagePart)
    {
        using var workspace = new TestWorkspace();
        var uninstallBlock = "    uninstall:\n      " + string.Join("\n      ", uninstallFields.Split('|'));
        var item = string.Join("\n",
        [
            "  - id: baduninstall",
            "    name: Bad Uninstall",
            "    publisher: Test",
            "    version: latest",
            "    category: 工具",
            "    phase: 6",
            "    download:",
            "      type: command",
            "      command: python",
            "      args: [-m, pip, install, uv]",
            "    install:",
            "      kind: pip",
            "      sourceMirrorGroups: [pip-index]",
            "      successExitCodes: [0]",
            uninstallBlock
        ]);
        var groups = string.Join("\n",
        [
            "    - id: pip-index",
            "      kind: pypiIndex",
            "      candidates:",
            "        - id: official",
            "          url: 'https://pypi.org/simple'",
            "          official: true",
            "        - id: mirror",
            "          url: 'https://mirror.example.com/simple'"
        ]);
        var path = workspace.CreateFile("catalog.yaml", CatalogWithGroups(groups, item));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage(expectedMessagePart);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("not-a-sha256")]
    public void Loader_Rejects_Invalid_Download_Sha256(string sha)
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("catalog.yaml", $$"""
            schemaVersion: 1
            kind: desktopops.software-catalog
            metadata:
              id: test
              requiresApproval: true
            items:
              - id: badsha
                name: Bad Sha
                publisher: Test
                version: latest
                category: 工具
                phase: 2
                download:
                  type: direct
                  url: 'https://example.com/setup.exe'
                  fileName: setup.exe
                  sha256: '{{sha}}'
                install:
                  kind: exe
                  successExitCodes: [0]
            """);

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*download.sha256*");
    }

    [Fact]
    public void Loader_Rejects_Scoop_Without_Download_Sha256()
    {
        using var workspace = new TestWorkspace();
        var item = string.Join("\n",
        [
            "  - id: scoop",
            "    name: Scoop",
            "    publisher: ScoopInstaller",
            "    version: latest",
            "    category: 开发",
            "    phase: 6",
            "    isDeveloperTool: true",
            "    download:",
            "      type: direct",
            "      url: 'https://raw.githubusercontent.com/ScoopInstaller/Install/e983215f03f87e63e341337fe106fb5fc9c35bd1/install.ps1'",
            "      fileName: install.ps1",
            "    install:",
            "      kind: scoop",
            "      sourceMirrorGroups: [scoop-source, scoop-main-bucket]",
            "      successExitCodes: [0]"
        ]);
        var groups = string.Join("\n",
        [
            "    - id: scoop-source",
            "      kind: gitRepo",
            "      candidates:",
            "        - id: official",
            "          url: 'https://github.com/ScoopInstaller/Scoop.git'",
            "          official: true",
            "        - id: mirror",
            "          url: 'https://mirror.example.com/scoop.git'",
            "    - id: scoop-main-bucket",
            "      kind: gitRepo",
            "      candidates:",
            "        - id: official",
            "          url: 'https://github.com/ScoopInstaller/Main.git'",
            "          official: true",
            "        - id: mirror",
            "          url: 'https://mirror.example.com/main.git'"
        ]);
        var path = workspace.CreateFile("catalog.yaml", CatalogWithGroups(groups, item));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*download.sha256*");
    }

    [Fact]
    public void Loader_Forbids_Package_Uninstall_For_Scoop_Bootstrap()
    {
        using var workspace = new TestWorkspace();
        var item = string.Join("\n",
        [
            "  - id: scoop",
            "    name: Scoop",
            "    publisher: ScoopInstaller",
            "    version: latest",
            "    category: 开发",
            "    phase: 6",
            "    download:",
            "      type: direct",
            "      url: 'https://raw.githubusercontent.com/ScoopInstaller/Install/master/install.ps1'",
            "      sha256: '0000000000000000000000000000000000000000000000000000000000000000'",
            "    install:",
            "      kind: scoop",
            "      sourceMirrorGroups: [scoop-source, scoop-main-bucket]",
            "      successExitCodes: [0]",
            "    uninstall:",
            "      kind: pip",
            "      packageName: uv"
        ]);
        var groups = string.Join("\n",
        [
            "    - id: scoop-source",
            "      kind: gitRepo",
            "      candidates:",
            "        - id: official",
            "          url: 'https://github.com/ScoopInstaller/Scoop.git'",
            "          official: true",
            "        - id: mirror",
            "          url: 'https://mirror.example.com/scoop.git'",
            "    - id: scoop-main-bucket",
            "      kind: gitRepo",
            "      candidates:",
            "        - id: official",
            "          url: 'https://github.com/ScoopInstaller/Main.git'",
            "          official: true",
            "        - id: mirror",
            "          url: 'https://mirror.example.com/main.git'"
        ]);
        var path = workspace.CreateFile("catalog.yaml", CatalogWithGroups(groups, item));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*Scoop 本体*");
    }

    [Fact]
    public void Loader_Rejects_Pip_Uninstall_Package_That_Does_Not_Match_Install_Command()
    {
        using var workspace = new TestWorkspace();
        var item = string.Join("\n",
        [
            "  - id: uv",
            "    name: uv",
            "    publisher: Astral Software",
            "    version: latest",
            "    category: 开发",
            "    phase: 6",
            "    download:",
            "      type: command",
            "      command: python",
            "      args: [-m, pip, install, --upgrade, uv]",
            "    install:",
            "      kind: pip",
            "      sourceMirrorGroups: [pip-index]",
            "      successExitCodes: [0]",
            "    uninstall:",
            "      kind: pip",
            "      packageName: uvx"
        ]);
        var groups = string.Join("\n",
        [
            "    - id: pip-index",
            "      kind: pypiIndex",
            "      candidates:",
            "        - id: official",
            "          url: 'https://pypi.org/simple'",
            "          official: true",
            "        - id: mirror",
            "          url: 'https://mirror.example.com/simple'"
        ]);
        var path = workspace.CreateFile("catalog.yaml", CatalogWithGroups(groups, item));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>()
            .WithMessage("*uninstall.packageName*pip install*uvx*");
    }

    [Fact]
    public void Loader_Rejects_UvTool_Uninstall_Package_That_Does_Not_Match_Install_Command()
    {
        using var workspace = new TestWorkspace();
        var item = string.Join("\n",
        [
            "  - id: ww-climanager",
            "    name: ww-climanager",
            "    publisher: Test",
            "    version: latest",
            "    category: 开发工具",
            "    phase: 6",
            "    download:",
            "      type: command",
            "      command: uv",
            "      args: [tool, install, ww-manager]",
            "    install:",
            "      kind: uvTool",
            "      sourceMirrorGroups: [pip-index]",
            "      successExitCodes: [0]",
            "    uninstall:",
            "      kind: uvTool",
            "      packageName: ww"
        ]);
        var groups = string.Join("\n",
        [
            "    - id: pip-index",
            "      kind: pypiIndex",
            "      candidates:",
            "        - id: official",
            "          url: 'https://pypi.org/simple'",
            "          official: true",
            "        - id: mirror",
            "          url: 'https://mirror.example.com/simple'"
        ]);
        var path = workspace.CreateFile("catalog.yaml", CatalogWithGroups(groups, item));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>()
            .WithMessage("*uninstall.packageName*ww-manager*ww*");
    }

    [Fact]
    public void Loader_Rejects_UvTool_Uninstall_When_Download_Command_Is_Not_Uv()
    {
        using var workspace = new TestWorkspace();
        var item = string.Join("\n",
        [
            "  - id: ww-climanager",
            "    name: ww-climanager",
            "    publisher: Test",
            "    version: latest",
            "    category: 开发工具",
            "    phase: 6",
            "    download:",
            "      type: command",
            "      command: python",
            "      args: [tool, install, ww-manager]",
            "    install:",
            "      kind: uvTool",
            "      sourceMirrorGroups: [pip-index]",
            "      successExitCodes: [0]",
            "    uninstall:",
            "      kind: uvTool",
            "      packageName: ww-manager"
        ]);
        var groups = string.Join("\n",
        [
            "    - id: pip-index",
            "      kind: pypiIndex",
            "      candidates:",
            "        - id: official",
            "          url: 'https://pypi.org/simple'",
            "          official: true",
            "        - id: mirror",
            "          url: 'https://mirror.example.com/simple'"
        ]);
        var path = workspace.CreateFile("catalog.yaml", CatalogWithGroups(groups, item));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>()
            .WithMessage("*download.command*uv*");
    }

    [Fact]
    public void Loader_Rejects_Unknown_Source_Mirror_Group_Kind()
    {
        using var workspace = new TestWorkspace();
        var groups = string.Join("\n",
        [
            "    - id: g1",
            "      kind: svnRepo",
            "      candidates:",
            "        - id: official",
            "          url: 'https://a.example/repo'",
            "          official: true",
            "        - id: mirror",
            "          url: 'https://b.example/repo'"
        ]);
        var item = string.Join("\n",
        [
            "  - id: manualtool",
            "    name: Manual",
            "    publisher: Test",
            "    version: latest",
            "    category: 工具",
            "    phase: 2",
            "    download:",
            "      type: manual",
            "    install:",
            "      kind: manual",
            "      successExitCodes: [0]"
        ]);
        var path = workspace.CreateFile("catalog.yaml", CatalogWithGroups(groups, item));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*sourceMirrorGroups.kind*");
    }

    [Fact]
    public void Loader_Rejects_Command_Not_In_Whitelist()
    {
        using var workspace = new TestWorkspace();
        var item = string.Join("\n",
        [
            "  - id: badcmd",
            "    name: Bad Cmd",
            "    publisher: Test",
            "    version: latest",
            "    category: 工具",
            "    phase: 2",
            "    download:",
            "      type: command",
            "      command: cmd.exe",
            "      args: ['/c', 'echo hi']",
            "    install:",
            "      kind: command",
            "      successExitCodes: [0]"
        ]);
        var path = workspace.CreateFile("catalog.yaml", MinimalCatalog(item));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*command.command*白名单*");
    }

    [Fact]
    public void Loader_Rejects_Fallback_Command_Not_In_Whitelist()
    {
        using var workspace = new TestWorkspace();
        var item = string.Join("\n",
        [
            "  - id: badfallback",
            "    name: Bad Fallback",
            "    publisher: Test",
            "    version: latest",
            "    category: 工具",
            "    phase: 2",
            "    download:",
            "      type: command",
            "      command: python",
            "      fallbackCommand: 'C:\\evil\\tool.exe'",
            "      args: ['-m', 'pip', 'install', 'demo']",
            "    install:",
            "      kind: command",
            "      successExitCodes: [0]"
        ]);
        var path = workspace.CreateFile("catalog.yaml", MinimalCatalog(item));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*fallbackCommand*白名单*");
    }

    [Fact]
    public void Loader_Rejects_Mirror_Group_Kind_Mismatch()
    {
        using var workspace = new TestWorkspace();
        var groups = string.Join("\n",
        [
            "    - id: g1",
            "      kind: gitRepo",
            "      candidates:",
            "        - id: official",
            "          url: 'https://a.example/repo.git'",
            "          official: true",
            "        - id: mirror",
            "          url: 'https://b.example/repo.git'"
        ]);
        var item = string.Join("\n",
        [
            "  - id: badpip",
            "    name: Bad Pip",
            "    publisher: Test",
            "    version: latest",
            "    category: 工具",
            "    phase: 2",
            "    download:",
            "      type: command",
            "      command: python",
            "      args: ['-m', 'pip', 'install', 'demo']",
            "    install:",
            "      kind: pip",
            "      sourceMirrorGroups: [g1]",
            "      successExitCodes: [0]"
        ]);
        var path = workspace.CreateFile("catalog.yaml", CatalogWithGroups(groups, item));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*pip*pypiIndex*");
    }

    [Fact]
    public void Loader_Rejects_Mirror_Candidate_With_UserInfo()
    {
        using var workspace = new TestWorkspace();
        var groups = string.Join("\n",
        [
            "    - id: g1",
            "      kind: gitRepo",
            "      candidates:",
            "        - id: official",
            "          url: 'https://user:pass@a.example/repo.git'",
            "          official: true",
            "        - id: mirror",
            "          url: 'https://b.example/repo.git'"
        ]);
        var item = string.Join("\n",
        [
            "  - id: manualtool",
            "    name: Manual",
            "    publisher: Test",
            "    version: latest",
            "    category: 工具",
            "    phase: 2",
            "    download:",
            "      type: manual",
            "    install:",
            "      kind: manual",
            "      successExitCodes: [0]"
        ]);
        var path = workspace.CreateFile("catalog.yaml", CatalogWithGroups(groups, item));

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*用户名密码*");
    }

    private static string CatalogWithGroups(string groupsYaml, string itemYaml)
        => string.Join("\n",
        [
            "schemaVersion: 1",
            "kind: desktopops.software-catalog",
            "metadata:",
            "  id: test",
            "  requiresApproval: true",
            "routePolicy:",
            "  probeTimeoutMilliseconds: 2500",
            "  latencyWeight: 0.6",
            "  throughputWeight: 0.4",
            "  sourceMirrorGroups:",
            groupsYaml,
            "items:",
            itemYaml
        ]);

    private static bool Matches(SoftwareItemDefinition item, string displayName)
        => item.Detect!.DisplayNamePatterns.Any(pattern =>
            Regex.IsMatch(displayName, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    private static string ApiDemoItem(string downloadBlock)
    {
        var normalized = downloadBlock.Replace("\r\n", "\n", StringComparison.Ordinal);
        var indented = string.Join("\n", normalized.Split('\n').Select(line => "      " + line));
        return string.Join("\n",
        [
            "  - id: apidemo",
            "    name: Api Demo",
            "    publisher: Test",
            "    version: latest",
            "    category: 办公与 AI",
            "    phase: 2",
            "    download:",
            indented,
            "    install:",
            "      kind: manualDownload",
            "      args: ''",
            "      successExitCodes: [0, 3010, 1641]",
            "      timeoutMinutes: 20"
        ]);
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

    [Theory]
    [InlineData("0")]
    [InlineData("241")]
    [InlineData("-5")]
    public void Loader_Rejects_TimeoutMinutes_Outside_1_To_240(string timeout)
    {
        using var workspace = new TestWorkspace();
        var yaml = File.ReadAllText(FindCatalogPath()).Replace("timeoutMinutes: 20", $"timeoutMinutes: {timeout}", StringComparison.Ordinal);
        var path = workspace.CreateFile("catalog.yaml", yaml);

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        act.Should().Throw<SoftwareCatalogException>().WithMessage("*timeoutMinutes*1-240*");
    }

    [Theory]
    [InlineData("1")]
    [InlineData("240")]
    public void Loader_Accepts_TimeoutMinutes_Boundaries(string timeout)
    {
        using var workspace = new TestWorkspace();
        var yaml = File.ReadAllText(FindCatalogPath()).Replace("timeoutMinutes: 20", $"timeoutMinutes: {timeout}", StringComparison.Ordinal);
        var path = workspace.CreateFile("catalog.yaml", yaml);

        SoftwareCatalogManifestLoader.Load(path).Should().NotBeNull();
    }

    [Fact]
    public void Loader_Aggregates_All_Invalid_Timeouts_In_One_Error()
    {
        var source = File.ReadAllText(FindCatalogPath());
        var first = source.IndexOf("timeoutMinutes: 20", StringComparison.Ordinal);
        var second = source.IndexOf("timeoutMinutes: 20", first + 1, StringComparison.Ordinal);
        second.Should().BeGreaterThan(first);
        var yaml = source[..first] + "timeoutMinutes: 0"
            + source[(first + "timeoutMinutes: 20".Length)..second] + "timeoutMinutes: 241"
            + source[(second + "timeoutMinutes: 20".Length)..];
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("aggregate.yaml", yaml);

        var act = () => SoftwareCatalogManifestLoader.Load(path);

        var exception = act.Should().Throw<SoftwareCatalogException>().Which;
        exception.Message.Should().Contain(": 0").And.Contain(": 241").And.Contain("请修改清单后重试");
        exception.Message.Split('；').Length.Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public void Loader_Rejects_Duplicate_And_NonHttps_SourceMirror_Fields()
    {
        var source = File.ReadAllText(FindCatalogPath());
        using var workspace = new TestWorkspace();

        var duplicatePath = workspace.CreateFile("dup.yaml", source.Replace("- id: gh-proxy", "- id: official", StringComparison.Ordinal));
        var dupAct = () => SoftwareCatalogManifestLoader.Load(duplicatePath);
        dupAct.Should().Throw<SoftwareCatalogException>().WithMessage("*重复*");

        foreach (var (oldUrl, badUrl, field) in new[]
        {
            ("https://pypi.org/simple/uv/", "http://pypi.org/simple/uv/", "probeUrl"),
            ("https://github.com/ScoopInstaller/Scoop/archive/master.zip", "ftp://github.com/a.zip", "zipUrl"),
            ("https://github.com/ScoopInstaller/Scoop.git", "not-a-uri", "url")
        })
        {
            var badPath = workspace.CreateFile(field + ".yaml", source.Replace(oldUrl, badUrl, StringComparison.Ordinal));
            var act = () => SoftwareCatalogManifestLoader.Load(badPath);
            act.Should().Throw<SoftwareCatalogException>().WithMessage($"*{field}*HTTPS*");
        }
    }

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
