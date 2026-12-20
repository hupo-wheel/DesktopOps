using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class DeploymentProgressStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-progress-" + Guid.NewGuid().ToString("N"));

    public DeploymentProgressStoreTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Defaults_Provide_HeartbeatFileName_And_Stages()
    {
        var progress = DeploymentProgressDefaults.CreateDefault();

        progress.HeartbeatRelativePath.Should().Be("progress.json");
        progress.Stages.Should().Contain(["preflight", "format", "apply-image", "done"]);
    }

    [Fact]
    public void TryWrite_And_TryLoad_RoundTrips()
    {
        var heartbeat = new DeploymentProgressHeartbeat(
            DeploymentProgressHeartbeat.HeartbeatKind,
            "deploy-1",
            "D09.apply-image",
            "应用 Windows 映像",
            "Executed",
            DateTimeOffset.Parse("2026-12-20T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

        var path = DeploymentProgressStore.TryWrite(_root, heartbeat);

        path.Should().Be(Path.Combine(_root, "progress.json"));
        var loaded = DeploymentProgressStore.TryLoad(_root, out var error);
        error.Should().BeNull();
        loaded.Should().Be(heartbeat);
    }

    [Fact]
    public void TryLoad_Missing_ReturnsNullWithoutError()
    {
        var loaded = DeploymentProgressStore.TryLoad(_root, out var error);

        loaded.Should().BeNull();
        error.Should().BeNull();
    }

    [Fact]
    public void TryLoad_CorruptJson_ReturnsNullWithError()
    {
        File.WriteAllText(Path.Combine(_root, "progress.json"), "{ broken");

        var loaded = DeploymentProgressStore.TryLoad(_root, out var error);

        loaded.Should().BeNull();
        error.Should().Contain("解析失败");
    }
}
