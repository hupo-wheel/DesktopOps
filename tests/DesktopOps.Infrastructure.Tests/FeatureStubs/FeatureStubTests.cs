using DesktopOps.Core.Software;
using DesktopOps.Infrastructure.Software;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.FeatureStubs;

public sealed class FeatureStubTests
{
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
}
