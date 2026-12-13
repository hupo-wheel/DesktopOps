using DesktopOps.Infrastructure.Manifests.P4C;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Manifests.P4C;

public sealed class P4CDriverManifestLoaderTests
{
    [Fact]
    public void Loads_Repository_Manifest()
    {
        var manifest = P4CDriverManifestLoader.LoadOptional(FindManifestRoot());

        manifest.Should().NotBeNull();
        manifest!.SchemaVersion.Should().Be(1);
        manifest.Kind.Should().Be("p4c.drivers");
        manifest.Metadata!.RequiresApproval.Should().BeTrue();
        manifest.Directories.Should().HaveCount(2).And.OnlyContain(item => !item.Enabled);
        manifest.Packages.Should().ContainSingle().Which.Id.Should().Be("sample-win7-nvme-package");
        manifest.Packages[0].Enabled.Should().BeFalse();
    }

    [Fact]
    public void LoadOptional_Returns_Null_When_Absent()
    {
        using var workspace = new TestWorkspace();
        var root = workspace.CreateDirectory("p4c");

        var manifest = P4CDriverManifestLoader.LoadOptional(root);

        manifest.Should().BeNull();
    }

    [Fact]
    public void Load_Rejects_Missing_File()
    {
        using var workspace = new TestWorkspace();

        var act = () => P4CDriverManifestLoader.Load(Path.Combine(workspace.Root, "drivers.yaml"));

        act.Should().Throw<P4CManifestException>().WithMessage("*缺失*");
    }

    [Fact]
    public void Rejects_Duplicate_Id()
    {
        var act = () => P4CDriverManifestLoader.Load(WriteManifest(
            """
            schemaVersion: 1
            kind: p4c.drivers
            metadata:
              id: drivers
              requiresApproval: true
            directories:
              - id: dup
                enabled: false
                path: 'D:\\Drivers\\a'
            packages:
              - id: dup
                enabled: false
                path: 'D:\\Packages\\KB.msu'
            """));

        act.Should().Throw<P4CManifestException>().WithMessage("*重复*dup*");
    }

    [Fact]
    public void Rejects_Relative_Path()
    {
        var act = () => P4CDriverManifestLoader.Load(WriteManifest(
            """
            schemaVersion: 1
            kind: p4c.drivers
            metadata:
              id: drivers
              requiresApproval: true
            directories:
              - id: relative
                enabled: false
                path: 'drivers\\a'
            """));

        act.Should().Throw<P4CManifestException>().WithMessage("*绝对路径*");
    }

    [Fact]
    public void Rejects_Unsupported_Package_Extension()
    {
        var act = () => P4CDriverManifestLoader.Load(WriteManifest(
            """
            schemaVersion: 1
            kind: p4c.drivers
            metadata:
              id: drivers
              requiresApproval: true
            packages:
              - id: bad-package
                enabled: false
                path: 'D:\\Packages\\setup.exe'
            """));

        act.Should().Throw<P4CManifestException>().WithMessage("*.msu*.cab*");
    }

    [Fact]
    public void Rejects_Approval_Disabled()
    {
        var act = () => P4CDriverManifestLoader.Load(WriteManifest(
            """
            schemaVersion: 1
            kind: p4c.drivers
            metadata:
              id: drivers
              requiresApproval: false
            """));

        act.Should().Throw<P4CManifestException>().WithMessage("*requiresApproval*");
    }

    private static string WriteManifest(string yaml)
    {
        var path = Path.Combine(Path.GetTempPath(), "DesktopOps.Tests", Guid.NewGuid().ToString("N") + ".yaml");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, yaml);
        return path;
    }

    private static string FindManifestRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "p4c");
            if (File.Exists(Path.Combine(candidate, P4CDriverManifestLoader.FileName)))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/p4c 目录。");
    }
}
