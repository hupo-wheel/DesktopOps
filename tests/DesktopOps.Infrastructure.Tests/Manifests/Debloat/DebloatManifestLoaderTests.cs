using DesktopOps.Infrastructure.Manifests.Debloat;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Manifests.Debloat;

public sealed class DebloatManifestLoaderTests
{
    [Fact]
    public void Load_RepositoryManifests_Succeeds()
    {
        var set = DebloatManifestLoader.Load(FindManifestRoot());

        set.AppxSelection.Protected.Should().BeEquivalentTo(
            "Microsoft.WindowsStore",
            "Microsoft.StorePurchaseApp",
            "Microsoft.DesktopAppInstaller",
            "Microsoft.MicrosoftEdge.Stable",
            "Microsoft.Windows.Photos",
            "Microsoft.WindowsCalculator",
            "Microsoft.WindowsNotepad",
            "Microsoft.ScreenSketch",
            "Microsoft.Paint",
            "Microsoft.MSPaint",
            "Microsoft.WindowsTerminal",
            "Microsoft.WindowsTerminalPreview");
        set.AppxSelection.Packages.Should().HaveCount(48);
        set.AppxSelection.Packages.Count(package => package.Remove == true).Should().Be(36);
        set.AppxSelection.Packages
            .Where(package => package.Remove == true)
            .Should().OnlyContain(package => !string.IsNullOrWhiteSpace(package.Group));
        set.Optimizations.DefenderPolicy!.Enabled.Should().BeTrue();
        set.Optimizations.DefenderPolicy.Policies.Should().HaveCount(5);
        set.Optimizations.DefenderPolicy.Services.Should().HaveCount(6);
        set.Optimizations.RegistryValues.Should().HaveCount(4);
        set.Optimizations.RegistryValues.Should().OnlyContain(item => !string.IsNullOrWhiteSpace(item.Group));
        set.Optimizations.ScheduledTasks.Should().HaveCount(4);
        set.Optimizations.ScheduledTasks.Should().OnlyContain(task => !string.IsNullOrWhiteSpace(task.Group));
    }

    [Fact]
    public void Load_MissingFile_Throws()
    {
        using var workspace = CopyManifests();
        File.Delete(Path.Combine(workspace.Root, "appx-selection.yaml"));

        var act = () => DebloatManifestLoader.Load(workspace.Root);

        act.Should().Throw<DebloatManifestException>().WithMessage("*appx-selection.yaml*");
    }

    [Fact]
    public void Load_UnknownField_Throws()
    {
        using var workspace = CopyManifests();
        File.AppendAllText(
            Path.Combine(workspace.Root, "optimizations.yaml"),
            "unexpectedField: 1" + Environment.NewLine);

        var act = () => DebloatManifestLoader.Load(workspace.Root);

        act.Should().Throw<DebloatManifestException>();
    }

