using DesktopOps.Infrastructure.Cleanup;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Cleanup;

public sealed class CleanupCatalogLoaderTests
{
    private const string MinimalYaml = """
        schemaVersion: 1
        kind: 'cleanup.catalog'
        metadata:
          id: 'test-cleanup'
          displayName: '测试清理'
          description: '测试清单'
          attribution: '测试来源'
        groups:
          - id: 'g1'
            name: '分组'
            items:
              - id: 'item-one'
                name: '项'
                description: '说明'
                riskLevel: 'low'
                recovery: '恢复说明'
                defaultSelected: true
                operations:
                  - kind: 'folderContents'
                    path: '%TEMP%\desktopops-cleanup-test'
        """;

    [Fact]
    public void Parse_Valid_Minimal_Catalog()
    {
        var catalog = CleanupCatalogLoader.Parse(MinimalYaml, "test.yaml");

        catalog.Metadata!.Id.Should().Be("test-cleanup");
        catalog.Groups.Should().ContainSingle();
        var item = catalog.AllItems().Single();
        item.Id.Should().Be("item-one");
        item.DefaultSelected.Should().BeTrue();
        item.Operations.Should().ContainSingle(op => op.Kind == "folderContents" && op.Recurse);
    }

    [Theory]
    [InlineData("kind: 'cleanup.catalog'", "kind: 'other.catalog'", "kind 必须为 cleanup.catalog")]
    [InlineData("schemaVersion: 1", "schemaVersion: 2", "schemaVersion 必须为 1")]
    public void Parse_Rejects_Wrong_Header(string original, string replacement, string expected)
    {
        var yaml = MinimalYaml.Replace(original, replacement, StringComparison.Ordinal);

        var act = () => CleanupCatalogLoader.Parse(yaml, "test.yaml");
        act.Should().Throw<CleanupCatalogException>().WithMessage("*" + expected + "*");
    }

    [Fact]
    public void Parse_Rejects_High_Risk_Without_Confirmation_Or_Default_Selected()
    {
        var yaml = MinimalYaml
            .Replace("riskLevel: 'low'", "riskLevel: 'high'", StringComparison.Ordinal);
        var act = () => CleanupCatalogLoader.Parse(yaml, "test.yaml");
        act.Should().Throw<CleanupCatalogException>().WithMessage("*requiresConfirmation*");

        var defaultYaml = MinimalYaml
            .Replace("riskLevel: 'low'", "riskLevel: 'high'\n        requiresConfirmation: true", StringComparison.Ordinal);
        var act2 = () => CleanupCatalogLoader.Parse(defaultYaml, "test.yaml");
        act2.Should().Throw<CleanupCatalogException>().WithMessage("*defaultSelected*");
    }

    [Fact]
    public void Parse_Rejects_Unknown_Operation_And_Unsafe_Command()
    {
        var yaml = MinimalYaml.Replace("\r\n", "\n", StringComparison.Ordinal);
        var unknownOp = yaml.Replace("kind: 'folderContents'", "kind: 'deleteEverything'", StringComparison.Ordinal);
        var act = () => CleanupCatalogLoader.Parse(unknownOp, "test.yaml");
        act.Should().Throw<CleanupCatalogException>().WithMessage("*未知 operation.kind*");

        var unsafeCommand = yaml.Replace(
            "kind: 'folderContents'\n            path: '%TEMP%\\desktopops-cleanup-test'",
            "kind: 'command'\n            fileName: 'cmd'\n            args: ['/c', 'echo hi']",
            StringComparison.Ordinal);
        var act2 = () => CleanupCatalogLoader.Parse(unsafeCommand, "test.yaml");
        act2.Should().Throw<CleanupCatalogException>().WithMessage("*不在允许清单内*");
    }

    [Theory]
    [InlineData("'C:\\'")]
    [InlineData("'%SystemRoot%'")]
    [InlineData("'%SystemRoot%\\System32'")]
    [InlineData("'%USERPROFILE%'")]
    [InlineData("'%TEMP%\\..\\escape'")]
    public void Parse_Rejects_Unsafe_Paths(string path)
    {
        var yaml = MinimalYaml.Replace("'%TEMP%\\desktopops-cleanup-test'", path, StringComparison.Ordinal);
        var act = () => CleanupCatalogLoader.Parse(yaml, "test.yaml");
        act.Should().Throw<CleanupCatalogException>().WithMessage("*path*");
    }

