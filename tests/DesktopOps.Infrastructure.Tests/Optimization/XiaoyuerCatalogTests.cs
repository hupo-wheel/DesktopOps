using System.Text;
using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Optimization;

public sealed class XiaoyuerCatalogTests
{
    [Fact]
    public void Real_Xiaoyuer_Catalog_Loads_With_Anchor_Items()
    {
        var path = FindCatalog();
        var catalog = OptimizeCatalogLoader.Parse(File.ReadAllText(path), Path.GetFileName(path));

        catalog.Metadata!.Id.Should().Be("xiaoyuer-optimize");
        catalog.Groups.Should().HaveCount(6);
        var items = catalog.AllItems().ToList();
        items.Count.Should().BeGreaterThan(100);
        items.Select(item => item.Id!).Should().OnlyContain(id => id.StartsWith("xy-", StringComparison.Ordinal));

        var smartScreen = items.Single(item => item.Id == "xy-1-2");
        smartScreen.Name.Should().Be("禁用SmartScreen");
        smartScreen.Operations.Should().Contain(
            operation => operation.Kind == "regWrite" && operation.Name == "SmartScreenEnabled");

        var wums = items.Single(item => item.Id == "xy-1-6");
        wums.Operations.Should().Contain(
            operation => operation.Kind == "serviceStart" && operation.Service == "WaaSMedicSvc" && operation.StartType == 4);
    }

    [Fact]
    public void Real_Xiaoyuer_Catalog_Contains_Gap_Rescan_Items()
    {
        // phaseg EMPTY 专项补扫（点击后静置 14s）中仅 3 条产生可归属写入，均在清单内。
        var path = FindCatalog();
        var catalog = OptimizeCatalogLoader.Parse(File.ReadAllText(path), Path.GetFileName(path));
        var items = catalog.AllItems().ToList();

        var blankPassword = items.Single(item => item.Id == "xy-1-27");
        blankPassword.Name.Should().Be("允许空密码用户登录");
        blankPassword.Operations.Should().Contain(
            operation => operation.Kind == "regWrite" && operation.Name == "LimitBlankPasswordUse" && operation.Data == "0x00000000");

        var medic = items.Single(item => item.Id == "xy-1-44");
        medic.Operations.Should().Contain(
            operation => operation.Kind == "serviceStart" && operation.Service == "WaaSMedicSvc" && operation.StartType == 4);

        var taskView = items.Single(item => item.Id == "xy-2-2");
        taskView.Name.Should().Be("隐藏任务视图按钮");
        taskView.Operations.Should().Contain(
            operation => operation.Kind == "regWrite" && operation.Name == "ShowTaskViewButton" && operation.Data == "0x00000000");
    }

    [Fact]
    public void Real_Xiaoyuer_Catalog_Contains_TreeMap_Anchor_Items()
    {
        var path = FindCatalog();
        var catalog = OptimizeCatalogLoader.Parse(File.ReadAllText(path), Path.GetFileName(path));
        var items = catalog.AllItems().ToList();

        // 导航位 pos200 经点击实证对应 7-6 禁用Xbox游戏各种设置。
        var xbox = items.Single(item => item.Id == "xy-7-6");
        xbox.Name.Should().Be("禁用Xbox游戏各种设置");
        xbox.Operations.Should().NotBeEmpty();

        // pos141 经点击实证对应 5-7 禁用右键刻录到光盘；phaseg 补扫证实其单项点击
        // 在 HKLM SOFTWARE/SYSTEM/HKCU 三根内均无注册表写入（窗口内仅为系统 churn），故不收录。
        items.Should().NotContain(item => item.Id == "xy-5-7");
    }

    [Fact]
    public void Xiaoyuer_Catalog_Loads_Directory_Together_With_Dismpp()
    {
        var directory = Path.GetDirectoryName(FindCatalog())!;
        var catalogs = OptimizeCatalogLoader.LoadDirectory(directory);

        catalogs.Select(catalog => catalog.Metadata!.Id)
            .Should().Contain("dismpp-system-optimization")
            .And.Contain("xiaoyuer-optimize");
    }

    [Fact]
    public void Real_Xiaoyuer_All_Selected_Commands_Stay_Within_Length_Limit()
    {
        const string encodedPrefix = "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand ";
        var path = FindCatalog();
        var catalog = OptimizeCatalogLoader.Parse(File.ReadAllText(path), Path.GetFileName(path));
        var items = catalog.AllItems().ToList();
        items.Should().HaveCount(104);
        items.Should().NotContain(item => item.Id == "xy-1-23" || item.Id == "xy-2-1" || item.Id == "xy-3-5");
        var selection = new OptimizeCatalogSelection { EnabledItems = items.Select(item => item.Id!).ToList() };

        var commands = OptimizeScriptBuilder.BuildFirstLogonCommands(catalog, selection, "xy");

        commands.Should().NotBeEmpty();
        commands.Should().OnlyContain(command =>
            command.CommandLine.StartsWith(encodedPrefix, StringComparison.Ordinal)
            && command.CommandLine.Length <= OptimizeScriptBuilder.MaxCommandLineLength);
        commands.Should().OnlyContain(command => command.CommandLine.Length <= 32000);
        var decoded = commands.Select(command =>
            Encoding.Unicode.GetString(Convert.FromBase64String(command.CommandLine[encodedPrefix.Length..]))).ToList();
        decoded[^1].Should().Contain("all done");
        var all = string.Concat(decoded);
        all.Should().Contain("SynchronousMachineGroupPolicy");
        all.Should().NotContain("AuthRoot").And.NotContain("RegisteredApplications").And.NotContain("UsnNotifier");
    }

    private static string FindCatalog()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "optimize", "xiaoyuer-catalog.yaml");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/optimize/xiaoyuer-catalog.yaml。");
    }
}
