using DesktopOps.Infrastructure.Fonts;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Fonts;

public sealed class BundledFontProvisionerTests : IDisposable
{
    private const string BlueakaFile = "Blueaka.ttf";
    private const string BlueakaValueName = "BlueakaBetaGBK DemiBold (TrueType)";

    private readonly TestWorkspace _workspace = new();
    private readonly string _bundledDirectory;
    private readonly string _userFontsDirectory;

    public BundledFontProvisionerTests()
    {
        _bundledDirectory = _workspace.CreateDirectory("app/Assets/Fonts");
        _userFontsDirectory = Path.Combine(_workspace.Root, "userFonts");
    }

    public void Dispose() => _workspace.Dispose();

    private sealed class FakeRegistrar : IUserFontRegistrar
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Loaded { get; } = [];

        public int NotifyCount { get; private set; }

        public string? GetRegisteredPath(string valueName) => Values.GetValueOrDefault(valueName);

        public void SetRegisteredPath(string valueName, string filePath) => Values[valueName] = filePath;

        public void LoadFontResource(string filePath) => Loaded.Add(filePath);

        public void NotifyFontsChanged() => NotifyCount++;
    }

    private string AddBundledFont(string fileName, int size)
    {
        var path = Path.Combine(_bundledDirectory, fileName);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    [Fact]
    public void Provision_Copies_Registers_And_Notifies()
    {
        AddBundledFont(BlueakaFile, 64);
        var registrar = new FakeRegistrar();

        var result = new BundledFontProvisioner(registrar, _userFontsDirectory)
            .Provision(_bundledDirectory);

        result.BundledCount.Should().Be(1);
        result.CopiedCount.Should().Be(1);
        result.RegisteredCount.Should().Be(1);
        result.Changed.Should().BeTrue();
        var target = Path.Combine(_userFontsDirectory, BlueakaFile);
        File.Exists(target).Should().BeTrue();
        new FileInfo(target).Length.Should().Be(64);
        registrar.Values[BlueakaValueName].Should().Be(target);
        registrar.Loaded.Should().Equal(target);
        registrar.NotifyCount.Should().Be(1);
    }

    [Fact]
    public void Provision_Second_Run_Is_NoOp()
    {
        AddBundledFont(BlueakaFile, 64);
        var registrar = new FakeRegistrar();
        var provisioner = new BundledFontProvisioner(registrar, _userFontsDirectory);
        provisioner.Provision(_bundledDirectory);

        var second = provisioner.Provision(_bundledDirectory);

        second.BundledCount.Should().Be(1);
        second.CopiedCount.Should().Be(0);
        second.RegisteredCount.Should().Be(0);
        second.Changed.Should().BeFalse();
        registrar.Loaded.Should().HaveCount(1);
        registrar.NotifyCount.Should().Be(1);
    }

    [Fact]
    public void Provision_Replaces_Stale_User_Copy()
    {
        AddBundledFont(BlueakaFile, 64);
        Directory.CreateDirectory(_userFontsDirectory);
        var target = Path.Combine(_userFontsDirectory, BlueakaFile);
        File.WriteAllBytes(target, new byte[16]);
        var registrar = new FakeRegistrar();
        registrar.SetRegisteredPath(BlueakaValueName, target);

        var result = new BundledFontProvisioner(registrar, _userFontsDirectory)
            .Provision(_bundledDirectory);

        result.CopiedCount.Should().Be(1);
        result.RegisteredCount.Should().Be(0);
        new FileInfo(target).Length.Should().Be(64);
        registrar.Loaded.Should().Equal(target);
        registrar.NotifyCount.Should().Be(1);
    }

    [Fact]
    public void Provision_Registers_When_Value_Points_Elsewhere()
    {
        AddBundledFont(BlueakaFile, 64);
        var registrar = new FakeRegistrar();
        registrar.SetRegisteredPath(BlueakaValueName, @"C:\Windows\Fonts\Blueaka.ttf");

        var result = new BundledFontProvisioner(registrar, _userFontsDirectory)
            .Provision(_bundledDirectory);

        result.RegisteredCount.Should().Be(1);
        result.CopiedCount.Should().Be(1);
        registrar.Values[BlueakaValueName]
            .Should().Be(Path.Combine(_userFontsDirectory, BlueakaFile));
    }

    [Fact]
    public void Provision_Missing_Bundled_Directory_Returns_Empty()
    {
        var registrar = new FakeRegistrar();

        var result = new BundledFontProvisioner(registrar, _userFontsDirectory)
            .Provision(Path.Combine(_workspace.Root, "missing"));

        result.Should().Be(new BundledFontProvisionResult(0, 0, 0));
        result.Changed.Should().BeFalse();
        registrar.NotifyCount.Should().Be(0);
        Directory.Exists(_userFontsDirectory).Should().BeFalse();
    }

    [Fact]
    public void Provision_Ignores_Unknown_Files()
    {
        AddBundledFont("JetBrainsMonoNerdFont-Regular.ttf", 32);
        AddBundledFont("Unknown.ttf", 32);
        var registrar = new FakeRegistrar();

        var result = new BundledFontProvisioner(registrar, _userFontsDirectory)
            .Provision(_bundledDirectory);

        result.BundledCount.Should().Be(1);
        File.Exists(Path.Combine(_userFontsDirectory, "Unknown.ttf")).Should().BeFalse();
        registrar.Values.Should().ContainSingle();
        registrar.Values.ContainsKey("JetBrainsMono NF (TrueType)").Should().BeTrue();
    }

    [Fact]
    public void KnownFonts_Include_Full_NerdFont_Family_And_FangXinShu()
    {
        var nerd = BundledFontProvisioner.KnownFonts
            .Where(font => font.FileName.StartsWith("JetBrainsMonoNerdFont-", StringComparison.Ordinal))
            .ToList();
        nerd.Should().HaveCount(16);
        nerd.Select(font => font.FileName).Should().Contain(
        [
            "JetBrainsMonoNerdFont-Thin.ttf",
            "JetBrainsMonoNerdFont-ExtraLight.ttf",
            "JetBrainsMonoNerdFont-Light.ttf",
            "JetBrainsMonoNerdFont-Regular.ttf",
            "JetBrainsMonoNerdFont-Medium.ttf",
            "JetBrainsMonoNerdFont-SemiBold.ttf",
            "JetBrainsMonoNerdFont-Bold.ttf",
            "JetBrainsMonoNerdFont-ExtraBold.ttf"
        ]);
        BundledFontProvisioner.KnownFonts.Select(font => font.FileName)
            .Should().Contain("ARFangXinShuH7GBK-HV.ttf");
    }

    [Fact]
    public void Real_App_Assets_Match_KnownFonts()
    {
        string? assetsDirectory = null;
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "src", "DesktopOps.App", "Assets", "Fonts");
            if (Directory.Exists(candidate))
            {
                assetsDirectory = candidate;
                break;
            }

            directory = directory.Parent;
        }

        assetsDirectory.Should().NotBeNull();
        var files = Directory.GetFiles(assetsDirectory!, "*.ttf")
            .Select(Path.GetFileName)
            .ToList();
        files.Should().BeEquivalentTo(
            BundledFontProvisioner.KnownFonts.Select(font => font.FileName));
    }
}
