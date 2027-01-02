using DesktopOps.App.Services;
using FluentAssertions;

namespace DesktopOps.App.Tests;

public sealed class PeDeployPlanReserveCopyTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "desktopops-reserve-" + Guid.NewGuid().ToString("N"));

    private string Staging => Path.Combine(_root, "C", "DesktopOpsPE");

    private string MediaRoot => Path.Combine(_root, "F", "DesktopOpsMedia");

    [Fact]
    public void Reserve_Copy_Carries_Full_Plan_Chain_But_Not_Bulk_Directories()
    {
        Directory.CreateDirectory(Path.Combine(Staging, "security"));
        Directory.CreateDirectory(Path.Combine(Staging, "templates", "diskpart"));
        Directory.CreateDirectory(Path.Combine(Staging, "firstlogon"));
        Directory.CreateDirectory(Path.Combine(Staging, "drivers"));
        Directory.CreateDirectory(MediaRoot);
        File.WriteAllText(Path.Combine(Staging, "deploy-plan.json"), "{}");
        File.WriteAllText(Path.Combine(Staging, "unattend.xml"), "<x/>");
        File.WriteAllText(Path.Combine(Staging, "security", "bcd-trust-auto-v1.pub"), "pub");
        File.WriteAllText(Path.Combine(Staging, "templates", "diskpart", "assign-letters.tpl"), "tpl");
        File.WriteAllText(Path.Combine(Staging, "firstlogon", "desktopops-postlogon.ps1"), "ps1");
        File.WriteAllText(Path.Combine(Staging, "drivers", "bulk.bin"), "bulk");

        PeDeployService.TryStagePlanReserveCopy(Staging, MediaRoot).Should().BeNull();

        var reserve = PeDeployService.PlanReserveDirectoryOf(MediaRoot);
        reserve.Should().Be(Path.Combine(_root, "F", "DesktopOpsPE"));
        foreach (var relative in new[]
        {
            "deploy-plan.json",
            Path.Combine("security", "bcd-trust-auto-v1.pub"),
            Path.Combine("templates", "diskpart", "assign-letters.tpl"),
            Path.Combine("firstlogon", "desktopops-postlogon.ps1")
        })
        {
            File.Exists(Path.Combine(reserve, relative)).Should().BeTrue();
        }

        File.Exists(Path.Combine(reserve, "drivers", "bulk.bin")).Should().BeFalse();
    }

    [Fact]
    public void Reserve_Copy_Refresh_Overwrites_Stale_Plan_With_Signed_One()
    {
        Directory.CreateDirectory(Staging);
        Directory.CreateDirectory(MediaRoot);
        var reserve = PeDeployService.PlanReserveDirectoryOf(MediaRoot);
        Directory.CreateDirectory(reserve);
        File.WriteAllText(Path.Combine(reserve, "deploy-plan.json"), "stale-without-bcdApproval");
        File.WriteAllText(Path.Combine(Staging, "deploy-plan.json"), "fresh-with-bcdApproval");

        PeDeployService.TryStagePlanReserveCopy(Staging, MediaRoot).Should().BeNull();

        File.ReadAllText(Path.Combine(reserve, "deploy-plan.json")).Should().Be("fresh-with-bcdApproval");
    }

    [Fact]
    public void Reserve_Copy_Skips_When_Media_Root_Is_Absent_Or_Same_Directory()
    {
        Directory.CreateDirectory(Staging);
        File.WriteAllText(Path.Combine(Staging, "deploy-plan.json"), "{}");

        PeDeployService.TryStagePlanReserveCopy(Staging, null).Should().BeNull();
        PeDeployService.PlanReserveDirectoryOf("media").Should().BeEmpty();

        // 介质与暂存同目录：副本即原件，不产生第二份计划。
        var copyCount = Directory.GetFiles(Staging).Length;
        PeDeployService.TryStagePlanReserveCopy(Staging, Staging).Should().BeNull();
        Directory.GetFiles(Staging).Length.Should().Be(copyCount);
    }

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
    }
}
