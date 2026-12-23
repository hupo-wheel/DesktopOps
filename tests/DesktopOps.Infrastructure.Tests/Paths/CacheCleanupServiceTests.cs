using DesktopOps.Infrastructure.Paths;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Paths;

public sealed class CacheCleanupServiceTests
{
    [Fact]
    public void Clear_Deletes_Image_And_Probe_Cache_Under_Cache_Root()
    {
        using var workspace = new TestWorkspace();
        var cacheRoot = workspace.CreateDirectory(Path.Combine("cache", "images"));
        workspace.CreateFile(Path.Combine("cache", "images", "objects", "abc", "install.wim"), "0123456789");
        workspace.CreateFile(Path.Combine("cache", "images", "appx-probe", "probe.json"), "{}");
        workspace.CreateFile(Path.Combine("cache", "keep.txt"), "user data");
        workspace.CreateFile(Path.Combine("other.txt"), "outside");

        var result = CacheCleanupService.Clear(cacheRoot);

        result.Succeeded.Should().BeTrue();
        result.FilesDeleted.Should().Be(2);
        result.BytesFreed.Should().Be(12);
        Directory.Exists(cacheRoot).Should().BeFalse();
        File.Exists(Path.Combine(workspace.Root, "cache", "keep.txt")).Should().BeTrue();
        File.Exists(Path.Combine(workspace.Root, "other.txt")).Should().BeTrue();
    }

    [Fact]
    public void Clear_Is_Idempotent_When_Cache_Directory_Does_Not_Exist()
    {
        using var workspace = new TestWorkspace();
        var cacheRoot = Path.Combine(workspace.Root, "cache", "images");

        var result = CacheCleanupService.Clear(cacheRoot);

        result.Succeeded.Should().BeTrue();
        result.FilesDeleted.Should().Be(0);
        result.BytesFreed.Should().Be(0);
    }

    [Fact]
    public void Clear_Refuses_Directory_That_Is_Not_Standard_Cache_Layout()
    {
        using var workspace = new TestWorkspace();
        var target = workspace.CreateDirectory("user-files");
        workspace.CreateFile(Path.Combine("user-files", "important.iso"), "keep");

        var result = CacheCleanupService.Clear(target);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().Contain("拒绝清理");
        File.Exists(Path.Combine(target, "important.iso")).Should().BeTrue();
    }

    [Fact]
    public void Clear_Refuses_Drive_Root_And_Empty_Path()
    {
        var root = Path.GetPathRoot(Path.GetTempPath());
        CacheCleanupService.Clear("").Succeeded.Should().BeFalse();
        if (!string.IsNullOrEmpty(root))
        {
            CacheCleanupService.Clear(root).Succeeded.Should().BeFalse();
        }
    }
}
