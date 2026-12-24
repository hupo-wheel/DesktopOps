using System.Xml.Linq;
using DesktopOps.Infrastructure.Imaging;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Imaging;

public sealed class AppxImageProbeTests
{
    [Fact]
    public void ProvisionedParser_Reads_Package_Blocks()
    {
        const string output = """
            Deployment Image Servicing and Management tool
            Version: 10.0.22621.1

            Image Version: 10.0.22621.2715

            The operation completed successfully.

            PackageName : Microsoft.BingWeather_4.53.5342.0_neutral_~_8wekyb3d8bbwe
            DisplayName : Microsoft.BingWeather
            Version : 4.53.5342.0
            Architecture : neutral
            ResourceId : ~

            PackageName : Microsoft.VCLibs.140.00_14.0.33519.0_x64__8wekyb3d8bbwe
            DisplayName : Microsoft.VCLibs.140.00
            Version : 14.0.33519.0
            Architecture : x64

            """;

        var entries = ProvisionedAppxOutputParser.Parse(output);

        entries.Should().HaveCount(2);
        entries[0].PackageName.Should().Be("Microsoft.BingWeather_4.53.5342.0_neutral_~_8wekyb3d8bbwe");
        entries[0].Version.Should().Be("4.53.5342.0");
        ProvisionedAppxOutputParser.ToIdentityName(entries[0].PackageName).Should().Be("Microsoft.BingWeather");
        ProvisionedAppxOutputParser.ToIdentityName(entries[1].PackageName).Should().Be("Microsoft.VCLibs.140.00");
    }

    [Fact]
    public void ManifestScanner_Reads_SystemApps_And_WindowsApps()
    {
        using var workspace = new TestWorkspace();
        var mount = workspace.CreateDirectory("mount");
        workspace.CreateFile(
            Path.Combine("mount", "Windows", "SystemApps", "Shell", "AppxManifest.xml"),
            ManifestXml("ShellExperienceHost", "Shell", framework: false, resource: false, "Dep.One"));
        workspace.CreateFile(
            Path.Combine("mount", "Program Files", "WindowsApps", "Dep.One_1.0_x64__publisher", "AppxManifest.xml"),
            ManifestXml("Dep.One", "Dependency", framework: true, resource: false));
        workspace.CreateFile(
            Path.Combine("mount", "Program Files", "WindowsApps", "Res.Pack_1.0_neutral__publisher", "AppxManifest.xml"),
            ManifestXml("Res.Pack", "Resources", framework: false, resource: true));

        var manifests = AppxManifestScanner.Scan(mount);

        manifests.Should().HaveCount(3);
        manifests["ShellExperienceHost"].Dependencies.Should().Equal("Dep.One");
        manifests["ShellExperienceHost"].Version.Should().Be("1.0.0.0");
        manifests["Dep.One"].IsFramework.Should().BeTrue();
        manifests["Res.Pack"].IsResourcePackage.Should().BeTrue();
        manifests["Res.Pack"].DisplayName.Should().Be("Resources");
    }

    [Fact]
    public void BuildPackagesFromManifests_Uses_WindowsApps_As_Candidates_And_All_For_Dependencies()
    {
        var windowsApps = new Dictionary<string, AppxManifestInfo>(StringComparer.OrdinalIgnoreCase)
        {
            ["App.One"] = new("App.One", "App One", false, false, ["Dep.Framework", "Shell.Dep"], "2.3.4.5"),
            ["Dep.Framework"] = new("Dep.Framework", "Framework", true, false, [], "1.0"),
            ["Microsoft.VCLibs.140.00"] = new("Microsoft.VCLibs.140.00", null, false, false, [], "14.0")
        };
        var all = new Dictionary<string, AppxManifestInfo>(windowsApps, StringComparer.OrdinalIgnoreCase)
        {
            ["Shell.Dep"] = new("Shell.Dep", "Shell Dep", false, false, ["Dep.Framework"], "1.0")
        };

        var packages = DismAppxImageProbe.BuildPackagesFromManifests(windowsApps, all);

        packages.Select(package => package.Name).Should().Equal(
            "App.One", "Dep.Framework", "Microsoft.VCLibs.140.00");
        var app = packages.Single(package => package.Name == "App.One");
        app.Version.Should().Be("2.3.4.5");
        app.IsDependency.Should().BeFalse();
        packages.Single(package => package.Name == "Dep.Framework").IsDependency.Should().BeTrue();
        packages.Single(package => package.Name == "Microsoft.VCLibs.140.00").IsDependency.Should().BeTrue();
    }

