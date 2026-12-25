using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Tools;
using DesktopOps.Infrastructure.Tools.FontChanger;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Tools;

public sealed class FontChangerTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public void Apply_Creates_Backup_First_Time_And_Does_Not_Overwrite_It()
    {
        var api = new FakeFontApi();
        var service = new FontChangerService(api, BackupPath());

        service.HasBackup.Should().BeFalse();
        var first = service.Apply("Microsoft YaHei UI", 10, true);

        first.Should().Contain("Microsoft YaHei UI");
        service.HasBackup.Should().BeTrue();
        api.Applied.Should().ContainSingle().Which.Should().Be(("Microsoft YaHei UI", 10d, true));
        var backupText = File.ReadAllText(service.BackupPath);

        service.Apply("SimSun", 11, false);

        api.Applied.Should().HaveCount(2);
        api.Applied[1].Should().Be(("SimSun", 11d, false));
        File.ReadAllText(service.BackupPath).Should().Be(backupText);
    }

    [Fact]
    public void Restore_Uses_Original_Snapshot()
    {
        var api = new FakeFontApi();
        var service = new FontChangerService(api, BackupPath());
        service.Apply("Microsoft YaHei UI", 10, false);

        var message = service.Restore();

        message.Should().Contain("恢复");
        var restored = api.Restored.Should().ContainSingle().Subject;
        restored.NonClientMetrics.Should().Equal([1, 2, 3]);
        restored.IconFont.Should().Equal([4, 5]);
    }

    [Fact]
    public void Restore_Without_Backup_Throws()
    {
        var service = new FontChangerService(new FakeFontApi(), BackupPath());

        var act = () => service.Restore();

        act.Should().Throw<InvalidOperationException>().WithMessage("*没有可恢复的字体备份*");
    }

    [Theory]
    [InlineData("", 10)]
    [InlineData("bad,name", 10)]
    [InlineData("Microsoft YaHei UI", 3)]
    [InlineData("Microsoft YaHei UI", 80)]
    public void Apply_Rejects_Invalid_Parameters(string face, double size)
    {
        var api = new FakeFontApi();
        var service = new FontChangerService(api, BackupPath());

        var act = () => service.Apply(face, size, false);

        act.Should().Throw<ArgumentException>();
        api.Applied.Should().BeEmpty();
        service.HasBackup.Should().BeFalse();
    }

    [Fact]
    public async Task Handler_Blocks_When_MacType_Installed()
    {
        var probe = new FakeProbe { MacTypeInstalled = true };
        var api = new FakeFontApi();
        var handler = new FontChangerToolHandler(new FontChangerService(api, BackupPath()), probe);

        var status = await handler.GetStatusAsync(Tool(), CancellationToken.None);
        var result = await handler.ExecuteAsync(
            Tool(),
            new ToolExecutionRequest("font-changer", DryRun: false, Confirmed: true),
            null,
            CancellationToken.None);

        status.Kind.Should().Be(ToolStatusKind.Conflict);
        status.Message.Should().Contain("MacType");
        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("冲突");
        api.Applied.Should().BeEmpty();
    }

    [Fact]
    public async Task Handler_Applies_Font_From_Parameters()
    {
        var probe = new FakeProbe();
        var api = new FakeFontApi();
        var handler = new FontChangerToolHandler(new FontChangerService(api, BackupPath()), probe);

        var result = await handler.ExecuteAsync(
            Tool(),
            new ToolExecutionRequest("font-changer", DryRun: false, Confirmed: true)
            {
                Parameters = new Dictionary<string, string>
                {
                    ["face"] = "SimSun",
                    ["size"] = "12",
                    ["bold"] = "true"
                }
            },
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        api.Applied.Should().ContainSingle().Which.Should().Be(("SimSun", 12d, true));
    }

    [Fact]
    public async Task Handler_DryRun_And_Restore_Do_Not_Touch_Api_For_Preview()
    {
        var probe = new FakeProbe();
        var api = new FakeFontApi();
        var handler = new FontChangerToolHandler(new FontChangerService(api, BackupPath()), probe);

        var preview = await handler.ExecuteAsync(Tool(), new ToolExecutionRequest("font-changer"), null, CancellationToken.None);
        var restore = await handler.ExecuteAsync(
            Tool(),
            new ToolExecutionRequest("font-changer", DryRun: false, Confirmed: true)
            {
                Parameters = new Dictionary<string, string> { ["action"] = "restore" }
            },
            null,
            CancellationToken.None);

        preview.Succeeded.Should().BeTrue();
        preview.DryRun.Should().BeTrue();
        api.Applied.Should().BeEmpty();
        restore.Succeeded.Should().BeFalse();
        restore.Message.Should().Contain("没有可恢复");
    }

    [Fact]
    public void SystemFontApi_Capture_Reads_Expected_Struct_Sizes()
    {
        var snapshot = new SystemFontApi().Capture();

        snapshot.NonClientMetrics.Should().HaveCount(504);
        snapshot.IconFont.Should().HaveCount(92);
    }

    [Fact]
    public void SystemFontCatalog_Lists_Installed_Families_Without_Vertical_Duplicates()
    {
        var fonts = SystemFontCatalog.GetInstalledFontFamilies();

        fonts.Should().NotBeEmpty();
        fonts.Should().OnlyContain(name => !string.IsNullOrWhiteSpace(name) && !name.StartsWith('@'));
        fonts.Distinct(StringComparer.OrdinalIgnoreCase).Should().HaveCount(fonts.Count);
    }

    private string BackupPath() => Path.Combine(_workspace.Root, "tools", "font-changer-backup.json");

    private static ToolDescriptor Tool()
        => new("font-changer", "字体修改", "说明", "font-changer", ToolRiskLevel.Medium, true, true, "美化", "恢复");

    private sealed class FakeFontApi : ISystemFontApi
    {
        public List<(string Face, double Size, bool Bold)> Applied { get; } = [];

        public List<SystemFontSnapshot> Restored { get; } = [];

        public SystemFontSnapshot Capture() => new([1, 2, 3], [4, 5]);

        public void Apply(string faceName, double pointSize, bool bold) => Applied.Add((faceName, pointSize, bold));

        public void Restore(SystemFontSnapshot snapshot) => Restored.Add(snapshot);
    }

    private sealed class FakeProbe : IToolSystemProbe
    {
        public bool MacTypeInstalled { get; set; }

        public bool IsMacTypeInstalled() => MacTypeInstalled;

        public bool IsOldNewExplorerInstalled() => false;

        public UxThemePatchState GetUxThemePatchState() => new(false, string.Empty);
    }
}
