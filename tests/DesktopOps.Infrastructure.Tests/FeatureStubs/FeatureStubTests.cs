using DesktopOps.Core.Cleanup;
using DesktopOps.Core.Software;
using DesktopOps.Infrastructure.Cleanup;
using DesktopOps.Infrastructure.Software;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.FeatureStubs;

public sealed class FeatureStubTests
{
    private static readonly string[] s_cleanupIds = ["temp"];
    [Fact]
    public async Task UnconfiguredSoftwareServices_DoNotPretendOrInstall()
    {
        var catalog = await new UnconfiguredSoftwareCatalogProvider().GetCatalogAsync();
        var result = await new UnconfiguredSoftwareInstallService().InstallAsync(
            new SoftwareInstallRequest("example", "manifest"));

        catalog.Available.Should().BeFalse();
        catalog.Items.Should().BeEmpty();
        catalog.Message.Should().NotBeNullOrWhiteSpace();
        result.Succeeded.Should().BeFalse();
        result.Message.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task UnconfiguredCleanupService_IsReadOnlyPlaceholderAndDefaultsToDryRun()
    {
        new CleanupRequest(Array.Empty<string>()).DryRun.Should().BeTrue();

        var service = new UnconfiguredSystemCleanupService();
        var scan = await service.ScanAsync();
        var execute = await service.ExecuteAsync(new CleanupRequest(s_cleanupIds));

        scan.Available.Should().BeFalse();
        scan.Items.Should().BeEmpty();
        execute.Succeeded.Should().BeFalse();
        execute.DryRun.Should().BeTrue();
        execute.Items.Should().BeEmpty();
    }
}
