using DesktopOps.Infrastructure.Cleanup;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Cleanup;

public sealed class CleanupFileEngineTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-cleanup-tests",
        Guid.NewGuid().ToString("N"));

    public CleanupFileEngineTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void FolderContents_Measure_And_Delete_Respects_Include_Exclude_And_Recursion()
    {
        var target = Path.Combine(_root, "target");
        Directory.CreateDirectory(Path.Combine(target, "sub"));
        File.WriteAllBytes(Path.Combine(target, "a.txt"), new byte[5]);
        File.WriteAllBytes(Path.Combine(target, "sub", "b.log"), new byte[7]);
        File.WriteAllBytes(Path.Combine(target, "sub", "keep.tmp"), new byte[3]);
        File.WriteAllBytes(Path.Combine(target, "skip.log"), new byte[11]);
        var rules = new CleanupFolderRules(["*.txt", "*.log"], ["skip.log"], Recurse: true, MinAgeHours: 0);
        var now = DateTime.UtcNow;

        var measured = CleanupFileEngine.MeasureFolderContents(target, rules, now);
        measured.Should().Be(new CleanupFileStats(12, 2));

        var outcome = CleanupFileEngine.DeleteFolderContents(target, rules, now);
        outcome.Succeeded.Should().BeTrue();
        outcome.DeletedFiles.Should().Be(2);
        outcome.FreedBytes.Should().Be(12);
        outcome.SkippedFiles.Should().Be(0);
        Directory.Exists(target).Should().BeTrue();
        File.Exists(Path.Combine(target, "a.txt")).Should().BeFalse();
        File.Exists(Path.Combine(target, "sub", "b.log")).Should().BeFalse();
        File.Exists(Path.Combine(target, "sub", "keep.tmp")).Should().BeTrue();
        File.Exists(Path.Combine(target, "skip.log")).Should().BeTrue();

        var second = CleanupFileEngine.DeleteFolderContents(target, CleanupFolderRules.All(recurse: true), now);
        second.Succeeded.Should().BeTrue();
        second.DeletedFiles.Should().Be(2);
        second.FreedBytes.Should().Be(14);
        Directory.Exists(Path.Combine(target, "sub")).Should().BeFalse("删除全部文件后空目录应被清理");
        Directory.Exists(target).Should().BeTrue("清理的是目录内容，目录本身保留");
    }

    [Fact]
    public void FolderContents_Delete_Is_Idempotent_And_Tolerant_Of_Missing_Directory()
    {
        var target = Path.Combine(_root, "missing");
        var rules = CleanupFolderRules.All(recurse: true);
        var now = DateTime.UtcNow;

        CleanupFileEngine.MeasureFolderContents(target, rules, now).Should().Be(new CleanupFileStats(0, 0));
        var first = CleanupFileEngine.DeleteFolderContents(target, rules, now);
        first.Succeeded.Should().BeTrue();
        first.DeletedFiles.Should().Be(0);

        Directory.CreateDirectory(target);
        File.WriteAllBytes(Path.Combine(target, "one.bin"), new byte[4]);
        CleanupFileEngine.DeleteFolderContents(target, rules, now).Succeeded.Should().BeTrue();
        var repeat = CleanupFileEngine.DeleteFolderContents(target, rules, now);
        repeat.Succeeded.Should().BeTrue();
        repeat.FreedBytes.Should().Be(0);
        repeat.DeletedFiles.Should().Be(0);
    }

    [Fact]
    public void FolderContents_MinAgeHours_Skips_Recent_Files()
    {
        var target = Path.Combine(_root, "aged");
        Directory.CreateDirectory(target);
        var oldFile = Path.Combine(target, "old.tmp");
        var newFile = Path.Combine(target, "new.tmp");
        File.WriteAllBytes(oldFile, new byte[6]);
        File.WriteAllBytes(newFile, new byte[9]);
        var now = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(oldFile, now.AddHours(-3));
        File.SetLastWriteTimeUtc(newFile, now);
        var rules = new CleanupFolderRules(["*"], [], Recurse: true, MinAgeHours: 1);

        CleanupFileEngine.MeasureFolderContents(target, rules, now).Should().Be(new CleanupFileStats(6, 1));
        var outcome = CleanupFileEngine.DeleteFolderContents(target, rules, now);
        outcome.DeletedFiles.Should().Be(1);
        outcome.FreedBytes.Should().Be(6);
        File.Exists(oldFile).Should().BeFalse();
        File.Exists(newFile).Should().BeTrue();
    }

    [Fact]
    public void Files_Wildcard_Deletes_Only_Matched_Files()
    {
        var target = Path.Combine(_root, "explorer");
        Directory.CreateDirectory(target);
        File.WriteAllBytes(Path.Combine(target, "thumbcache_1.db"), new byte[10]);
        File.WriteAllBytes(Path.Combine(target, "thumbcache_2.db"), new byte[20]);
        File.WriteAllBytes(Path.Combine(target, "other.db"), new byte[30]);
        var path = Path.Combine(target, "thumbcache_*.db");
        var now = DateTime.UtcNow;

        CleanupFileEngine.MeasureFiles(path, new CleanupFolderRules([], [], false, 0), now)
            .Should().Be(new CleanupFileStats(30, 2));
        var outcome = CleanupFileEngine.DeleteFiles(path, new CleanupFolderRules([], [], false, 0), now);
        outcome.Succeeded.Should().BeTrue();
        outcome.DeletedFiles.Should().Be(2);
        outcome.FreedBytes.Should().Be(30);
        File.Exists(Path.Combine(target, "other.db")).Should().BeTrue();
        File.Exists(Path.Combine(target, "thumbcache_1.db")).Should().BeFalse();

        var missing = CleanupFileEngine.DeleteFiles(
            Path.Combine(_root, "no-such-dir", "*.db"),
            new CleanupFolderRules([], [], false, 0),
            now);
        missing.Succeeded.Should().BeTrue();
        missing.DeletedFiles.Should().Be(0);
    }

    [Fact]
    public void RecycleBin_Delete_Clears_Contents_But_Keeps_Structure()
    {
        var recycleRoot = Path.Combine(_root, "$Recycle.Bin");
        var sidDirectory = Path.Combine(recycleRoot, "S-1-5-21-1-1001");
        Directory.CreateDirectory(Path.Combine(sidDirectory, "nested"));
        var file = Path.Combine(sidDirectory, "$Rfoo.txt");
        File.WriteAllBytes(file, new byte[8]);
        File.WriteAllBytes(Path.Combine(sidDirectory, "nested", "$Ibar.txt"), new byte[4]);
        File.SetAttributes(file, FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System);
        var now = DateTime.UtcNow;
        string[] roots = [recycleRoot];

        CleanupFileEngine.MeasureRecycleBin(roots, now).Should().Be(new CleanupFileStats(12, 2));
        var outcome = CleanupFileEngine.DeleteRecycleBin(roots, now);
        outcome.Succeeded.Should().BeTrue();
        outcome.DeletedFiles.Should().Be(2);
        outcome.FreedBytes.Should().Be(12);
        Directory.Exists(recycleRoot).Should().BeTrue();
        Directory.Exists(sidDirectory).Should().BeTrue();
        File.Exists(file).Should().BeFalse();
        CleanupFileEngine.MeasureRecycleBin(roots, now).Should().Be(new CleanupFileStats(0, 0));
    }
}
