using DesktopOps.Core.SelfCheck;
using FluentAssertions;

namespace DesktopOps.Core.Tests.SelfCheck;

public sealed class SelfCheckServiceTests
{
    private static readonly SelfCheckOptions Options = new(@"C:\cache", @"C:\logs");

    [Fact]
    public async Task RunAsync_When_All_Conditions_Pass_Returns_Pass()
    {
        var service = new SelfCheckService(new FakeProbe(CreateFacts()));

        var report = await service.RunAsync(Options);

        report.FailCount.Should().Be(0);
        report.WarningCount.Should().Be(0);
        report.PassCount.Should().Be(9);
        report.OverallSeverity.Should().Be(SelfCheckSeverity.Pass);
    }

    [Fact]
    public async Task RunAsync_When_Critical_Conditions_Fail_Returns_Fail()
    {
        var facts = CreateFacts() with
        {
            OsBuild = 17762,
            Is64BitOperatingSystem = false,
            IsElevated = false,
            IsDismPresent = false,
            DotNetMajorVersion = 8,
            CacheDirectoryWritable = false,
            LogDirectoryWritable = false
        };
        var service = new SelfCheckService(new FakeProbe(facts));

        var report = await service.RunAsync(Options);

        report.FailCount.Should().Be(7);
        report.OverallSeverity.Should().Be(SelfCheckSeverity.Fail);
        report.Items.Should().Contain(item => item.Id == "os" && item.Detail.Contains("17763"));
        report.Items.Should().Contain(item => item.Id == "dism" && item.Severity == SelfCheckSeverity.Fail);
    }

    [Fact]
    public async Task RunAsync_When_OsBuild_Is_17763_OsCheck_Passes()
    {
        var facts = CreateFacts() with { OsBuild = 17763 };
        var service = new SelfCheckService(new FakeProbe(facts));

        var report = await service.RunAsync(Options);

        report.Items.Should().ContainSingle(item => item.Id == "os" && item.Severity == SelfCheckSeverity.Pass);
    }

    [Fact]
    public async Task RunAsync_When_Disk_Space_Is_Just_Enough_Returns_Warning()
    {
        var facts = CreateFacts() with { CacheDriveFreeBytes = 5L * 1024 * 1024 * 1024 };
        var service = new SelfCheckService(new FakeProbe(facts));

        var report = await service.RunAsync(Options);

        report.FailCount.Should().Be(0);
        report.WarningCount.Should().Be(1);
        report.OverallSeverity.Should().Be(SelfCheckSeverity.Warning);
        report.Items.Single(item => item.Id == "disk-space").Severity.Should().Be(SelfCheckSeverity.Warning);
    }

    [Fact]
    public async Task RunAsync_When_Network_Is_Missing_Returns_Warning()
    {
        var facts = CreateFacts() with { OperationalNetworkAdapters = 0 };
        var service = new SelfCheckService(new FakeProbe(facts));

        var report = await service.RunAsync(Options);

        report.FailCount.Should().Be(0);
        report.WarningCount.Should().Be(1);
        report.Items.Single(item => item.Id == "network").Severity.Should().Be(SelfCheckSeverity.Warning);
    }

    private static SystemCheckFacts CreateFacts()
        => new(
            OsBuild: 22621,
            OsDescription: "Microsoft Windows 11",
            Is64BitOperatingSystem: true,
            IsElevated: true,
            IsDismPresent: true,
            DotNetMajorVersion: 10,
            CacheDriveFreeBytes: 50L * 1024 * 1024 * 1024,
            CacheDirectoryWritable: true,
            LogDirectoryWritable: true,
            OperationalNetworkAdapters: 2,
            CacheDirectory: @"C:\cache",
            LogDirectory: @"C:\logs");

    private sealed class FakeProbe(SystemCheckFacts facts) : ISelfCheckProbe
    {
        public Task<SystemCheckFacts> CollectAsync(
            SelfCheckOptions options,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(facts);
        }
    }
}
