using DesktopOps.Core.Cleanup;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Cleanup;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Microsoft.Win32;

namespace DesktopOps.Infrastructure.Tests.Cleanup;

public sealed class SystemCleanupServiceTests : IDisposable
{
    private const string FakeSystemDirectory = @"C:\FakeWindows\System32";

    private static readonly string[] ShadowDeleteArguments = ["delete", "shadows", "/for=C:", "/oldest", "/quiet"];
    private static readonly string[] PythonScanArguments = ["scan", "demo"];
    private static readonly string[] PythonExecuteArguments = ["execute", "demo"];

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-cleanup-service-tests",
        Guid.NewGuid().ToString("N"));
    private readonly FakeProcessRunner _runner = new();
    private readonly CapturingLogger _logger = new();

    public SystemCleanupServiceTests() => Directory.CreateDirectory(_root);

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
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task Scan_Reports_Items_And_Estimated_Bytes()
    {
        var target = Path.Combine(_root, "scan-target");
        Directory.CreateDirectory(target);
        File.WriteAllBytes(Path.Combine(target, "a.tmp"), new byte[10]);
        var service = CreateService(Catalog(
            Item("clean-temp", ops: FolderOp(target, ["*.tmp"]))));

        var scan = await service.ScanAsync();

        scan.Available.Should().BeTrue();
        scan.Items.Should().ContainSingle();
        var item = scan.Items[0];
        item.Id.Should().Be("clean-temp");
        item.GroupId.Should().Be("g1");
        item.GroupName.Should().Be("测试分组");
        item.RiskLevel.Should().Be(CleanupRiskLevel.Low);
        item.EstimatedBytes.Should().Be(10);
        item.DefaultSelected.Should().BeTrue();
        scan.Message.Should().Contain("共 1 项");
    }

    [Fact]
    public async Task DryRun_Does_Not_Delete_And_Reports_Estimate()
    {
        var target = Path.Combine(_root, "dryrun");
        Directory.CreateDirectory(target);
        var file = Path.Combine(target, "a.tmp");
        File.WriteAllBytes(file, new byte[12]);
        var service = CreateService(Catalog(Item("clean-temp", ops: FolderOp(target, ["*"]))));

        var result = await service.ExecuteAsync(new CleanupRequest(["clean-temp"]));

        result.Succeeded.Should().BeTrue();
        result.DryRun.Should().BeTrue();
        result.Items.Should().ContainSingle();
        result.Items[0].Succeeded.Should().BeTrue();
        result.Items[0].FreedBytes.Should().Be(12);
        result.Items[0].Message.Should().Contain("预演");
        File.Exists(file).Should().BeTrue("dry-run 不得删除任何文件");
        result.Message.Should().Contain("未执行任何删除");
    }

    [Fact]
    public async Task Execute_Real_Deletes_Reports_Progress_And_Logs()
    {
        var target = Path.Combine(_root, "real");
        Directory.CreateDirectory(target);
        File.WriteAllBytes(Path.Combine(target, "a.tmp"), new byte[10]);
        File.WriteAllBytes(Path.Combine(target, "b.tmp"), new byte[20]);
        var service = CreateService(
            Catalog(Item("clean-a", ops: FolderOp(target, ["*"]))),
            CatalogWithGroup("g2", "第二组", Item("clean-b", ops: FolderOp(Path.Combine(_root, "empty"), ["*"]))));
        var reports = new List<double>();
        var progress = new SynchronousProgress(reports.Add);

        var result = await service.ExecuteAsync(new CleanupRequest(["clean-a", "clean-b"], DryRun: false), progress);

        result.Succeeded.Should().BeTrue();
        result.DryRun.Should().BeFalse();
        result.Items.Should().HaveCount(2);
        result.Items[0].FreedBytes.Should().Be(30);
        result.Items[0].Message.Should().Contain("删除 2 个文件");
        result.Items[1].Succeeded.Should().BeTrue();
        Directory.EnumerateFiles(target).Should().BeEmpty();
        reports.Should().NotBeEmpty();
        reports.Should().OnlyContain(value => value >= 0d && value <= 1d);
        reports[^1].Should().Be(1d);
        _logger.Entries.Should().Contain(entry => entry.StepId == "clean-a" && entry.Message == "cleanup.item.executed");
        _logger.Entries.Should().HaveCount(2, "逐项各记录一条执行日志");
    }

    [Fact]
    public async Task RequiresConfirmation_Item_Is_Blocked_Until_Confirmed()
    {
        var target = Path.Combine(_root, "confirm");
        Directory.CreateDirectory(target);
        var file = Path.Combine(target, "a.tmp");
        File.WriteAllBytes(file, new byte[5]);
        var service = CreateService(Catalog(Item(
            "clean-confirm",
            risk: "medium",
            requiresConfirmation: true,
            ops: FolderOp(target, ["*"]))));

        var blocked = await service.ExecuteAsync(new CleanupRequest(["clean-confirm"], DryRun: false));
        blocked.Succeeded.Should().BeFalse();
        blocked.Message.Should().Contain("需要显式确认");
        blocked.Items.Should().BeEmpty();
        File.Exists(file).Should().BeTrue();

        var allowed = await service.ExecuteAsync(new CleanupRequest(
            ["clean-confirm"],
            DryRun: false,
            ConfirmedCategoryIds: ["clean-confirm"]));
        allowed.Succeeded.Should().BeTrue();
        allowed.Items.Should().ContainSingle();
        File.Exists(file).Should().BeFalse();
    }

    [Fact]
    public async Task Unknown_Or_Empty_Categories_Fail_Without_Touching_Disk()
    {
        var target = Path.Combine(_root, "unknown");
        Directory.CreateDirectory(target);
        var file = Path.Combine(target, "a.tmp");
        File.WriteAllBytes(file, new byte[5]);
        var service = CreateService(Catalog(Item("clean-temp", ops: FolderOp(target, ["*"]))));

        var empty = await service.ExecuteAsync(new CleanupRequest([]));
        empty.Succeeded.Should().BeFalse();
        empty.Message.Should().Contain("未选择");

        var unknown = await service.ExecuteAsync(new CleanupRequest(["clean-temp", "no-such-item"], DryRun: false));
        unknown.Succeeded.Should().BeFalse();
        unknown.Message.Should().Contain("no-such-item");
        File.Exists(file).Should().BeTrue("存在未知项时整次请求不执行");
    }

    [Fact]
    public async Task Command_Operation_Runs_Through_Runner_And_Checks_Exit_Code()
    {
        var service = CreateService(Catalog(Item(
            "clean-dism",
            risk: "medium",
            requiresConfirmation: true,
            ops: CommandOp("dism", ["/Online", "/Cleanup-Image", "/StartComponentCleanup", "/Quiet"]))));

        _runner.Handler = _ => new ProcessResult(0, "ok", string.Empty, TimeSpan.Zero);
        var ok = await service.ExecuteAsync(new CleanupRequest(
            ["clean-dism"],
            DryRun: false,
            ConfirmedCategoryIds: ["clean-dism"]));

        ok.Succeeded.Should().BeTrue();
        ok.Items[0].Message.Should().Contain("退出码 0");
        var request = _runner.Requests.Should().ContainSingle().Subject;
        request.FileName.Should().Be(Path.Combine(FakeSystemDirectory, "dism.exe"));
        request.Arguments.Should().Equal("/Online", "/Cleanup-Image", "/StartComponentCleanup", "/Quiet");

        _runner.Handler = _ => new ProcessResult(2, string.Empty, "boom", TimeSpan.Zero);
        var failed = await service.ExecuteAsync(new CleanupRequest(
            ["clean-dism"],
            DryRun: false,
            ConfirmedCategoryIds: ["clean-dism"]));
        failed.Succeeded.Should().BeFalse();
        failed.Items[0].Succeeded.Should().BeFalse();
        failed.Items[0].Message.Should().Contain("退出码 2").And.Contain("boom");
    }

    [Fact]
    public async Task RestorePoints_Deletes_All_But_Latest_Via_Vssadmin()
    {
        const string listing = """
            vssadmin 1.1 - Volume Shadow Copy Service administrative command-line tool

            Contents of shadow copy set ID: {11111111-1111-1111-1111-111111111111}
               Contained 2 shadow copies at creation time: 1/1/2026 10:00:00 AM
                  Shadow Copy ID: {aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa}
                     Original Volume: (C:)\\?\Volume{99999999-9999-9999-9999-999999999999}\
                  Shadow Copy ID: {bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb}
                     Original Volume: (C:)\\?\Volume{99999999-9999-9999-9999-999999999999}\
            Contents of shadow copy set ID: {22222222-2222-2222-2222-222222222222}
               Contained 1 shadow copies at creation time: 1/2/2026 10:00:00 AM
                  Shadow Copy ID: {cccccccc-cccc-cccc-cccc-cccccccccccc}
                     Original Volume: (C:)\\?\Volume{99999999-9999-9999-9999-999999999999}\
            """;
        SystemCleanupService.ParseShadowCopyCount(listing).Should().Be(3);
        SystemCleanupService.ParseShadowCopyCount("No items found that satisfy the query.").Should().Be(0);

        _runner.Handler = request => request.Arguments.Count > 0 && request.Arguments[0] == "list"
            ? new ProcessResult(0, listing, string.Empty, TimeSpan.Zero)
            : new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
        var service = CreateService(Catalog(Item(
            "clean-restore",
            risk: "high",
            requiresConfirmation: true,
            defaultSelected: false,
            ops: new CleanupOperation { Kind = "restorePointsKeepLatest" })));

        var result = await service.ExecuteAsync(new CleanupRequest(
            ["clean-restore"],
            DryRun: false,
            ConfirmedCategoryIds: ["clean-restore"]));

        result.Succeeded.Should().BeTrue();
        result.Items[0].Message.Should().Contain("已删除 2 个较旧的系统还原点");
        var listCalls = _runner.Requests.Where(request => request.Arguments[0] == "list").ToList();
        var deleteCalls = _runner.Requests.Where(request => request.Arguments[0] == "delete").ToList();
        listCalls.Should().ContainSingle();
        listCalls[0].FileName.Should().Be(Path.Combine(FakeSystemDirectory, "vssadmin.exe"));
        listCalls[0].Arguments.Should().Equal("list", "shadows", "/for=C:");
        deleteCalls.Should().HaveCount(2);
        deleteCalls.Should().OnlyContain(request =>
            request.Arguments.SequenceEqual(ShadowDeleteArguments));
    }

    [Fact]
    public async Task ShellNew_Orphans_Item_Uses_Registry_Engine()
    {
        var rootKey = "Software\\DesktopOps.CleanupTests\\" + Guid.NewGuid().ToString("N");
        try
        {
            using (var root = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(rootKey))
            using (var orphan = root.CreateSubKey(".orphan"))
            {
                orphan.CreateSubKey("ShellNew").SetValue("NullFile", string.Empty);
            }

            var service = CreateService(Catalog(Item(
                "clean-shellnew",
                risk: "medium",
                requiresConfirmation: true,
                defaultSelected: false,
                ops: new CleanupOperation { Kind = "shellNewOrphans", Hive = "HKCU", RootKey = rootKey })));

            var scan = await service.ScanAsync();
            scan.Items.Should().ContainSingle(item => item.EstimatedBytes == 0);

            var result = await service.ExecuteAsync(new CleanupRequest(
                ["clean-shellnew"],
                DryRun: false,
                ConfirmedCategoryIds: ["clean-shellnew"]));
            result.Succeeded.Should().BeTrue();
            result.Items[0].Message.Should().Contain("清理 1 个 ShellNew 残留项");
            using var after = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(rootKey + "\\.orphan");
            after!.OpenSubKey("ShellNew").Should().BeNull();
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(rootKey, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public async Task Cancelled_Token_Throws_And_Load_Failure_Returns_Unavailable()
    {
        var service = CreateService(Catalog(Item("clean-temp")));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var scanAct = () => service.ScanAsync(cts.Token);
        await scanAct.Should().ThrowAsync<OperationCanceledException>();
        var executeAct = () => service.ExecuteAsync(new CleanupRequest(["clean-temp"]), cancellationToken: cts.Token);
        await executeAct.Should().ThrowAsync<OperationCanceledException>();

        var broken = SystemCleanupService.LoadFromDirectory(
            Path.Combine(_root, "no-such-manifests"),
            _runner,
            _logger,
            FakeSystemDirectory);
        var scan = await broken.ScanAsync();
        scan.Available.Should().BeFalse();
        scan.Items.Should().BeEmpty();
        scan.Message.Should().Contain("清理清单加载失败");
        var execute = await broken.ExecuteAsync(new CleanupRequest(["clean-temp"]));
        execute.Succeeded.Should().BeFalse();
        execute.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Os_Condition_Filters_Items_By_Version()
    {
        var service = CreateService(Catalog(
            Item("win7-only", condition: new CleanupCondition { Kind = "os", Op = "<", Version = "6.2" }),
            Item("win10-plus", condition: new CleanupCondition { Kind = "os", Op = ">=", Version = "10.0" })));

        var scan = await service.ScanAsync();

        scan.Items.Select(item => item.Id).Should().Equal("win10-plus");
    }

    [Fact]
    public async Task PythonScript_Operation_Uses_Runtime_And_Json_Result()
    {
        var scripts = Path.Combine(_root, "scripts");
        Directory.CreateDirectory(scripts);
        File.WriteAllText(Path.Combine(scripts, "cleanup_ops.py"), "# test");
        var python = new FakePythonRuntime
        {
            Handler = request =>
            {
                var json = request.Arguments[0] == "scan"
                    ? """{"ok":true,"bytes":123,"message":"扫描到 3 项"}"""
                    : """{"ok":true,"bytes":456,"message":"已清理 3 项"}""";
                return new PythonExecutionResult(true, 0, json + "\n", string.Empty, TimeSpan.Zero, "ok");
            }
        };
        var service = CreateServiceWithPython(
            python,
            scripts,
            Catalog(Item(
                "clean-python",
                risk: "medium",
                requiresConfirmation: true,
                ops: new CleanupOperation
                {
                    Kind = "pythonScript",
                    Script = "cleanup_ops.py",
                    Args = ["demo"],
                    TimeoutMinutes = 5
                })));

        var scan = await service.ScanAsync();
        scan.Items.Single().EstimatedBytes.Should().Be(123);

        var dryRun = await service.ExecuteAsync(new CleanupRequest(["clean-python"]));
        dryRun.Items[0].Message.Should().Contain("预演").And.Contain("扫描到 3 项");

        var result = await service.ExecuteAsync(new CleanupRequest(
            ["clean-python"],
            DryRun: false,
            ConfirmedCategoryIds: ["clean-python"]));
        result.Succeeded.Should().BeTrue();
        result.Items[0].FreedBytes.Should().Be(456);
        result.Items[0].Message.Should().Contain("已清理 3 项");

        python.Requests.Should().Contain(request => request.Arguments.SequenceEqual(PythonScanArguments));
        python.Requests.Should().Contain(request => request.Arguments.SequenceEqual(PythonExecuteArguments));
        python.Requests.Should().OnlyContain(request => request.ScriptPath == Path.Combine(scripts, "cleanup_ops.py"));
    }

    [Fact]
    public async Task PythonScript_Without_Runtime_Fails_Closed()
    {
        var service = CreateService(Catalog(Item(
            "clean-python",
            risk: "medium",
            requiresConfirmation: true,
            ops: new CleanupOperation { Kind = "pythonScript", Script = "cleanup_ops.py", Args = ["demo"], TimeoutMinutes = 5 })));

        var result = await service.ExecuteAsync(new CleanupRequest(
            ["clean-python"],
            DryRun: false,
            ConfirmedCategoryIds: ["clean-python"]));

        result.Succeeded.Should().BeFalse();
        result.Items[0].Succeeded.Should().BeFalse();
        result.Items[0].Message.Should().Contain("未配置内置 Python 运行时");
    }

    private SystemCleanupService CreateService(params CleanupCatalog[] catalogs)
        => new(
            catalogs,
            _runner,
            _logger,
            systemDirectory: FakeSystemDirectory,
            osVersionProvider: () => new Version(10, 0, 22631));

    private SystemCleanupService CreateServiceWithPython(
        IPythonRuntime python,
        string scriptsDirectory,
        params CleanupCatalog[] catalogs)
        => new(
            catalogs,
            _runner,
            _logger,
            systemDirectory: FakeSystemDirectory,
            osVersionProvider: () => new Version(10, 0, 22631),
            python: python,
            cleanupScriptsDirectory: scriptsDirectory);

    private static CleanupCatalog Catalog(params CleanupItem[] items)
        => CatalogWithGroup("g1", "测试分组", items);

    private static CleanupCatalog CatalogWithGroup(string groupId, string groupName, params CleanupItem[] items)
        => new()
        {
            SchemaVersion = 1,
            Kind = "cleanup.catalog",
            Metadata = new CleanupCatalogMetadata
            {
                Id = "test-cleanup",
                DisplayName = "测试清理",
                Description = "测试",
                Attribution = "测试"
            },
            Groups = [new CleanupGroup { Id = groupId, Name = groupName, Items = [.. items] }]
        };

    private static CleanupItem Item(
        string id,
        string risk = "low",
        bool requiresConfirmation = false,
        bool defaultSelected = true,
        CleanupCondition? condition = null,
        params CleanupOperation[] ops)
        => new()
        {
            Id = id,
            Name = id,
            Description = "测试项",
            RiskLevel = risk,
            RequiresConfirmation = requiresConfirmation,
            DefaultSelected = defaultSelected,
            Recovery = "测试恢复说明",
            Condition = condition,
            Operations = [.. ops]
        };

    private static CleanupOperation FolderOp(string path, IReadOnlyList<string> include)
        => new()
        {
            Kind = "folderContents",
            Path = path,
            Include = [.. include],
            Recurse = true
        };

    private static CleanupOperation CommandOp(string fileName, IReadOnlyList<string> args)
        => new()
        {
            Kind = "command",
            FileName = fileName,
            Args = [.. args],
            TimeoutMinutes = 5
        };

    private sealed class FakePythonRuntime : IPythonRuntime
    {
        public List<PythonExecutionRequest> Requests { get; } = [];

        public Func<PythonExecutionRequest, PythonExecutionResult> Handler { get; set; }
            = _ => new PythonExecutionResult(true, 0, """{"ok":true,"bytes":0,"message":"ok"}""", string.Empty, TimeSpan.Zero, "ok");

        public Task<PythonRuntimeStatus> GetStatusAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new PythonRuntimeStatus(true, "3.15.3", "python.exe", "ok"));

        public Task<PythonExecutionResult> ExecuteAsync(
            PythonExecutionRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(Handler(request));
        }
    }

    private sealed class FakeProcessRunner : IProcessRunner
    {
        public List<ProcessRequest> Requests { get; } = [];

        public Func<ProcessRequest, ProcessResult> Handler { get; set; }
            = _ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);

        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(Handler(request));
        }
    }

    private sealed class CapturingLogger : IStructuredLogger
    {
        public List<LogEntry> Entries { get; } = [];

        public Task LogAsync(LogEntry entry, CancellationToken cancellationToken = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class SynchronousProgress(Action<double> handler) : IProgress<double>
    {
        public void Report(double value) => handler(value);
    }
}