    [Fact]
    public void Load_BadKind_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "appx-selection.yaml");
        File.WriteAllText(path, File.ReadAllText(path).Replace("kind: debloat.appx", "kind: debloat.other"));

        var act = () => DebloatManifestLoader.Load(workspace.Root);

        act.Should().Throw<DebloatManifestException>().WithMessage("*kind*");
    }

    [Fact]
    public void Load_DuplicatePackage_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "appx-selection.yaml");
        File.AppendAllText(
            path,
            "  - name: Microsoft.BingWeather" + Environment.NewLine +
            "    remove: true" + Environment.NewLine);

        var act = () => DebloatManifestLoader.Load(workspace.Root);

        act.Should().Throw<DebloatManifestException>().WithMessage("*重复*");
    }

    [Fact]
    public void Load_ProtectedRemoveConflict_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "appx-selection.yaml");
        File.WriteAllText(
            path,
            File.ReadAllText(path).Replace(
                "  - name: Microsoft.WindowsStore" + Environment.NewLine + "    remove: false",
                "  - name: Microsoft.WindowsStore" + Environment.NewLine + "    remove: true"));

        var act = () => DebloatManifestLoader.Load(workspace.Root);

        act.Should().Throw<DebloatManifestException>().WithMessage("*protected*");
    }

    [Fact]
    public void Load_MissingRemoveFlag_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "appx-selection.yaml");
        File.AppendAllText(
            path,
            "  - name: Microsoft.Fake.Package" + Environment.NewLine);

        var act = () => DebloatManifestLoader.Load(workspace.Root);

        act.Should().Throw<DebloatManifestException>().WithMessage("*remove*");
    }

    [Fact]
    public void Load_BadHive_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "optimizations.yaml");
        File.WriteAllText(path, File.ReadAllText(path).Replace("hive: HKLM", "hive: HKXX"));

        var act = () => DebloatManifestLoader.Load(workspace.Root);

        act.Should().Throw<DebloatManifestException>();
    }

    [Fact]
    public void Load_BadStartup_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "optimizations.yaml");
        File.WriteAllText(path, File.ReadAllText(path).Replace("startup: disabled", "startup: automatic"));

        var act = () => DebloatManifestLoader.Load(workspace.Root);

        act.Should().Throw<DebloatManifestException>().WithMessage("*startup*");
    }

    [Fact]
    public void Load_BadTaskPath_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "optimizations.yaml");
        File.AppendAllText(
            path,
            "  - id: bad-task" + Environment.NewLine +
            "    path: Microsoft\\Windows\\Foo" + Environment.NewLine +
            "    action: disable" + Environment.NewLine);

        var act = () => DebloatManifestLoader.Load(workspace.Root);

        act.Should().Throw<DebloatManifestException>().WithMessage("*path*");
    }

    [Fact]
    public void Load_NonNumericDword_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "optimizations.yaml");
        File.WriteAllText(path, File.ReadAllText(path).Replace("value: '1'", "value: 'abc'"));

        var act = () => DebloatManifestLoader.Load(workspace.Root);

        act.Should().Throw<DebloatManifestException>().WithMessage("*数值*");
    }

    [Fact]
    public void Load_SecHealthUiNotKeep_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "optimizations.yaml");
        File.WriteAllText(path, File.ReadAllText(path).Replace("secHealthUi: keep", "secHealthUi: remove"));

        var act = () => DebloatManifestLoader.Load(workspace.Root);

        act.Should().Throw<DebloatManifestException>().WithMessage("*secHealthUi*");
    }

    [Fact]
    public void Load_RemovePackageWithoutGroup_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "appx-selection.yaml");
        File.WriteAllText(
            path,
            File.ReadAllText(path).Replace(
                "  - name: Microsoft.BingWeather" + Environment.NewLine +
                "    displayName: 天气" + Environment.NewLine +
                "    remove: true" + Environment.NewLine +
                "    group: 资讯与广告",
                "  - name: Microsoft.BingWeather" + Environment.NewLine +
                "    displayName: 天气" + Environment.NewLine +
                "    remove: true"));
        var act = () => DebloatManifestLoader.Load(workspace.Root);

        act.Should().Throw<DebloatManifestException>().WithMessage("*group*");
    }

    [Fact]
    public void Load_RemovePackageWithoutDisplayName_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "appx-selection.yaml");
        File.WriteAllText(
            path,
            File.ReadAllText(path).Replace(
                "    displayName: 天气" + Environment.NewLine,
                string.Empty));
        var act = () => DebloatManifestLoader.Load(workspace.Root);

        act.Should().Throw<DebloatManifestException>().WithMessage("*displayName*");
    }

    [Fact]
    public void Load_RegistryItemWithoutGroup_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "optimizations.yaml");
        File.WriteAllText(
            path,
            File.ReadAllText(path).Replace(
                "    name: DisableWebSearch" + Environment.NewLine +
                "    type: REG_DWORD" + Environment.NewLine +
                "    value: '1'" + Environment.NewLine +
                "    group: 搜索与联机内容",
                "    name: DisableWebSearch" + Environment.NewLine +
                "    type: REG_DWORD" + Environment.NewLine +
                "    value: '1'"));
        var act = () => DebloatManifestLoader.Load(workspace.Root);

        act.Should().Throw<DebloatManifestException>().WithMessage("*group*");
    }

    private static TestWorkspace CopyManifests()
    {
        var source = FindManifestRoot();
        var workspace = new TestWorkspace();
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(workspace.Root, relative);
            var directory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.Copy(file, target);
        }

        return workspace;
    }

    private static string FindManifestRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "debloat");
            if (File.Exists(Path.Combine(candidate, "appx-selection.yaml")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/debloat 目录。");
    }
}