    [Fact]
    public async Task Probe_Prefers_Direct_Scanner_Without_Calling_Dism()
    {
        using var workspace = new TestWorkspace();
        var image = workspace.CreateFile("install.wim", "fixture");
        var workRoot = workspace.CreateDirectory("work");
        var cacheDir = workspace.CreateDirectory("cache");
        var runner = new FakeRunner(_ => throw new InvalidOperationException("直读成功时不应调用 DISM"));
        var windowsApps = new Dictionary<string, AppxManifestInfo>(StringComparer.OrdinalIgnoreCase)
        {
            ["App.One"] = new("App.One", "App One", false, false, ["Dep.Framework"], "1.2.3.4"),
            ["Dep.Framework"] = new("Dep.Framework", "Framework", true, false, [], "1.0.0.0")
        };
        var all = new Dictionary<string, AppxManifestInfo>(windowsApps, StringComparer.OrdinalIgnoreCase)
        {
            ["Shell.Host"] = new("Shell.Host", "Shell", false, false, ["Dep.Framework"], "1.0.0.0")
        };
        var scanner = new FakeDirectScanner(
            work => new AppxDirectScanOutcome(new AppxDirectScanResult(all, windowsApps), null));
        var probe = new DismAppxImageProbe(runner, cacheDir, workRoot, logger: null, scanner);

        var first = await probe.ProbeAsync(image, 2, "KEY123");

        first.Succeeded.Should().BeTrue();
        first.FromCache.Should().BeFalse();
        first.Packages.Select(package => package.Name).Should().Equal("App.One", "Dep.Framework");
        first.Packages.Single(package => package.Name == "App.One").Version.Should().Be("1.2.3.4");
        first.Packages.Single(package => package.Name == "Dep.Framework").IsDependency.Should().BeTrue();
        runner.Calls.Should().BeEmpty();
        scanner.Calls.Should().Be(1);
        Directory.GetDirectories(workRoot).Should().BeEmpty();

        var second = await probe.ProbeAsync(image, 2, "KEY123");
        second.FromCache.Should().BeTrue();
        scanner.Calls.Should().Be(1, "命中缓存后不再执行直读");
    }

    [Fact]
    public async Task Probe_Falls_Back_To_Dism_When_Direct_Scanner_Fails()
    {
        using var workspace = new TestWorkspace();
        var image = workspace.CreateFile("install.wim", "fixture");
        var workRoot = workspace.CreateDirectory("work");
        var runner = new FakeRunner(request =>
        {
            var args = request.Arguments;
            if (args.Contains("/Mount-Image"))
            {
                var mountDir = ArgValue(args, "/MountDir:");
                WriteManifest(mountDir, Path.Combine("Program Files", "WindowsApps", "AppOne_1.0_x64__p"), ManifestXml("App.One", "App One", false, false));
                return Success();
            }

            if (args.Contains("/Get-ProvisionedAppxPackages"))
            {
                return Success("""
                    PackageName : App.One_1.0_x64__p
                    DisplayName : App.One
                    Version : 1.0
                    """);
            }

            if (args.Contains("/Unmount-Image"))
            {
                var mountDir = ArgValue(args, "/MountDir:");
                if (Directory.Exists(mountDir))
                {
                    Directory.Delete(mountDir, recursive: true);
                }

                return Success();
            }

            throw new InvalidOperationException("unexpected args: " + string.Join(' ', args));
        });
        var scanner = new FakeDirectScanner(_ => new AppxDirectScanOutcome(null, "不支持的镜像格式"));
        var probe = new DismAppxImageProbe(runner, null, workRoot, null, scanner);

        var result = await probe.ProbeAsync(image, 1, "KEY");

        result.Succeeded.Should().BeTrue();
        result.Packages.Select(package => package.Name).Should().Equal("App.One");
        scanner.Calls.Should().Be(1);
        runner.Calls.Should().HaveCount(3);
    }

