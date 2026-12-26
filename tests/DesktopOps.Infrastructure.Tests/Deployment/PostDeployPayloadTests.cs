using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class PostDeployPayloadStagerTests
{
    private static string CreateAppSource(TestWorkspace workspace)
    {
        workspace.CreateFile(@"app\DesktopOps.App.exe", "exe");
        workspace.CreateFile(@"app\sub\DesktopOps.Core.dll", "dll");
        workspace.CreateFile(@"app\sub\nested\asset.json", "asset");
        workspace.CreateFile(@"app\publish\DesktopOps.App.exe", "publish-root");
        workspace.CreateFile(@"app\sub\publish\stale.dll", "publish-nested");
        workspace.CreateFile(@"app\logs\trace.txt", "log-dir");
        workspace.CreateFile(@"app\tmp\temp.txt", "tmp-dir");
        workspace.CreateFile(@"app\root.log", "log-file");
        workspace.CreateFile(@"app\sub\debug.log", "nested-log");
        return Path.Combine(workspace.Root, "app");
    }

    [Fact]
    public async Task StageAsync_Copies_App_Excluding_Publish_And_Logs_And_Writes_Snapshot()
    {
        using var workspace = new TestWorkspace();
        var source = CreateAppSource(workspace);
        var media = workspace.CreateDirectory("media");
        var stager = new PostDeployPayloadStager(_ => long.MaxValue);

        var result = await stager.StageAsync(source, media, ["software.a", "software.b", "software.a"], "1.2.3");

        result.Succeeded.Should().BeTrue(string.Join(";", result.Errors));
        result.AppTargetDirectory.Should().Be(Path.Combine(media, "DesktopOpsApp"));
        result.SnapshotPath.Should().Be(Path.Combine(media, "DesktopOpsPostDeploy", "post-deploy.json"));
        result.FileCount.Should().Be(3);
        result.Bytes.Should().Be("exe".Length + "dll".Length + "asset".Length);
        result.Errors.Should().BeEmpty();

        var target = result.AppTargetDirectory;
        File.Exists(Path.Combine(target, "DesktopOps.App.exe")).Should().BeTrue();
        File.Exists(Path.Combine(target, "sub", "DesktopOps.Core.dll")).Should().BeTrue();
        File.Exists(Path.Combine(target, "sub", "nested", "asset.json")).Should().BeTrue();
        Directory.Exists(Path.Combine(target, "publish")).Should().BeFalse();
        Directory.Exists(Path.Combine(target, "sub", "publish")).Should().BeFalse();
        Directory.Exists(Path.Combine(target, "logs")).Should().BeFalse();
        Directory.Exists(Path.Combine(target, "tmp")).Should().BeFalse();
        File.Exists(Path.Combine(target, "root.log")).Should().BeFalse();
        File.Exists(Path.Combine(target, "sub", "debug.log")).Should().BeFalse();

        var marker = new PostDeployMarkerStore(result.SnapshotPath).TryRead(out var error);
        error.Should().BeNull();
        marker.Should().NotBeNull();
        marker!.SelectedIds.Should().Equal("software.a", "software.b");
        marker.AppVersion.Should().Be("1.2.3");
        marker.Source.Should().Be("deploy");
    }

    [Fact]
    public async Task StageAsync_Empty_SelectedIds_Still_Copies_And_Writes_Snapshot()
    {
        using var workspace = new TestWorkspace();
        var source = CreateAppSource(workspace);
        var media = workspace.CreateDirectory("media");
        var stager = new PostDeployPayloadStager(_ => long.MaxValue);

        var result = await stager.StageAsync(source, media, []);

        result.Succeeded.Should().BeTrue(string.Join(";", result.Errors));
        File.Exists(Path.Combine(result.AppTargetDirectory, "DesktopOps.App.exe")).Should().BeTrue();
        var marker = new PostDeployMarkerStore(result.SnapshotPath).TryRead(out _);
        marker.Should().NotBeNull();
        marker!.SelectedIds.Should().BeEmpty();
        marker.AppVersion.Should().BeEmpty();
    }

    [Fact]
    public async Task StageAsync_Second_Run_Removes_Stale_Files_And_Updates_Snapshot()
    {
        using var workspace = new TestWorkspace();
        var source = CreateAppSource(workspace);
        var media = workspace.CreateDirectory("media");
        var stager = new PostDeployPayloadStager(_ => long.MaxValue);

        var first = await stager.StageAsync(source, media, ["old.id"]);
        first.Succeeded.Should().BeTrue();
        var stale = Path.Combine(first.AppTargetDirectory, "stale.txt");
        File.WriteAllText(stale, "stale");

        var second = await stager.StageAsync(source, media, ["new.id", "new.id"]);

        second.Succeeded.Should().BeTrue();
        File.Exists(stale).Should().BeFalse();
        File.Exists(Path.Combine(second.AppTargetDirectory, "DesktopOps.App.exe")).Should().BeTrue();
        var marker = new PostDeployMarkerStore(second.SnapshotPath).TryRead(out _);
        marker!.SelectedIds.Should().Equal("new.id");
    }

    [Fact]
    public async Task StageAsync_Insufficient_FreeSpace_Fails_Without_Copying()
    {
        using var workspace = new TestWorkspace();
        var source = CreateAppSource(workspace);
        var media = workspace.CreateDirectory("media");
        var stager = new PostDeployPayloadStager(_ => 128);

        var result = await stager.StageAsync(source, media, ["software.a"]);

        result.Succeeded.Should().BeFalse();
        result.Errors.Should().ContainSingle()
            .Which.Should().Contain("介质盘可用空间不足").And.Contain("128");
        Directory.Exists(result.AppTargetDirectory).Should().BeFalse();
        File.Exists(result.SnapshotPath).Should().BeFalse();
        result.FileCount.Should().Be(0);
    }

    [Fact]
    public async Task StageAsync_Missing_Source_Directory_Fails()
    {
        using var workspace = new TestWorkspace();
        var media = workspace.CreateDirectory("media");
        var stager = new PostDeployPayloadStager(_ => long.MaxValue);

        var result = await stager.StageAsync(Path.Combine(workspace.Root, "absent"), media, ["software.a"]);

        result.Succeeded.Should().BeFalse();
        result.Errors.Should().NotBeEmpty();
        Directory.Exists(result.AppTargetDirectory).Should().BeFalse();
    }

    [Fact]
    public async Task StageAsync_Source_Without_Exe_Fails()
    {
        using var workspace = new TestWorkspace();
        var source = workspace.CreateDirectory("app");
        File.WriteAllText(Path.Combine(source, "readme.txt"), "no exe");
        var media = workspace.CreateDirectory("media");
        var stager = new PostDeployPayloadStager(_ => long.MaxValue);

        var result = await stager.StageAsync(source, media, []);

        result.Succeeded.Should().BeFalse();
        result.Errors.Should().ContainSingle().Which.Should().Contain("DesktopOps.App.exe");
        Directory.Exists(result.AppTargetDirectory).Should().BeFalse();
    }
}

