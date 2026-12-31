using DesktopOps.App.Services;
using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.App.Tests;

public sealed class ShellIconOverlayRepairServiceTests
{
    private static readonly string[] ExpectedLegacyNames = ["29", "77"];

    [Fact]
    public void Legacy_29_And_77_Are_Deleted_Without_Writing_Icon()
    {
        using var folder = new TempWindowsFolder();
        var values = new Dictionary<string, string>
        {
            ["29"] = @"%systemroot%\Blank.ico",
            ["77"] = Path.Combine(folder.Root, "Blank.ico")
        };
        var deleted = new List<string>();
        var writes = new List<(string, string)>();

        var result = ShellIconOverlayRepairService.RepairCore(
            folder.Root,
            name => values.GetValueOrDefault(name),
            name =>
            {
                deleted.Add(name);
                values.Remove(name);
            },
            BlankIconAsset.Load,
            (name, value) => writes.Add((name, value)));

        result.NeededRepair.Should().BeTrue();
        result.IconWritten.Should().BeFalse();
        result.DanglingRemoved.Should().BeTrue();
        deleted.Should().BeEquivalentTo(ExpectedLegacyNames);
        writes.Should().BeEmpty();
        File.Exists(Path.Combine(folder.Root, BlankIconAsset.TargetFileName)).Should().BeFalse();
    }

    [Fact]
    public void Legacy_179_Is_Migrated_And_Writes_Expected_Icon()
    {
        using var folder = new TempWindowsFolder();
        var values = new Dictionary<string, string> { ["179"] = @"%systemroot%\Blank.ico" };
        var writes = new List<(string, string)>();

        var result = ShellIconOverlayRepairService.RepairCore(
            folder.Root,
            name => values.GetValueOrDefault(name),
            _ => { },
            BlankIconAsset.Load,
            (name, value) =>
            {
                writes.Add((name, value));
                values[name] = value;
            });

        result.NeededRepair.Should().BeTrue();
        result.IconWritten.Should().BeTrue();
        result.DanglingRemoved.Should().BeFalse();
        writes.Should().ContainSingle().Which.Should().Be(("179", BlankIconAsset.TargetPath));
        var target = Path.Combine(folder.Root, BlankIconAsset.TargetFileName);
        BlankIconAsset.IsValidIcoFile(target).Should().BeTrue();
        File.ReadAllBytes(target).Should().Equal(BlankIconAsset.Load());
    }

    [Fact]
    public void Corrupt_BlankOverlay_Is_Rewritten_And_Second_Run_Is_Idempotent()
    {
        using var folder = new TempWindowsFolder();
        var target = Path.Combine(folder.Root, BlankIconAsset.TargetFileName);
        File.WriteAllBytes(target, [1, 2, 3, 4]);
        var values = new Dictionary<string, string> { ["179"] = @"%systemroot%\Blank.ico" };
        var loaderCalls = 0;

        byte[] Loader()
        {
            loaderCalls++;
            return BlankIconAsset.Load();
        }

        var first = ShellIconOverlayRepairService.RepairCore(
            folder.Root,
            name => values.GetValueOrDefault(name),
            _ => { },
            Loader,
            (name, value) => values[name] = value);
        first.NeededRepair.Should().BeTrue();
        first.IconWritten.Should().BeTrue();
        BlankIconAsset.IsValidIcoFile(target).Should().BeTrue();

        var second = ShellIconOverlayRepairService.RepairCore(
            folder.Root,
            name => values.GetValueOrDefault(name),
            _ => { },
            Loader,
            (name, value) => values[name] = value);
        second.NeededRepair.Should().BeFalse();
        second.IconWritten.Should().BeFalse();
        loaderCalls.Should().Be(1);
    }

    [Fact]
    public void Icon_Write_Failure_Does_Not_Throw_And_Cleans_Dangling_179()
    {
        using var folder = new TempWindowsFolder();
        var values = new Dictionary<string, string> { ["179"] = @"%systemroot%\Blank.ico" };
        var deleted = new List<string>();

        var result = ShellIconOverlayRepairService.RepairCore(
            folder.Root,
            name => values.GetValueOrDefault(name),
            name =>
            {
                deleted.Add(name);
                values.Remove(name);
            },
            () => [0, 0, 1, 0, 0, 0]);

        result.NeededRepair.Should().BeTrue();
        result.IconWritten.Should().BeFalse();
        result.DanglingRemoved.Should().BeTrue();
        deleted.Should().ContainSingle().Which.Should().Be("179");
    }

    [Fact]
    public void Third_Party_Custom_Icon_Paths_Are_Left_Untouched()
    {
        using var folder = new TempWindowsFolder();
        var values = new Dictionary<string, string>
        {
            ["29"] = @"C:\Icons\custom-arrow.ico",
            ["77"] = @"C:\Icons\custom-shield.ico",
            ["179"] = @"C:\Icons\custom-ntfs.ico"
        };
        var deleted = new List<string>();

        var result = ShellIconOverlayRepairService.RepairCore(
            folder.Root,
            name => values.GetValueOrDefault(name),
            name => deleted.Add(name),
            BlankIconAsset.Load,
            (_, _) => throw new InvalidOperationException("should not write"));

        result.NeededRepair.Should().BeFalse();
        result.IconWritten.Should().BeFalse();
        deleted.Should().BeEmpty();
        values.Should().HaveCount(3);
    }

    private sealed class TempWindowsFolder : IDisposable
    {
        public string Root { get; } = Path.Combine(
            Path.GetTempPath(), "desktopops-repair-" + Guid.NewGuid().ToString("N"));

        public TempWindowsFolder() => Directory.CreateDirectory(Root);

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