    [Fact]
    public void BuildPackages_Marks_Framework_Resource_Referenced_And_Known_Dependency_Packages()
    {
        var manifests = new Dictionary<string, AppxManifestInfo>(StringComparer.OrdinalIgnoreCase)
        {
            ["App.One"] = new("App.One", "App One", false, false, ["Dep.Framework", "Shared.Dep"]),
            ["App.Two"] = new("App.Two", "App Two", false, false, ["Shared.Dep"]),
            ["Dep.Framework"] = new("Dep.Framework", "Framework", true, false, []),
            ["Shared.Dep"] = new("Shared.Dep", "Shared", false, false, []),
            ["Res.Dep"] = new("Res.Dep", "Res", false, true, [])
        };
        ProvisionedAppxEntry[] provisioned =
        [
            new("App.One_1.0_x64__p", "App.One", "1.0"),
            new("App.Two_1.0_x64__p", "App.Two", "1.0"),
            new("Dep.Framework_1.0_x64__p", "Dep.Framework", "1.0"),
            new("Shared.Dep_1.0_x64__p", "Shared.Dep", "1.0"),
            new("Res.Dep_1.0_neutral__p", "Res.Dep", "1.0"),
            new("Microsoft.VCLibs.140.00_14.0_x64__p", "Microsoft.VCLibs.140.00", "14.0")
        ];

        var packages = DismAppxImageProbe.BuildPackages(provisioned, manifests);

        packages.Select(package => package.Name).Should().Equal(
            "App.One", "App.Two", "Dep.Framework", "Shared.Dep", "Res.Dep", "Microsoft.VCLibs.140.00");
        packages.Single(package => package.Name == "App.One").IsDependency.Should().BeFalse();
        packages.Single(package => package.Name == "App.Two").IsDependency.Should().BeFalse();
        packages.Single(package => package.Name == "Dep.Framework").IsDependency.Should().BeTrue();
        packages.Single(package => package.Name == "Dep.Framework").IsFramework.Should().BeTrue();
        packages.Single(package => package.Name == "Shared.Dep").IsDependency.Should().BeTrue("被其他应用引用即视为依赖");
        packages.Single(package => package.Name == "Res.Dep").IsDependency.Should().BeTrue();
        packages.Single(package => package.Name == "Microsoft.VCLibs.140.00").IsDependency.Should().BeTrue();
        packages.Single(package => package.Name == "App.One").Dependencies.Should().Equal("Dep.Framework", "Shared.Dep");
    }

    [Fact]
    public async Task Probe_Mounts_Lists_Scans_Unmounts_And_Caches_Result()
    {
        using var workspace = new TestWorkspace();
        var image = workspace.CreateFile("install.wim", "fixture");
        var workRoot = workspace.CreateDirectory("work");
        var cacheDir = workspace.CreateDirectory("cache");
        var runner = new FakeRunner(request =>
        {
            var args = request.Arguments;
            if (args.Contains("/Mount-Image"))
            {
                var mountDir = ArgValue(args, "/MountDir:");
                WriteManifest(mountDir, Path.Combine("Windows", "SystemApps", "App1"), ManifestXml("App.One", "App One", false, false, "Dep.Framework"));
                WriteManifest(mountDir, Path.Combine("Program Files", "WindowsApps", "DepFramework_1.0_x64__p"), ManifestXml("Dep.Framework", "Framework", true, false));
                return Success();
            }

            if (args.Contains("/Get-ProvisionedAppxPackages"))
            {
                return Success("""
                    PackageName : App.One_1.0_x64__p
                    DisplayName : App.One
                    Version : 1.0

                    PackageName : Dep.Framework_1.0_x64__p
                    DisplayName : Dep.Framework
                    Version : 1.0
                    """);
            }

            if (args.Contains("/Unmount-Image"))
            {
                var mountDir = ArgValue(args, "/MountDir:");
                if (Directory.Exists(mountDir))
                {
                    Directory.Delete(mountDir, recursive: true);
                }

                return Success();
            }

            throw new InvalidOperationException("unexpected args: " + string.Join(' ', args));
        });
        var probe = new DismAppxImageProbe(runner, cacheDir, workRoot);

        var first = await probe.ProbeAsync(image, 3, "ABCDEF0123");

        first.Succeeded.Should().BeTrue();
        first.FromCache.Should().BeFalse();
        first.Packages.Select(package => package.Name).Should().Equal("App.One", "Dep.Framework");
        first.Packages.Single(package => package.Name == "App.One").DisplayName.Should().Be("App One");
        first.Packages.Single(package => package.Name == "Dep.Framework").IsDependency.Should().BeTrue();
        Directory.GetDirectories(workRoot).Should().BeEmpty("挂载目录在 finally 中清理");
        Directory.GetFiles(cacheDir).Should().ContainSingle();
        runner.Calls.Should().HaveCount(3);

        var second = await probe.ProbeAsync(image, 3, "ABCDEF0123");

        second.Succeeded.Should().BeTrue();
        second.FromCache.Should().BeTrue();
        second.Packages.Select(package => package.Name).Should().Equal("App.One", "Dep.Framework");
        runner.Calls.Should().HaveCount(3, "命中缓存后不再调用 DISM");
    }