    [Fact]
    public void Real_Cleanup_Catalogs_Load_With_Anchor_Items_And_Risk_Policy()
    {
        var catalogs = CleanupCatalogLoader.LoadDirectory(FindCatalogDirectory());

        catalogs.Select(catalog => catalog.Metadata!.Id)
            .Should().Contain("dismpp-cleanup")
            .And.Contain("xiaoyuer-cleanup")
            .And.Contain("desktopops-cleanup");
        var items = catalogs.SelectMany(catalog => catalog.AllItems()).ToList();

        var tempUser = items.Single(item => item.Id == "dp-temp-user");
        tempUser.RiskLevel.Should().Be("low");
        tempUser.DefaultSelected.Should().BeTrue();
        tempUser.Operations.Should().ContainSingle(op => op.Kind == "folderContents" && op.Path == "%TEMP%");

        var resetBase = items.Single(item => item.Id == "dp-winsxs-resetbase");
        resetBase.RiskLevel.Should().Be("high");
        resetBase.RequiresConfirmation.Should().BeTrue();
        resetBase.DefaultSelected.Should().BeFalse();
        resetBase.Operations.Should().ContainSingle(op =>
            op.Kind == "command" && op.FileName == "dism" && op.Args!.Contains("/ResetBase"));

        var restorePoints = items.Single(item => item.Id == "dp-restore-points");
        restorePoints.RiskLevel.Should().Be("high");
        restorePoints.RequiresConfirmation.Should().BeTrue();
        restorePoints.Operations.Should().ContainSingle(op => op.Kind == "restorePointsKeepLatest");

        var eventLogs = items.Single(item => item.Id == "dp-event-logs");
        eventLogs.RiskLevel.Should().Be("medium");
        eventLogs.RequiresConfirmation.Should().BeTrue();
        eventLogs.Operations.Should().HaveCount(2).And.OnlyContain(op => op.Kind == "command" && op.FileName == "wevtutil");

        var windowsOld = items.Single(item => item.Id == "dp-windows-old");
        windowsOld.Operations.Should().Contain(op => op.Path == "%SystemDrive%\\Windows.old");

        var recycleBin = items.Single(item => item.Id == "xy-recycle-bin");
        recycleBin.RiskLevel.Should().Be("medium");
        recycleBin.RequiresConfirmation.Should().BeTrue();
        recycleBin.DefaultSelected.Should().BeTrue();
        recycleBin.Operations.Should().ContainSingle(op => op.Kind == "recycleBin");

        var shellNew = items.Single(item => item.Id == "xy-shellnew-orphans");
        shellNew.RiskLevel.Should().Be("medium");
        shellNew.RequiresConfirmation.Should().BeTrue();
        shellNew.DefaultSelected.Should().BeFalse();
        shellNew.Operations.Should().OnlyContain(op => op.Kind == "shellNewOrphans");
        shellNew.Operations.Select(op => op.Hive).Should().BeEquivalentTo(["HKLM", "HKCU"]);

        var wps = items.Single(item => item.Id == "do-wps-old-versions");
        wps.Operations.Should().ContainSingle(op =>
            op.Kind == "pythonScript" && op.Script == "cleanup_ops.py" && op.Args!.Contains("wpsOldVersions"));
        var screenshots = items.Single(item => item.Id == "do-screenshots");
        screenshots.RiskLevel.Should().Be("high");
        screenshots.DefaultSelected.Should().BeFalse();
        screenshots.Operations.Should().ContainSingle(op =>
            op.Kind == "pythonScript" && op.Args!.Contains("screenshots"));
        var staleDrivers = items.Single(item => item.Id == "do-stale-driver-packages");
        staleDrivers.RiskLevel.Should().Be("high");
        staleDrivers.RequiresConfirmation.Should().BeTrue();
        staleDrivers.DefaultSelected.Should().BeFalse();
        var supersededAppx = items.Single(item => item.Id == "do-superseded-appx");
        supersededAppx.RiskLevel.Should().Be("high");
        supersededAppx.DefaultSelected.Should().BeFalse();

        items.Where(item => item.RiskLevel == "high")
            .Should().OnlyContain(item => item.RequiresConfirmation && !item.DefaultSelected);
        items.Where(item => item.RiskLevel is "low" or "medium")
            .Where(item => item.Id != "xy-shellnew-orphans" && item.Id != "do-prefetch-cache")
            .Should().OnlyContain(item => item.DefaultSelected);
    }

    private static string FindCatalogDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "cleanup");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/cleanup 目录。");
    }
}
