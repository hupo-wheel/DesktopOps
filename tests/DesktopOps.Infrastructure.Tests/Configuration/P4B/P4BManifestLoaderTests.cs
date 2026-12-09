using DesktopOps.Infrastructure.Manifests.P4B;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Configuration.P4B;

public sealed class P4BManifestLoaderTests
{
    [Fact]
    public void Load_RepositoryManifests_Succeeds()
    {
        var set = P4BManifestLoader.Load(FindManifestRoot());

        set.Profiles.Profiles.Should().HaveCount(3);
        set.SecurityBaseline.SystemAccess!.MinimumPasswordLength.Should().Be(12);
        set.Region.SystemLocale.Should().Be("zh-CN");
        set.Time.Timezone.Should().Be("China Standard Time");
        set.ShellLayout.Win10XmlAsset.Should().NotBeNull();
        set.ShellLayout.Win10XmlAsset!.Sha256.Should().HaveLength(64);
        set.DefaultApps.XmlAsset.Should().NotBeNull();
    }

    [Fact]
    public void Load_MissingFile_Throws()
    {
        using var workspace = CopyManifests();
        File.Delete(Path.Combine(workspace.Root, "region.yaml"));

        var act = () => P4BManifestLoader.Load(workspace.Root);

        act.Should().Throw<P4BManifestException>().WithMessage("*region.yaml*");
    }

    [Fact]
    public void Load_UnknownField_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "time.yaml");
        File.AppendAllText(path, "unexpectedField: 1" + Environment.NewLine);

        var act = () => P4BManifestLoader.Load(workspace.Root);

        act.Should().Throw<P4BManifestException>();
    }

    [Fact]
    public void Load_DuplicateStep_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "profiles.yaml");
        var text = File.ReadAllText(path);
        File.WriteAllText(path, text.Replace("      - B01-backup-state", "      - B00-audit-pre"));

        var act = () => P4BManifestLoader.Load(workspace.Root);

        act.Should().Throw<P4BManifestException>().WithMessage("*重复*");
    }

    [Fact]
    public void Load_BadSha256_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "software.yaml");
        var text = File.ReadAllText(path);
        File.WriteAllText(path, text.Replace(
            "0000000000000000000000000000000000000000000000000000000000000000",
            "not-a-sha"));

        var act = () => P4BManifestLoader.Load(workspace.Root);

        act.Should().Throw<P4BManifestException>().WithMessage("*sha256*");
    }

    [Fact]
    public void Load_MissingAsset_Throws()
    {
        using var workspace = CopyManifests();
        File.Delete(Path.Combine(workspace.Root, "assets", "layout10.xml"));

        var act = () => P4BManifestLoader.Load(workspace.Root);

        act.Should().Throw<P4BManifestException>().WithMessage("*layout10.xml*");
    }

    [Fact]
    public void Load_NonHttpsUrl_Throws()
    {
        using var workspace = CopyManifests();
        var path = Path.Combine(workspace.Root, "software.yaml");
        var text = File.ReadAllText(path);
        File.WriteAllText(path, text.Replace("type: local", "type: http")
            .Replace(
                @"path: 'C:\ProgramData\DesktopOps\staging\sample.msi'",
                "url: 'http://example.com/sample.msi'"));

        var act = () => P4BManifestLoader.Load(workspace.Root);

        act.Should().Throw<P4BManifestException>();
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

    internal static string FindManifestRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "p4b");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/p4b 目录。");
    }
}
