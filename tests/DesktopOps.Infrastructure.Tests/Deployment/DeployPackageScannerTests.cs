using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class DeployPackageScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-scan-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Scan_MissingDirectory_ReturnsEmpty()
    {
        var packages = DeployPackageScanner.Scan(Path.Combine(_root, "absent"));

        packages.Should().BeEmpty();
    }

    [Fact]
    public void Scan_OrdersByPlanIdDescending()
    {
        CreatePackage("20261201-080000");
        CreatePackage("20261203-120000");
        CreatePackage("20261202-100000");

        var packages = DeployPackageScanner.Scan(_root);

        packages.Select(package => package.PlanId).Should().ContainInOrder(
            "20261203-120000",
            "20261202-100000",
            "20261201-080000");
    }

    [Fact]
    public void Scan_DetectsKnownFiles()
    {
        var full = CreatePackage("20261203-120000");
        File.WriteAllText(Path.Combine(full, "unattend.xml"), "<unattend />");
        File.WriteAllText(Path.Combine(full, "generation-report.json"), "{}");
        var optimization = Path.Combine(full, "optimization");
        Directory.CreateDirectory(optimization);
        File.WriteAllText(Path.Combine(optimization, "defender-policy-disable.ps1"), "# a");
        File.WriteAllText(Path.Combine(optimization, "registry-values.ps1"), "# b");
        CreatePackage("20261202-100000");

        var packages = DeployPackageScanner.Scan(_root);

        var newest = packages[0];
        newest.HasUnattendXml.Should().BeTrue();
        newest.HasGenerationReport.Should().BeTrue();
        newest.OptimizationScriptCount.Should().Be(2);
        newest.DirectoryPath.Should().Be(full);
        packages[1].HasUnattendXml.Should().BeFalse();
        packages[1].OptimizationScriptCount.Should().Be(0);
    }

    [Fact]
    public void Scan_IgnoresPlainFiles()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "readme.txt"), "x");

        DeployPackageScanner.Scan(_root).Should().BeEmpty();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string CreatePackage(string planId)
    {
        var directory = Path.Combine(_root, planId);
        Directory.CreateDirectory(directory);
        return directory;
    }
}
