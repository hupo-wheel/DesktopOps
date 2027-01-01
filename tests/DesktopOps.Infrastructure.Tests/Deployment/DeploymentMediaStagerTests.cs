using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Imaging;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class DeploymentMediaStagerTests : IDisposable
{
    private const long OneGb = 1024L * 1024 * 1024;
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-stage-" + Guid.NewGuid().ToString("N"));

    public DeploymentMediaStagerTests()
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
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Theory]
    [InlineData("C", "C:")]
    [InlineData("c:", "c:")]
    [InlineData("C:\\", "C:")]
    [InlineData("D:/", "D:")]
    [InlineData("", "")]
    [InlineData("DesktopOpsMedia", "")]
    [InlineData("CC:", "")]
    public void NormalizeRoot_Normalizes(string input, string expected)
    {
        MediaStagingPlanner.NormalizeRoot(input).Should().Be(expected);
    }

    [Fact]
    public void ChooseDestinationRoot_ExcludesTarget_And_RequiresSpace()
    {
        var candidates = new[]
        {
            new MediaDriveCandidate("C:", 500L * OneGb),
            new MediaDriveCandidate("D:", 10L * OneGb),
            new MediaDriveCandidate("E:", 100L * OneGb)
        };

        // 排除目标分区 C:；空间足够时取可用空间最大的 E:。
        MediaStagingPlanner.ChooseDestinationRoot("C:", candidates, 4L * OneGb).Should().Be("E:");
        // D: 空间不足（10 GB < 50 GB + 余量），仍选 E:。
        MediaStagingPlanner.ChooseDestinationRoot("C:", candidates, 50L * OneGb).Should().Be("E:");
        // 全部候选空间不足（120 GB + 余量 > 100 GB）。
        MediaStagingPlanner.ChooseDestinationRoot("C:", candidates, 120L * OneGb).Should().BeNull();
        // 只有目标分区可用时返回 null。
        MediaStagingPlanner.ChooseDestinationRoot("C:", [new MediaDriveCandidate("C:", 500L * OneGb)], 1024)
            .Should().BeNull();
    }

    [Fact]
    public void TryUseExistingLayout_RecognizesStandardLayout_OnNonTargetPartition()
    {
        MediaStagingPlanner.TryUseExistingLayout(@"D:\sources\install.wim", "C:", out var mediaRoot, out var relative)
            .Should().BeTrue();
        mediaRoot.Should().Be("D:");
        relative.Should().Be("sources\\install.wim");

        MediaStagingPlanner.TryUseExistingLayout(@"D:\DesktopOpsMedia\sources\install.esd", "C:", out mediaRoot, out relative)
            .Should().BeTrue();
        mediaRoot.Should().Be(@"D:\DesktopOpsMedia");
        relative.Should().Be("sources\\install.esd");

        // 位于目标分区（将被格式化）→ 不可直接用。
        MediaStagingPlanner.TryUseExistingLayout(@"C:\sources\install.wim", "C:", out _, out _).Should().BeFalse();
        // 非标准布局 → 需复制。
        MediaStagingPlanner.TryUseExistingLayout(@"D:\Downloads\win11.iso", "C:", out _, out _).Should().BeFalse();
        MediaStagingPlanner.TryUseExistingLayout(@"D:\sources\boot.wim", "C:", out _, out _).Should().BeFalse();
    }

    [Fact]
    public async Task StageAsync_Copies_Wim_To_DesktopOpsMedia_And_Reuses()
    {
        var source = Path.Combine(_root, "src", "win11.wim");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllBytes(source, [1, 2, 3, 4, 5, 6, 7, 8]);
        var fakeDrive = Path.Combine(_root, "fakeD");
        Directory.CreateDirectory(fakeDrive);

        var stager = new DeploymentMediaStager(
            mounter: null,
            drives: () => [new MediaDriveCandidate(fakeDrive, 100L * OneGb)]);
        var first = await stager.StageAsync(new MediaStageRequest(source, "Z:"));

        first.Succeeded.Should().BeTrue();
        first.Reused.Should().BeFalse();
        first.MediaRoot.Should().Be(fakeDrive + "\\DesktopOpsMedia");
        first.InstallRelativePath.Should().Be("sources\\install.wim");
        first.Bytes.Should().Be(8);
        File.Exists(Path.Combine(fakeDrive, "DesktopOpsMedia", "sources", "install.wim")).Should().BeTrue();

        var second = await stager.StageAsync(new MediaStageRequest(source, "Z:"));
        second.Succeeded.Should().BeTrue();
        second.Reused.Should().BeTrue();
        second.MediaRoot.Should().Be(first.MediaRoot);
    }

    [Fact]
    public async Task StageAsync_Does_Not_Reuse_Existing_Media_With_Same_Size_But_Different_Content()
    {
        var firstSource = Path.Combine(_root, "src", "win11.wim");
        var secondSource = Path.Combine(_root, "src", "win10.wim");
        Directory.CreateDirectory(Path.GetDirectoryName(firstSource)!);
        File.WriteAllBytes(firstSource, [1, 2, 3, 4, 5, 6, 7, 8]);
        File.WriteAllBytes(secondSource, [8, 7, 6, 5, 4, 3, 2, 1]);
        var fakeDrive = Path.Combine(_root, "fakeD");
        Directory.CreateDirectory(fakeDrive);

        var stager = new DeploymentMediaStager(
            mounter: null,
            drives: () => [new MediaDriveCandidate(fakeDrive, 100L * OneGb)]);
        var first = await stager.StageAsync(new MediaStageRequest(firstSource, "Z:", new string('a', 64)));
        var second = await stager.StageAsync(new MediaStageRequest(secondSource, "Z:", new string('b', 64)));

        first.Reused.Should().BeFalse();
        second.Succeeded.Should().BeTrue();
        second.Reused.Should().BeFalse("同大小但来源哈希不同，必须重新复制而不是复用旧镜像介质");
        File.ReadAllBytes(Path.Combine(fakeDrive, "DesktopOpsMedia", "sources", "install.wim"))
            .Should().Equal(8, 7, 6, 5, 4, 3, 2, 1);
    }

    [Fact]
    public async Task StageAsync_Retries_When_Destination_Is_Briefly_Locked()
    {
        var firstSource = Path.Combine(_root, "src", "win11.wim");
        var secondSource = Path.Combine(_root, "src", "win10.wim");
        Directory.CreateDirectory(Path.GetDirectoryName(firstSource)!);
        File.WriteAllBytes(firstSource, [1, 2, 3, 4, 5, 6, 7, 8]);
        File.WriteAllBytes(secondSource, [8, 7, 6, 5, 4, 3, 2, 1]);
        var fakeDrive = Path.Combine(_root, "fakeD");
        Directory.CreateDirectory(fakeDrive);
        var stager = new DeploymentMediaStager(
            mounter: null,
            drives: () => [new MediaDriveCandidate(fakeDrive, 100L * OneGb)]);
        var first = await stager.StageAsync(new MediaStageRequest(firstSource, "Z:", new string('a', 64)));
        first.Succeeded.Should().BeTrue();
        var destination = Path.Combine(fakeDrive, "DesktopOpsMedia", "sources", "install.wim");

        var lockStream = new FileStream(destination, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var release = Task.Run(async () =>
        {
            await Task.Delay(700);
            lockStream.Dispose();
        });
        try
        {
            var second = await stager.StageAsync(new MediaStageRequest(secondSource, "Z:", new string('b', 64)));

            second.Succeeded.Should().BeTrue();
            second.Reused.Should().BeFalse();
            File.ReadAllBytes(destination).Should().Equal(8, 7, 6, 5, 4, 3, 2, 1);
        }
        finally
        {
            await release;
            lockStream.Dispose();
        }
    }

    [Fact]
    public async Task StageAsync_Extracts_InstallImage_From_Iso()
    {
        var iso = Path.Combine(_root, "win10.iso");
        File.WriteAllText(iso, "iso-stub");
        var isoRoot = Path.Combine(_root, "iso-mounted");
        Directory.CreateDirectory(Path.Combine(isoRoot, "sources"));
        File.WriteAllBytes(Path.Combine(isoRoot, "sources", "install.esd"), [9, 8, 7]);
        var mounter = new Mock<IIsoMounter>();
        mounter.Setup(item => item.MountAsync(iso, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IsoMountSession(iso, isoRoot));
        var fakeDrive = Path.Combine(_root, "fakeE");
        Directory.CreateDirectory(fakeDrive);

        var stager = new DeploymentMediaStager(
            mounter.Object,
            () => [new MediaDriveCandidate(fakeDrive, 100L * OneGb)]);
        var result = await stager.StageAsync(new MediaStageRequest(iso, "Z:"));

        result.Succeeded.Should().BeTrue();
        result.InstallRelativePath.Should().Be("sources\\install.esd");
        File.Exists(Path.Combine(fakeDrive, "DesktopOpsMedia", "sources", "install.esd")).Should().BeTrue();
        mounter.Verify(item => item.MountAsync(iso, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task StageAsync_Fails_When_No_NonTarget_Drive()
    {
        var source = Path.Combine(_root, "win11.wim");
        File.WriteAllBytes(source, [1, 2, 3]);
        var stager = new DeploymentMediaStager(
            mounter: null,
            drives: () => [new MediaDriveCandidate("C:", 999L * OneGb)]);

        var result = await stager.StageAsync(new MediaStageRequest(source, "C:"));

        result.Succeeded.Should().BeFalse();
        result.Errors.Should().Contain(error => error.Contains("非目标分区"));
    }

    [Fact]
    public async Task StageAsync_Fails_For_Missing_Source_Or_Unsupported_Type()
    {
        var stager = new DeploymentMediaStager(null, () => []);
        var missing = await stager.StageAsync(new MediaStageRequest(Path.Combine(_root, "nope.wim"), "C:"));
        missing.Succeeded.Should().BeFalse();
        missing.Errors.Should().Contain(error => error.Contains("不存在"));

        var txt = Path.Combine(_root, "readme.txt");
        File.WriteAllText(txt, "x");
        var unsupported = await stager.StageAsync(new MediaStageRequest(txt, "C:"));
        unsupported.Succeeded.Should().BeFalse();
        unsupported.Errors.Should().Contain(error => error.Contains("不支持的镜像文件类型"));
    }

    [Fact]
    public void ChooseDestinationRoot_ExcludesSourceImageVolume_AvoidingTwoCopies()
    {
        var candidates = new[]
        {
            new MediaDriveCandidate("D:", 500L * OneGb),
            new MediaDriveCandidate("E:", 100L * OneGb)
        };

        // 未给源路径时：选空间最大的 D:。
        MediaStagingPlanner.ChooseDestinationRoot("C:", candidates, 4L * OneGb).Should().Be("D:");

        // 源镜像在 D:（如移动硬盘）：不得再选 D:，避免同盘两份镜像。
        MediaStagingPlanner
            .ChooseDestinationRoot("C:", candidates, 4L * OneGb, @"D:\ISO\Win11\sources\install.wim")
            .Should().Be("E:");

        // 仅剩源卷可选时：明确失败（由调用方提示准备其他磁盘）。
        MediaStagingPlanner
            .ChooseDestinationRoot("C:", [new MediaDriveCandidate("D:", 500L * OneGb)], 4L * OneGb, @"E:\ISO\install.wim")
            .Should().Be("D:");
        MediaStagingPlanner
            .ChooseDestinationRoot("C:", [new MediaDriveCandidate("D:", 500L * OneGb)], 4L * OneGb, @"D:\ISO\install.wim")
            .Should().BeNull();
    }
}
