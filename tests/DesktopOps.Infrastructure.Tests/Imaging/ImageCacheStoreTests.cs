using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Imaging;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Imaging;

public sealed class ImageCacheStoreTests
{
    private static readonly string Key = new('a', 64);
    private static readonly string OtherKey = new('b', 64);

    [Fact]
    public async Task Missing_Entry_Is_Miss_Without_Writing()
    {
        using var workspace = new TestWorkspace();
        var store = new ImageCacheStore(Path.Combine(workspace.Root, "wimcache"));

        var inspection = await store.InspectAsync(Key, 1024);

        inspection.State.Should().Be(ImageCacheState.Miss);
        Directory.Exists(store.RootDirectory).Should().BeFalse("InspectAsync 必须只读、不得创建目录");
    }

    [Fact]
    public async Task Imported_Entry_Passes_Double_Verification()
    {
        using var workspace = new TestWorkspace();
        var store = new ImageCacheStore(Path.Combine(workspace.Root, "wimcache"));

        await CreateValidEntryAsync(workspace, store, Key);

        var inspection = await store.InspectAsync(Key, 1024);

        inspection.State.Should().Be(ImageCacheState.Valid);
    }

    [Fact]
    public async Task Tampered_File_Is_Invalid()
    {
        using var workspace = new TestWorkspace();
        var store = new ImageCacheStore(Path.Combine(workspace.Root, "wimcache"));
        var entryDirectory = await CreateValidEntryAsync(workspace, store, Key);
        File.AppendAllText(Path.Combine(entryDirectory, "image", "install.wim"), "tamper");

        var inspection = await store.InspectAsync(Key, 1024);

        inspection.State.Should().Be(ImageCacheState.Invalid);
        inspection.Message.Should().Contain("大小与元数据不一致");
    }

    [Fact]
    public async Task Metadata_Key_Mismatch_Is_Invalid()
    {
        using var workspace = new TestWorkspace();
        var store = new ImageCacheStore(Path.Combine(workspace.Root, "wimcache"));
        var source = workspace.CreateFile("src/install.wim", "wim-content");
        var sha = await store.ImportFileAsync(Key, source, "image/install.wim");
        await store.SaveMetadataAsync(Key, new WimCacheMetadata
        {
            IsoSha256 = OtherKey,
            IsoPath = "test.iso",
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            Files =
            [
                new WimCacheFile
                {
                    RelativePath = "image/install.wim",
                    Sha256 = sha,
                    SizeBytes = new FileInfo(source).Length
                }
            ]
        });

        var inspection = await store.InspectAsync(Key, 1024);

        inspection.State.Should().Be(ImageCacheState.Invalid);
        inspection.Message.Should().Contain("缓存键不一致");
    }

    [Fact]
    public async Task Space_Shortage_Blocks_With_Required_Size()
    {
        using var workspace = new TestWorkspace();
        var store = new ImageCacheStore(Path.Combine(workspace.Root, "wimcache"));

        var inspection = await store.InspectAsync(Key, long.MaxValue / 2);

        inspection.State.Should().Be(ImageCacheState.SpaceBlocked);
        inspection.Message.Should().Contain("空间不足");
    }

    [Fact]
    public async Task Referenced_Entry_Is_Not_Deleted()
    {
        using var workspace = new TestWorkspace();
        var store = new ImageCacheStore(workspace.CreateDirectory("wimcache"));
        Directory.CreateDirectory(store.GetEntryDirectory(Key));
        await store.AddReferenceAsync(Key, "plan-1");

        var result = await store.CleanAsync([Key]);

        result.BlockedReferenced.Should().ContainSingle().Which.Should().Be(Key);
        result.Deleted.Should().BeEmpty();
        Directory.Exists(store.GetEntryDirectory(Key)).Should().BeTrue();
        store.GetReferences(Key).Should().Contain("plan-1");
    }

    [Fact]
    public async Task Unreferenced_Entries_Are_Deleted_On_Clean_All()
    {
        using var workspace = new TestWorkspace();
        var store = new ImageCacheStore(Path.Combine(workspace.Root, "wimcache"));
        Directory.CreateDirectory(store.GetEntryDirectory(Key));
        Directory.CreateDirectory(store.GetEntryDirectory(OtherKey));

        var result = await store.CleanAsync();

        result.Deleted.Should().BeEquivalentTo([Key, OtherKey]);
        result.BlockedReferenced.Should().BeEmpty();
        result.Missing.Should().BeEmpty();
        Directory.Exists(store.GetEntryDirectory(Key)).Should().BeFalse();
        Directory.Exists(store.GetEntryDirectory(OtherKey)).Should().BeFalse();
    }

    [Fact]
    public async Task Invalid_Key_Is_Rejected()
    {
        using var workspace = new TestWorkspace();
        var store = new ImageCacheStore(Path.Combine(workspace.Root, "wimcache"));

        var act = () => store.InspectAsync("not-a-key", 1024);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    private static async Task<string> CreateValidEntryAsync(
        TestWorkspace workspace,
        ImageCacheStore store,
        string key)
    {
        var source = workspace.CreateFile("src-" + key[0] + "/install.wim", "wim-content");
        var size = new FileInfo(source).Length;
        var sha = await store.ImportFileAsync(key, source, "image/install.wim");
        await store.SaveMetadataAsync(key, new WimCacheMetadata
        {
            IsoSha256 = key,
            IsoPath = "test.iso",
            InstallIndex = 2,
            Sku = "Professional",
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            SizeBytes = size,
            Features = ["NetFx3"],
            Files =
            [
                new WimCacheFile
                {
                    RelativePath = "image/install.wim",
                    Sha256 = sha,
                    SizeBytes = size
                }
            ]
        });
        return store.GetEntryDirectory(key);
    }
}
