using DesktopOps.Infrastructure.Manifests.P4C;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Manifests.P4C;

public sealed class P4CManifestLoaderTests
{
    [Fact]
    public void Loads_Repository_Manifests()
    {
        var set = P4CManifestLoader.Load(FindManifestRoot());

        set.Deploy.Mode!.Default.Should().Be("R");
        set.Deploy.Mode.Allowed.Should().Equal("R");
        set.Deploy.Image!.AllowEsdConvert.Should().BeFalse();
        set.Deploy.Image.WimRelativePath.Should().Be("sources/install.wim");
        set.Deploy.Cache!.DirectoryName.Should().Be("wimcache");
        set.Deploy.Confirm!.BcdOverwriteToken.Should().Be("BCD-OVERWRITE-OK");
        set.Deploy.Confirm.RTokenExpected.Should().Be("DEPLOY-R-0-3-WINDOWS-63");
        set.Deploy.Stage!.ShareUnc.Should().Be(@"\\172.16.20.1\VM_Share");
        set.Deploy.Stage.ShareLetter.Should().Be("Z:");
        set.Deploy.Stage.WindowsLetter.Should().Be("W:");
        set.Deploy.Stage.EspLetter.Should().Be("S:");
        set.Deploy.Stage.WindowsLabel.Should().Be("WINDOWS");
        set.Deploy.Stage.Discriminator.Should().Be("WINDOWS");
        set.Deploy.Stage.Index.Should().Be(6);
        set.Deploy.Stage.Target!.Disk.Should().Be(0);
        set.Deploy.Stage.Target.WindowsPartition.Should().Be(3);
        set.Deploy.Stage.Target.EspPartition.Should().Be(1);
        set.Deploy.Stage.Target.WindowsSizeGb.Should().Be(63);
        set.Deploy.Stage.Media!.FileName.Should().Be(
            "zh-cn_windows_10_consumer_editions_version_22h2_updated_oct_2025_x64_dvd_38efd00d.iso");
        set.Deploy.Stage.Media.Sha256.Should().Be("d9b1afe76231e3bf3c7e067864cddcee669085fa2fd8396cbb6154b11e0a2d3f");
        set.Deploy.Stage.Media.SizeBytes.Should().Be(7168839680L);
        set.Features.Features.Should().ContainSingle().Which.Name.Should().Be("NetFx3");
        set.Features.Features[0].AllowOnline.Should().BeFalse();
        set.Features.Features[0].BlockOnMissing.Should().BeFalse();
    }

    [Fact]
    public void Rejects_RToken_Expected_Mismatch()
    {
        using var workspace = new TestWorkspace();
        var root = CopyManifests(workspace);
        var deployPath = Path.Combine(root, "deploy.yaml");
        File.WriteAllText(
            deployPath,
            File.ReadAllText(deployPath).Replace(
                "rTokenExpected: DEPLOY-R-0-3-WINDOWS-63",
                "rTokenExpected: DEPLOY-R-0-4-WINDOWS-63",
                StringComparison.Ordinal));

        var act = () => P4CManifestLoader.Load(root);

        act.Should().Throw<P4CManifestException>().WithMessage("*rTokenExpected*DEPLOY-R-0-3-WINDOWS-63*");
    }

    [Fact]
    public void Rejects_Invalid_Media_Sha256()
    {
        using var workspace = new TestWorkspace();
        var root = CopyManifests(workspace);
        var deployPath = Path.Combine(root, "deploy.yaml");
        File.WriteAllText(
            deployPath,
            File.ReadAllText(deployPath).Replace(
                "sha256: d9b1afe76231e3bf3c7e067864cddcee669085fa2fd8396cbb6154b11e0a2d3f",
                "sha256: not-a-hash",
                StringComparison.Ordinal));

        var act = () => P4CManifestLoader.Load(root);

        act.Should().Throw<P4CManifestException>().WithMessage("*sha256*");
    }

    [Fact]
    public void Rejects_Esd_Convert_Enabled()
    {
        using var workspace = new TestWorkspace();
        var root = CopyManifests(workspace);
        var deployPath = Path.Combine(root, "deploy.yaml");
        File.WriteAllText(
            deployPath,
            File.ReadAllText(deployPath).Replace(
                "allowEsdConvert: false",
                "allowEsdConvert: true",
                StringComparison.Ordinal));

        var act = () => P4CManifestLoader.Load(root);

        act.Should().Throw<P4CManifestException>().WithMessage("*allowEsdConvert*");
    }

    [Fact]
    public void Rejects_Online_Feature()
    {
        using var workspace = new TestWorkspace();
        var root = CopyManifests(workspace);
        var featuresPath = Path.Combine(root, "features.yaml");
        File.WriteAllText(
            featuresPath,
            File.ReadAllText(featuresPath).Replace(
                "allowOnline: false",
                "allowOnline: true",
                StringComparison.Ordinal));

        var act = () => P4CManifestLoader.Load(root);

        act.Should().Throw<P4CManifestException>().WithMessage("*allowOnline*");
    }

    [Fact]
    public void Missing_Features_File_Is_Rejected()
    {
        using var workspace = new TestWorkspace();
        var root = workspace.CreateDirectory("p4c");
        File.Copy(Path.Combine(FindManifestRoot(), "deploy.yaml"), Path.Combine(root, "deploy.yaml"));

        var act = () => P4CManifestLoader.Load(root);

        act.Should().Throw<P4CManifestException>().WithMessage("*features.yaml*");
    }

    [Fact]
    public void Missing_Directory_Is_Rejected()
    {
        using var workspace = new TestWorkspace();

        var act = () => P4CManifestLoader.Load(Path.Combine(workspace.Root, "absent"));

        act.Should().Throw<P4CManifestException>().WithMessage("*清单目录不存在*");
    }

    private static string CopyManifests(TestWorkspace workspace)
    {
        var source = FindManifestRoot();
        var target = workspace.CreateDirectory("p4c");
        File.Copy(Path.Combine(source, "deploy.yaml"), Path.Combine(target, "deploy.yaml"));
        File.Copy(Path.Combine(source, "features.yaml"), Path.Combine(target, "features.yaml"));
        return target;
    }

    private static string FindManifestRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "p4c");
            if (File.Exists(Path.Combine(candidate, "deploy.yaml")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/p4c 目录。");
    }
}
