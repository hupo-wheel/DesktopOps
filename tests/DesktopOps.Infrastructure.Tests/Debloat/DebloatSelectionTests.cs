using DesktopOps.Infrastructure.Debloat;
using DesktopOps.Infrastructure.Manifests.Debloat;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Debloat;

public sealed class DebloatSelectionTests
{
    private static DebloatManifestSet LoadSet() => DebloatManifestLoader.Load(FindManifestRoot());

    private static DebloatSelection Selection(
        bool appx = false,
        string[]? appxPackages = null,
        bool optimize = false,
        string[]? optimizeGroups = null,
        bool defender = false,
        string[]? defenderGroups = null)
        => new(
            appx,
            appxPackages ?? [],
            optimize,
            optimizeGroups ?? [],
            defender,
            defenderGroups ?? []);

    [Fact]
    public void Repository_Manifests_Expose_Groups_In_Manifest_Order()
    {
        var set = LoadSet();

        DebloatCatalog.AppxGroups(set).Should().Equal(
            "资讯与广告",
            "影音与媒体",
            "系统与工具",
            "办公与通讯",
            "Xbox 与游戏");
        DebloatCatalog.OptimizeGroups(set).Should().Equal(
            "搜索与联机内容",
            "游戏录制",
            "小组件",
            "遥测与客户体验改进");
    }

    [Fact]
    public void Appx_Package_Filter_Keeps_Only_Selected_Removals()
    {
        var filtered = DebloatCatalog.Apply(
            LoadSet(),
            Selection(appx: true, appxPackages: ["Microsoft.BingSearch", "Microsoft.ZuneVideo"]));

        var targets = filtered.AppxSelection.Packages
            .Where(package => package.Remove == true)
            .Select(package => package.Name)
            .ToArray();
        targets.Should().Equal("Microsoft.BingSearch", "Microsoft.ZuneVideo");
        filtered.Optimizations.RegistryValues.Should().BeEmpty();
        filtered.Optimizations.ScheduledTasks.Should().BeEmpty();
        filtered.Optimizations.DefenderPolicy.Should().BeNull();
    }

    [Fact]
    public void Every_Removable_Appx_Has_Display_Name_And_Group()
    {
        var removals = DebloatCatalog.AppxRemovals(LoadSet());

        removals.Should().HaveCount(36);
        removals.Should().OnlyContain(package =>
            !string.IsNullOrWhiteSpace(package.DisplayName) && !string.IsNullOrWhiteSpace(package.Group));
        removals.Select(package => package.DisplayName)
            .Should().OnlyHaveUniqueItems("显示名重复会让逐应用勾选产生歧义");
        removals.Select(package => package.Name).Should().NotContain(
            "Microsoft.WindowsStore",
            "Microsoft.StorePurchaseApp",
            "Microsoft.DesktopAppInstaller",
            "Microsoft.MicrosoftEdge.Stable",
            "Microsoft.Windows.Photos",
            "Microsoft.WindowsCalculator",
            "Microsoft.WindowsNotepad",
            "Microsoft.ScreenSketch",
            "Microsoft.Paint",
            "Microsoft.MSPaint",
            "Microsoft.WindowsTerminal",
            "Microsoft.WindowsTerminalPreview");
    }

    [Fact]
    public void Protected_Appx_Cannot_Be_Forced_Into_Removal_Selection()
    {
        var set = LoadSet();
        set.AppxSelection.Protected.Should().Contain(
            "Microsoft.Paint",
            "Microsoft.MSPaint",
            "Microsoft.WindowsTerminal");

        var filtered = DebloatCatalog.Apply(
            set,
            Selection(
                appx: true,
                appxPackages:
                [
                    "Microsoft.Paint",
                    "Microsoft.MSPaint",
                    "Microsoft.WindowsTerminal",
                    "Microsoft.BingSearch"
                ]));

        var targets = filtered.AppxSelection.Packages.Select(package => package.Name).ToArray();
        targets.Should().Equal("Microsoft.BingSearch");
    }

    [Fact]
    public void Disabled_Stages_Yield_Empty_Set_And_No_Commands()
    {
        var filtered = DebloatCatalog.Apply(LoadSet(), Selection());

        filtered.AppxSelection.Packages.Should().BeEmpty();
        filtered.Optimizations.RegistryValues.Should().BeEmpty();
        filtered.Optimizations.ScheduledTasks.Should().BeEmpty();
        filtered.Optimizations.DefenderPolicy.Should().BeNull();
        DebloatScriptBuilder.BuildFirstLogonCommands(filtered).Should().BeEmpty();
    }

    [Fact]
    public void Optimize_Group_Filter_Splits_Registry_And_Tasks()
    {
        var filtered = DebloatCatalog.Apply(
            LoadSet(),
            Selection(optimize: true, optimizeGroups: ["遥测与客户体验改进"]));

        filtered.Optimizations.RegistryValues.Should().BeEmpty();
        filtered.Optimizations.ScheduledTasks.Should().HaveCount(4);
    }

    [Fact]
    public void Defender_Policies_Only_Keeps_Policies_Subsection()
    {
        var filtered = DebloatCatalog.Apply(
            LoadSet(),
            Selection(defender: true, defenderGroups: [DebloatCatalog.DefenderPoliciesGroup]));

        var defender = filtered.Optimizations.DefenderPolicy;
        defender.Should().NotBeNull();
        defender!.Enabled.Should().BeTrue();
        defender.TamperProtection.Should().BeNull();
        defender.Policies.Should().HaveCount(5);
        defender.Services.Should().BeEmpty();
    }

    [Fact]
    public void Full_Selection_Preserves_Manifest_Counts_And_Command_Count()
    {
        var set = LoadSet();
        var filtered = DebloatCatalog.Apply(
            set,
            new DebloatSelection(
                true,
                DebloatCatalog.AppxRemovalNames(set),
                true,
                DebloatCatalog.OptimizeGroups(set),
                true,
                DebloatCatalog.DefenderGroups));

        filtered.AppxSelection.Packages.Count(package => package.Remove == true).Should().Be(36);
        filtered.Optimizations.RegistryValues.Should().HaveCount(4);
        filtered.Optimizations.ScheduledTasks.Should().HaveCount(4);
        filtered.Optimizations.DefenderPolicy.Should().NotBeNull();
        filtered.Optimizations.DefenderPolicy!.TamperProtection.Should().NotBeNull();
        filtered.Optimizations.DefenderPolicy.Policies.Should().HaveCount(5);
        filtered.Optimizations.DefenderPolicy.Services.Should().HaveCount(6);

        DebloatScriptBuilder.BuildFirstLogonCommands(filtered).Should().HaveCount(
            DebloatScriptBuilder.BuildFirstLogonCommands(set).Count);
    }

    private static string FindManifestRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "debloat");
            if (File.Exists(Path.Combine(candidate, "appx-selection.yaml")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/debloat 目录。");
    }
}