public sealed class PostDeployPayloadInstallerTests
{
    private static string CreateMediaWithPayload(TestWorkspace workspace)
    {
        workspace.CreateFile(@"media\DesktopOpsApp\DesktopOps.App.exe", "exe");
        workspace.CreateFile(@"media\DesktopOpsApp\sub\DesktopOps.Core.dll", "dll");
        workspace.CreateFile(@"media\DesktopOpsPostDeploy\post-deploy.json", "{\"selectedIds\":[\"a\"]}");
        return Path.Combine(workspace.Root, "media");
    }

    [Fact]
    public void TryInstall_Copies_App_To_ProgramFiles_And_Writes_Marker()
    {
        using var workspace = new TestWorkspace();
        var media = CreateMediaWithPayload(workspace);
        var windowsDrive = Path.Combine(workspace.Root, "win");

        var result = PostDeployPayloadInstaller.TryInstall(media, windowsDrive);

        result.Enabled.Should().BeTrue();
        result.Succeeded.Should().BeTrue(result.Message);
        var expectedApp = Path.Combine(windowsDrive, "Program Files", "DesktopOps");
        var expectedMarker = Path.Combine(windowsDrive, "ProgramData", "DesktopOps", "post-deploy.json");
        result.AppTargetDirectory.Should().Be(expectedApp);
        result.MarkerTargetPath.Should().Be(expectedMarker);
        File.Exists(Path.Combine(expectedApp, "DesktopOps.App.exe")).Should().BeTrue();
        File.Exists(Path.Combine(expectedApp, "sub", "DesktopOps.Core.dll")).Should().BeTrue();
        File.Exists(expectedMarker).Should().BeTrue();
        File.ReadAllText(expectedMarker).Should().Be("{\"selectedIds\":[\"a\"]}");
    }

