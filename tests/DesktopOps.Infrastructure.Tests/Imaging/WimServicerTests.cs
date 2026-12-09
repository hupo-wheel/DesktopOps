using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Imaging;
using DesktopOps.Infrastructure.Manifests.P4C;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Imaging;

public sealed class WimServicerTests
{
    [Fact]
    public void Unverified_Elevation_Is_Not_Evaluated()
    {
        var plan = WimServicer.Plan(new OfflineFeatureRequest(
            "NetFx3",
            ImageFileFormat.Wim,
            SourceAvailable: true,
            MountedImagePath: null,
            SourcePath: @"D:\sources\sxs"));

        plan.Outcome.Should().Be(DeployFeatureOutcome.NotEvaluated);
        plan.Message.Should().Contain("待提权复核");
        plan.CommandLine.Should().BeNull();
    }

    [Fact]
    public void Esd_Is_Skipped_As_Unsupported_Format()
    {
        var plan = WimServicer.Plan(new OfflineFeatureRequest(
            "NetFx3",
            ImageFileFormat.Esd,
            SourceAvailable: true,
            MountedImagePath: null,
            SourcePath: @"D:\sources\sxs",
            ElevationVerified: true));

        plan.Outcome.Should().Be(DeployFeatureOutcome.SkippedUnsupportedFormat);
        plan.Message.Should().Contain("跳过-映像格式不支持离线挂载");
        plan.Message.Should().Contain("不阻断部署");
        plan.CommandLine.Should().BeNull();
    }

    [Fact]
    public void Wim_Without_Sxs_Is_Skipped_Missing_Source()
    {
        var plan = WimServicer.Plan(new OfflineFeatureRequest(
            "NetFx3",
            ImageFileFormat.Wim,
            SourceAvailable: false,
            MountedImagePath: null,
            SourcePath: @"D:\sources\sxs",
            ElevationVerified: true));

        plan.Outcome.Should().Be(DeployFeatureOutcome.SkippedMissingSource);
        plan.Message.Should().Contain("缺源");
        plan.CommandLine.Should().BeNull();
    }

    [Fact]
    public void Wim_With_Sxs_Plans_Limited_Access_Command()
    {
        var plan = WimServicer.Plan(new OfflineFeatureRequest(
            "NetFx3",
            ImageFileFormat.Wim,
            SourceAvailable: true,
            MountedImagePath: @"C:\mount\image",
            SourcePath: @"D:\sources\sxs",
            ElevationVerified: true));

        plan.Outcome.Should().Be(DeployFeatureOutcome.WillApply);
        plan.CommandLine.Should()
            .Contain("/Enable-Feature")
            .And.Contain("/FeatureName:NetFx3")
            .And.Contain("/All")
            .And.Contain(@"/Source:D:\sources\sxs")
            .And.Contain("/LimitAccess")
            .And.NotContain("/Online");
    }

    [Fact]
    public void FeatureCatalog_Maps_Manifest_Items()
    {
        var items = FeatureCatalog.Plan(
            [new P4CFeatureItem { Name = "NetFx3", Source = "sxs" }],
            ImageFileFormat.Wim,
            sxsAvailable: true,
            mountedImagePath: null,
            sxsPath: @"D:\sources\sxs",
            elevationVerified: true);

        items.Should().ContainSingle();
        items[0].Name.Should().Be("NetFx3");
        items[0].Outcome.Should().Be(DeployFeatureOutcome.WillApply);
        items[0].CommandPreview.Should().Contain("/FeatureName:NetFx3");
        items[0].CommandPreview.Should().Contain("<MOUNT_DIR>");
    }
}
