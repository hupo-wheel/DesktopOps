using DesktopOps.Infrastructure.Pe.Guided;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Pe.Guided;

public sealed class PeVolumeLetterAssignerTests
{
    private const string ListOutput = """
Disk Part version 10.0.26100

  Disk ###  Status         Size     Free     Dyn  Gpt
  --------  -------------  -------  -------  ---  ---
  Disk 0    Online          931 GB      0 B        *
  Disk 1    Offline         465 GB      0 B

  Volume ###  Ltr  Label        Fs     Type        Size     Status     Info
  ----------  ---  -----------  -----  ----------  -------  ---------  --------
  Volume 0     X   RAMDISK      NTFS   Partition      483 GB  Healthy
  Volume 1     C   Windows      NTFS   Partition      476 GB  Healthy    Boot
  Volume 2     --- Recovery     NTFS   Partition       15 GB  Healthy    Hidden
""";

    [Fact]
    public void ParseOfflineDisks_RecognizesOfflineAndSkipsHeader()
    {
        PeVolumeLetterAssigner.ParseOfflineDisks(ListOutput).Should().Equal([1]);
    }

    [Fact]
    public void ParseLetterlessVolumes_RecognizesDashLetter()
    {
        // 输出使用 Vol 列名的真实回显变体：字母列为 --- 即无盘符。
        PeVolumeLetterAssigner.ParseLetterlessVolumes(ListOutput).Should().Equal([2]);
    }

    [Fact]
    public void ParseUsedLetters_CollectsAssignedLettersOnly()
    {
        var letters = PeVolumeLetterAssigner.ParseUsedLetters(ListOutput);
        letters.Should().Contain(['C']);
        letters.Should().NotContain('-');
    }

    [Fact]
    public void Parse_Handles_Empty_Output()
    {
        PeVolumeLetterAssigner.ParseOfflineDisks(string.Empty).Should().BeEmpty();
        PeVolumeLetterAssigner.ParseLetterlessVolumes(string.Empty).Should().BeEmpty();
        PeVolumeLetterAssigner.ParseUsedLetters(string.Empty).Should().BeEmpty();
    }
}

public sealed class PeGuidedStagingRootTests
{
    [Fact]
    public void ResolveStagingRoot_Prefers_PlanDirectory_Then_Recorded_Then_LiveRoots()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"D:\DesktopOpsPE",
            @"C:\DesktopOpsPE",
            @"E:\DesktopOpsPE"
        };
        bool Exists(string path) => existing.Contains(path);

        // 计划实际所在目录优先（主机记录路径在 PE 内可能漂移到别的卷）。
        PeGuidedOrchestrator.ResolveStagingRoot(
            @"E:\DesktopOpsPE", @"C:\DesktopOpsPE", [@"D:\DesktopOpsPE"], Exists)
            .Should().Be(@"E:\DesktopOpsPE");

        // 计划目录不可见时回退主机记录路径。
        PeGuidedOrchestrator.ResolveStagingRoot(
            @"Z:\DesktopOpsPE", @"C:\DesktopOpsPE", [@"D:\DesktopOpsPE"], Exists)
            .Should().Be(@"C:\DesktopOpsPE");

        // 两者都不可见时逐候选卷根。
        PeGuidedOrchestrator.ResolveStagingRoot(
            @"Z:\DesktopOpsPE", @"Y:\DesktopOpsPE", [@"D:\DesktopOpsPE", @"E:\DesktopOpsPE"], Exists)
            .Should().Be(@"D:\DesktopOpsPE");
    }

    [Fact]
    public void ResolveStagingRoot_ReturnsNull_When_Nothing_Exists()
    {
        PeGuidedOrchestrator.ResolveStagingRoot(
            @"Z:\DesktopOpsPE", @"Y:\DesktopOpsPE", ["X:\\DesktopOpsPE"], _ => false)
            .Should().BeNull();
    }
}