    [Fact]
    public void TryInstall_Without_Payload_Disables_And_Succeeds()
    {
        using var workspace = new TestWorkspace();
        var media = workspace.CreateDirectory("media");
        var windowsDrive = Path.Combine(workspace.Root, "win");

        var result = PostDeployPayloadInstaller.TryInstall(media, windowsDrive);

        result.Enabled.Should().BeFalse();
        result.Succeeded.Should().BeTrue();
        result.Message.Should().Be(PostDeployPayloadInstaller.DisabledMessage);
        result.AppTargetDirectory.Should().Be(Path.Combine(windowsDrive, "Program Files", "DesktopOps"));
        result.MarkerTargetPath.Should().Be(Path.Combine(windowsDrive, "ProgramData", "DesktopOps", "post-deploy.json"));
        PostDeployPayloadInstaller.HasPayload(media).Should().BeFalse();
        Directory.Exists(result.AppTargetDirectory).Should().BeFalse();
    }

    [Fact]
    public void TryInstall_Missing_Snapshot_Fails()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateFile(@"media\DesktopOpsApp\DesktopOps.App.exe", "exe");
        var media = Path.Combine(workspace.Root, "media");
        var windowsDrive = Path.Combine(workspace.Root, "win");

        var result = PostDeployPayloadInstaller.TryInstall(media, windowsDrive);

        result.Enabled.Should().BeTrue();
        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("快照");
        Directory.Exists(result.AppTargetDirectory).Should().BeFalse();
    }

    [Fact]
    public void TryInstall_DryRun_Writes_Nothing()
    {
        using var workspace = new TestWorkspace();
        var media = CreateMediaWithPayload(workspace);
        var windowsDrive = Path.Combine(workspace.Root, "win");

        var result = PostDeployPayloadInstaller.TryInstall(media, windowsDrive, dryRun: true);

        result.Enabled.Should().BeTrue();
        result.Succeeded.Should().BeTrue();
        result.Message.Should().Contain("dry-run");
        Directory.Exists(windowsDrive).Should().BeFalse();
    }

    [Fact]
    public void TryInstall_Removes_Stale_Target_Files()
    {
        using var workspace = new TestWorkspace();
        var media = CreateMediaWithPayload(workspace);
        var windowsDrive = Path.Combine(workspace.Root, "win");
        var stale = Path.Combine(windowsDrive, "Program Files", "DesktopOps", "stale.dll");
        workspace.CreateFile(@"win\Program Files\DesktopOps\stale.dll", "stale");

        var result = PostDeployPayloadInstaller.TryInstall(media, windowsDrive);

        result.Succeeded.Should().BeTrue(result.Message);
        File.Exists(stale).Should().BeFalse();
        File.Exists(Path.Combine(result.AppTargetDirectory, "DesktopOps.App.exe")).Should().BeTrue();
    }

    [Fact]
    public async Task StageAsync_Then_TryInstall_RoundTrips_App_And_Snapshot_From_Temp_Media()
    {
        using var workspace = new TestWorkspace();
        workspace.CreateFile(@"app\DesktopOps.App.exe", "exe");
        workspace.CreateFile(@"app\manifests\software\catalog.yaml", "kind: software.catalog");
        workspace.CreateFile(@"app\publish\old.txt", "skip");
        var source = Path.Combine(workspace.Root, "app");
        var media = workspace.CreateDirectory("media");
        var windowsDrive = Path.Combine(workspace.Root, "win");
        var stager = new PostDeployPayloadStager(_ => long.MaxValue);

        var stage = await stager.StageAsync(source, media, ["software.a"], "1.2.3");
        stage.Succeeded.Should().BeTrue(string.Join(";", stage.Errors));

        var install = PostDeployPayloadInstaller.TryInstall(media, windowsDrive);

        install.Enabled.Should().BeTrue();
        install.Succeeded.Should().BeTrue(install.Message);
        File.Exists(Path.Combine(install.AppTargetDirectory, "DesktopOps.App.exe")).Should().BeTrue();
        File.Exists(Path.Combine(install.AppTargetDirectory, "manifests", "software", "catalog.yaml")).Should().BeTrue();
        File.Exists(Path.Combine(install.AppTargetDirectory, "publish", "old.txt")).Should().BeFalse();
        var marker = new PostDeployMarkerStore(install.MarkerTargetPath).TryRead(out var error);
        error.Should().BeNull();
        marker.Should().NotBeNull();
        marker!.SelectedIds.Should().Equal("software.a");
        marker.AppVersion.Should().Be("1.2.3");
    }
}