    [Fact]
    public async Task Probe_Mount_Failure_Returns_Reason_Without_Unmount()
    {
        using var workspace = new TestWorkspace();
        var image = workspace.CreateFile("install.wim", "fixture");
        var workRoot = workspace.CreateDirectory("work");
        var runner = new FakeRunner(_ =>
            new ProcessResult(740, string.Empty, "Access is denied.", TimeSpan.Zero));
        var probe = new DismAppxImageProbe(runner, cacheDirectory: null, workRoot);

        var result = await probe.ProbeAsync(image, 1, "key");

        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Contain("挂载镜像失败").And.Contain("740");
        result.Packages.Should().BeEmpty();
        runner.Calls.Should().ContainSingle("挂载失败时不会继续列出或卸载");
    }

    [Fact]
    public async Task Probe_Missing_Image_Returns_Failure_Without_Running_Process()
    {
        using var workspace = new TestWorkspace();
        var runner = new FakeRunner(_ => throw new InvalidOperationException("不应调用进程"));
        var probe = new DismAppxImageProbe(runner, cacheDirectory: null, workRoot: workspace.Root);

        var result = await probe.ProbeAsync(Path.Combine(workspace.Root, "missing.wim"), 1, "key");

        result.Succeeded.Should().BeFalse();
        result.ErrorMessage.Should().Contain("镜像文件不存在");
        runner.Calls.Should().BeEmpty();
    }

    private sealed class FakeDirectScanner(Func<string, AppxDirectScanOutcome> handler) : IAppxDirectScanner
    {
        public int Calls { get; private set; }

        public AppxDirectScanOutcome TryScan(
            string imagePath,
            int imageIndex,
            string workRoot,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return handler(workRoot);
        }
    }

    private static string ManifestXml(string name, string displayName, bool framework, bool resource, params string[] dependencies)
    {
        XNamespace ns = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
        var package = new XElement(
            ns + "Package",
            new XElement(ns + "Identity", new XAttribute("Name", name), new XAttribute("Publisher", "CN=Test"), new XAttribute("Version", "1.0.0.0")),
            new XElement(ns + "Properties", new XElement(ns + "DisplayName", displayName)));
        if (framework)
        {
            package.Add(new XElement(ns + "Framework"));
        }

        if (resource)
        {
            package.Add(new XElement(ns + "ResourcePackage"));
        }

        if (dependencies.Length > 0)
        {
            package.Add(new XElement(
                ns + "Dependencies",
                dependencies.Select(dependency => new XElement(ns + "PackageDependency", new XAttribute("Name", dependency), new XAttribute("MinVersion", "1.0.0.0")))));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", null), package).ToString(SaveOptions.DisableFormatting);
    }

    private static void WriteManifest(string mountDir, string relativeDirectory, string xml)
    {
        var directory = Path.Combine(mountDir, relativeDirectory);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "AppxManifest.xml"), xml);
    }

    private static string ArgValue(IReadOnlyList<string> args, string prefix)
        => args.First(arg => arg.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];

    private static ProcessResult Success(string stdout = "") => new(0, stdout, string.Empty, TimeSpan.Zero);

    private sealed class FakeRunner : IProcessRunner
    {
        private readonly Func<ProcessRequest, ProcessResult> _handler;

        public FakeRunner(Func<ProcessRequest, ProcessResult> handler) => _handler = handler;

        public List<ProcessRequest> Calls { get; } = [];

        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default)
        {
            Calls.Add(request);
            return Task.FromResult(_handler(request));
        }
    }
}
