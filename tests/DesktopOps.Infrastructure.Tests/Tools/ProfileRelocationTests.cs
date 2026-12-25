using System.Text.Json;
using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Tools;
using DesktopOps.Infrastructure.Tools.ProfileRelocation;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Tools;

public sealed class ProfileRelocationTests : IDisposable
{
    private const string CurrentSid = "S-1-5-21-1000";
    private const string OtherSid = "S-1-5-21-2000";
    private readonly TestWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task DryRun_Without_Target_Reports_Current_State_Only()
    {
        var registry = CreateRegistry();
        var fileSystem = new FakeFileSystem();
        AddKnownFolders(registry, fileSystem);
        var runner = new FakeRunner();
        var service = CreateService(registry, fileSystem, runner);

        var result = await service.ExecuteAsync(
            new ProfileRelocationOptions(ProfileRelocationMode.KnownFolders),
            dryRun: true,
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.DryRun.Should().BeTrue();
        result.Message.Should().Contain("预演");
        result.Message.Should().Contain(@"C:\Users\hupo");
        result.Message.Should().Contain("--target");
        runner.Requests.Should().BeEmpty();
        registry.Operations.Should().BeEmpty();
        File.Exists(service.BackupPath).Should().BeFalse();
    }

    [Fact]
    public void BuildPlan_KnownFolders_Lists_Six_Folders_With_Targets()
    {
        var registry = CreateRegistry();
        var fileSystem = new FakeFileSystem();
        AddKnownFolders(registry, fileSystem);
        var service = CreateService(registry, fileSystem, new FakeRunner());

        var plan = service.BuildPlan(new ProfileRelocationOptions(ProfileRelocationMode.KnownFolders, @"D:\Users\hupo"));

        plan.CanExecute.Should().BeTrue();
        plan.KnownFolders.Should().HaveCount(6);
        plan.KnownFolders.Should().OnlyContain(item => item.TargetPath.StartsWith(@"D:\Users\hupo\", StringComparison.OrdinalIgnoreCase));
        plan.KnownFolders.Should().OnlyContain(item => item.NeedsCopy && !item.AlreadyAtTarget);
        plan.Steps.Should().Contain(step => step.Contains("robocopy", StringComparison.Ordinal));
        plan.Steps.Should().Contain(step => step.Contains("User Shell Folders", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(@"C:\Users\hupo\Data")]
    [InlineData(@"C:\Users")]
    [InlineData(@"D:\")]
    [InlineData(@"Z:\Users\hupo")]
    [InlineData(@"relative\path")]
    [InlineData(@"\\server\share\Users\hupo")]
    public void BuildPlan_KnownFolders_Rejects_Unsafe_Targets(string target)
    {
        var registry = CreateRegistry();
        var fileSystem = new FakeFileSystem();
        AddKnownFolders(registry, fileSystem);
        var service = CreateService(registry, fileSystem, new FakeRunner());

        var plan = service.BuildPlan(new ProfileRelocationOptions(ProfileRelocationMode.KnownFolders, target));

        plan.CanExecute.Should().BeFalse();
        plan.Summary.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Execute_KnownFolders_Copies_Then_Updates_Registry_And_Backs_Up()
    {
        var registry = CreateRegistry();
        var fileSystem = new FakeFileSystem();
        AddKnownFolders(registry, fileSystem);
        var runner = new FakeRunner();
        var service = CreateService(registry, fileSystem, runner);

        var result = await service.ExecuteAsync(
            new ProfileRelocationOptions(ProfileRelocationMode.KnownFolders, @"D:\Users\hupo"),
            dryRun: false,
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Contain("已迁移 6 个常用文件夹");
        runner.Requests.Should().HaveCount(6);
        runner.Requests.Should().OnlyContain(request => request.FileName == "robocopy.exe");
        runner.Requests[0].Arguments[0].Should().Be(@"C:\Users\hupo\Desktop");
        runner.Requests[0].Arguments[1].Should().Be(@"D:\Users\hupo\Desktop");
        runner.Requests.Should().NotContain(request => request.Arguments.Contains("/MOVE"));
        registry.KnownFolders["Desktop"].RawValue.Should().Be(@"D:\Users\hupo\Desktop");
        registry.Operations.Should().Contain("set-shell:Desktop=D:\\Users\\hupo\\Desktop");

        File.Exists(service.BackupPath).Should().BeTrue();
        var backup = JsonSerializer.Deserialize<ProfileRelocationBackupDocument>(File.ReadAllText(service.BackupPath))!;
        backup.KnownFolders.Should().HaveCount(6);
        backup.KnownFolders.Single(entry => entry.ValueName == "Desktop").OriginalValue.Should().Be(@"%USERPROFILE%\Desktop");
        backup.KnownFolders.Single(entry => entry.ValueName == "Desktop").TargetPath.Should().Be(@"D:\Users\hupo\Desktop");
    }

    [Fact]
    public async Task Execute_KnownFolders_RemoveSource_Moves_Files_After_Copy()
    {
        var registry = CreateRegistry();
        var fileSystem = new FakeFileSystem();
        AddKnownFolders(registry, fileSystem);
        var runner = new FakeRunner();
        var service = CreateService(registry, fileSystem, runner);

        var result = await service.ExecuteAsync(
            new ProfileRelocationOptions(ProfileRelocationMode.KnownFolders, @"D:\Users\hupo", RemoveSource: true),
            dryRun: false,
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        runner.Requests.Should().HaveCount(12);
        runner.Requests.Count(request => request.Arguments.Contains("/MOVE")).Should().Be(6);
        runner.Requests.Where(request => request.Arguments.Contains("/MOVE"))
            .Should().OnlyContain(request => request.Arguments[request.Arguments.Count - 1] == "/MOVE");
    }

    [Fact]
    public async Task Execute_KnownFolders_Copy_Failure_Aborts_Before_Registry_Changes()
    {
        var registry = CreateRegistry();
        var fileSystem = new FakeFileSystem();
        AddKnownFolders(registry, fileSystem);
        var runner = new FakeRunner
        {
            Handler = _ => new ProcessResult(8, string.Empty, "access denied", TimeSpan.Zero)
        };
        var service = CreateService(registry, fileSystem, runner);

        var result = await service.ExecuteAsync(
            new ProfileRelocationOptions(ProfileRelocationMode.KnownFolders, @"D:\Users\hupo"),
            dryRun: false,
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("复制 桌面 失败");
        registry.Operations.Should().BeEmpty();
        registry.KnownFolders["Desktop"].RawValue.Should().Be(@"%USERPROFILE%\Desktop");
        File.Exists(service.BackupPath).Should().BeTrue();
    }

    [Fact]
    public async Task Execute_KnownFolders_Registry_Failure_Reports_And_Keeps_Backup()
    {
        var registry = CreateRegistry();
        var fileSystem = new FakeFileSystem();
        AddKnownFolders(registry, fileSystem);
        registry.FailOnPrefix = "set-shell";
        var runner = new FakeRunner();
        var service = CreateService(registry, fileSystem, runner);

        var result = await service.ExecuteAsync(
            new ProfileRelocationOptions(ProfileRelocationMode.KnownFolders, @"D:\Users\hupo"),
            dryRun: false,
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("更新注册表 Desktop 失败");
        runner.Requests.Should().ContainSingle();
        File.Exists(service.BackupPath).Should().BeTrue();
    }

    [Fact]
    public async Task Execute_KnownFolders_Already_At_Target_Is_NoOp()
    {
        var registry = CreateRegistry();
        var fileSystem = new FakeFileSystem();
        AddKnownFolders(registry, fileSystem);
        foreach (var name in new[] { "Desktop", "Personal", "{374DE290-123F-4565-9164-39C4925E467B}", "My Pictures", "My Music", "My Video" })
        {
            var current = registry.KnownFolders[name].ExpandedPath!;
            var sub = Path.GetFileName(current);
            registry.KnownFolders[name] = new KnownFolderState(name, registry.KnownFolders[name].RawValue, $@"D:\Users\hupo\{sub}", true);
        }

        var runner = new FakeRunner();
        var service = CreateService(registry, fileSystem, runner);

        var result = await service.ExecuteAsync(
            new ProfileRelocationOptions(ProfileRelocationMode.KnownFolders, @"D:\Users\hupo"),
            dryRun: false,
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Contain("无需重复迁移");
        runner.Requests.Should().BeEmpty();
        registry.Operations.Should().BeEmpty();
    }

    [Fact]
    public async Task Execute_Restore_Restores_Original_Known_Folder_Values()
    {
        var registry = CreateRegistry();
        var fileSystem = new FakeFileSystem();
        AddKnownFolders(registry, fileSystem);
        var service = CreateService(registry, fileSystem, new FakeRunner());
        await service.ExecuteAsync(
            new ProfileRelocationOptions(ProfileRelocationMode.KnownFolders, @"D:\Users\hupo"),
            dryRun: false,
            null,
            CancellationToken.None);

        var result = await service.ExecuteAsync(
            new ProfileRelocationOptions(ProfileRelocationMode.Restore),
            dryRun: false,
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Contain("已恢复");
        registry.KnownFolders["Desktop"].RawValue.Should().Be(@"%USERPROFILE%\Desktop");
        registry.KnownFolders["Personal"].RawValue.Should().Be(@"%USERPROFILE%\Documents");
    }

    [Fact]
    public async Task Execute_Restore_Without_Backup_Fails()
    {
        var registry = CreateRegistry();
        var fileSystem = new FakeFileSystem();
        var service = CreateService(registry, fileSystem, new FakeRunner());

        var result = await service.ExecuteAsync(
            new ProfileRelocationOptions(ProfileRelocationMode.Restore),
            dryRun: false,
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("没有可恢复的迁移备份");
        registry.Operations.Should().BeEmpty();
    }

    [Fact]
    public void BuildPlan_FullProfile_Blocks_Current_User_And_NonEmpty_Target()
    {
        var registry = CreateRegistry();
        var fileSystem = new FakeFileSystem();
        fileSystem.Directories.Add(@"C:\Users\alice");
        fileSystem.Directories.Add(@"D:\Users\alice");
        fileSystem.NonEmptyDirectories.Add(@"D:\Users\alice");
        var service = CreateService(registry, fileSystem, new FakeRunner());

        var currentUser = service.BuildPlan(
            new ProfileRelocationOptions(ProfileRelocationMode.FullProfile, @"D:\Users\hupo", CurrentSid));
        var nonEmpty = service.BuildPlan(
            new ProfileRelocationOptions(ProfileRelocationMode.FullProfile, @"D:\Users\alice", OtherSid));
        var missingSid = service.BuildPlan(
            new ProfileRelocationOptions(ProfileRelocationMode.FullProfile, @"D:\Users\alice", string.Empty));

        currentUser.CanExecute.Should().BeFalse();
        currentUser.Summary.Should().Contain("不能在线迁移");
        nonEmpty.CanExecute.Should().BeFalse();
        nonEmpty.Summary.Should().Contain("非空");
        missingSid.CanExecute.Should().BeFalse();
        missingSid.Summary.Should().Contain("SID");
    }

    [Fact]
    public async Task Execute_FullProfile_Exports_Registry_Copies_Updates_And_Restores()
    {
        var registry = CreateRegistry();
        var fileSystem = new FakeFileSystem();
        fileSystem.Directories.Add(@"C:\Users\alice");
        var runner = new FakeRunner();
        var service = CreateService(registry, fileSystem, runner);

        var result = await service.ExecuteAsync(
            new ProfileRelocationOptions(ProfileRelocationMode.FullProfile, @"D:\Users\alice", OtherSid),
            dryRun: false,
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Contain("ProfileImagePath");
        registry.Operations[0].Should().StartWith("export:" + OtherSid);
        registry.Operations.Should().Contain("set-profile:S-1-5-21-2000=D:\\Users\\alice");
        registry.Profiles.Single(profile => profile.Sid == OtherSid).ImagePath.Should().Be(@"D:\Users\alice");
        runner.Requests.Should().ContainSingle();
        runner.Requests[0].FileName.Should().Be("robocopy.exe");
        runner.Requests[0].Arguments[0].Should().Be(@"C:\Users\alice");
        runner.Requests[0].Arguments[1].Should().Be(@"D:\Users\alice");
        runner.Requests[0].Arguments.Should().NotContain("/MOVE");

        var backup = JsonSerializer.Deserialize<ProfileRelocationBackupDocument>(File.ReadAllText(service.BackupPath))!;
        backup.FullProfiles.Should().ContainSingle();
        backup.FullProfiles[0].OriginalImagePath.Should().Be(@"C:\Users\alice");
        backup.FullProfiles[0].NewImagePath.Should().Be(@"D:\Users\alice");
        backup.FullProfiles[0].RegExportPath.Should().StartWith(Path.Combine(_workspace.Root, "profile-relocation"));

        var restore = await service.ExecuteAsync(
            new ProfileRelocationOptions(ProfileRelocationMode.Restore),
            dryRun: false,
            null,
            CancellationToken.None);

        restore.Succeeded.Should().BeTrue();
        registry.Profiles.Single(profile => profile.Sid == OtherSid).ImagePath.Should().Be(@"C:\Users\alice");
    }

    [Fact]
    public async Task Execute_FullProfile_Copy_Failure_Does_Not_Touch_Registry()
    {
        var registry = CreateRegistry();
        var fileSystem = new FakeFileSystem();
        fileSystem.Directories.Add(@"C:\Users\alice");
        var runner = new FakeRunner
        {
            Handler = _ => new ProcessResult(16, string.Empty, "fatal", TimeSpan.Zero)
        };
        var service = CreateService(registry, fileSystem, runner);

        var result = await service.ExecuteAsync(
            new ProfileRelocationOptions(ProfileRelocationMode.FullProfile, @"D:\Users\alice", OtherSid),
            dryRun: false,
            null,
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("复制配置文件失败");
        registry.Operations.Should().OnlyContain(operation => operation.StartsWith("export:", StringComparison.Ordinal));
        registry.Profiles.Single(profile => profile.Sid == OtherSid).ImagePath.Should().Be(@"C:\Users\alice");
    }

    [Fact]
    public async Task Handler_Routes_Parameters_And_Reports_Status()
    {
        var registry = CreateRegistry();
        var fileSystem = new FakeFileSystem();
        AddKnownFolders(registry, fileSystem);
        var service = CreateService(registry, fileSystem, new FakeRunner());
        var handler = new ProfileRelocationToolHandler(service);
        var tool = new ToolDescriptor(
            "profile-relocation",
            "家目录",
            "说明",
            "profile-relocation",
            ToolRiskLevel.Medium,
            true,
            true,
            "重装后",
            "恢复");

        var dryRun = await handler.ExecuteAsync(
            tool,
            new ToolExecutionRequest("profile-relocation", DryRun: true, Confirmed: true)
            {
                Parameters = new Dictionary<string, string>
                {
                    ["action"] = "full-profile",
                    ["sid"] = CurrentSid,
                    ["target"] = @"D:\Users\hupo"
                }
            },
            null,
            CancellationToken.None);
        var missingTarget = await handler.ExecuteAsync(
            tool,
            new ToolExecutionRequest("profile-relocation", DryRun: false, Confirmed: true),
            null,
            CancellationToken.None);
        var unknownAction = await handler.ExecuteAsync(
            tool,
            new ToolExecutionRequest("profile-relocation", DryRun: false, Confirmed: true)
            {
                Parameters = new Dictionary<string, string> { ["action"] = "boom" }
            },
            null,
            CancellationToken.None);

        dryRun.Succeeded.Should().BeTrue();
        dryRun.DryRun.Should().BeTrue();
        dryRun.Message.Should().Contain("预演");
        dryRun.Message.Should().Contain("不能在线迁移");
        missingTarget.Succeeded.Should().BeFalse();
        missingTarget.Message.Should().Contain("未指定目标目录");
        unknownAction.Succeeded.Should().BeFalse();
        unknownAction.Message.Should().Contain("未知");
        registry.Operations.Should().BeEmpty();

        var status = await handler.GetStatusAsync(tool, CancellationToken.None);
        status.Kind.Should().Be(ToolStatusKind.Ready);
        status.Message.Should().Contain(@"C:\Users\hupo");
    }

    [Fact]
    public void BuildPlan_KnownFolders_Skips_OneDrive_Redirected_Folder()
    {
        var registry = CreateRegistry();
        var fileSystem = new FakeFileSystem();
        AddKnownFolders(registry, fileSystem);
        const string cloudRoot = @"C:\Users\hupo\OneDrive - Test";
        var previous = Environment.GetEnvironmentVariable("OneDrive");
        Environment.SetEnvironmentVariable("OneDrive", cloudRoot);
        try
        {
            const string documentsCloudPath = cloudRoot + @"\Documents";
            registry.KnownFolders["Personal"] = new KnownFolderState("Personal", "%OneDrive%\\Documents", documentsCloudPath, true);
            fileSystem.Directories.Add(documentsCloudPath);
            var service = CreateService(registry, fileSystem, new FakeRunner());

            var plan = service.BuildPlan(new ProfileRelocationOptions(ProfileRelocationMode.KnownFolders, @"D:\Users\hupo"));

            plan.CanExecute.Should().BeTrue();
            var documents = plan.KnownFolders.Single(item => item.ValueName == "Personal");
            documents.SkipReason.Should().Contain("OneDrive");
            documents.NeedsCopy.Should().BeFalse();
            plan.KnownFolders.Count(item => item.SkipReason is null).Should().Be(5);
            plan.Steps.Should().Contain(step => step.Contains("跳过", StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable("OneDrive", previous);
        }
    }

    private ProfileRelocationService CreateService(FakeRegistry registry, FakeFileSystem fileSystem, FakeRunner runner)
        => new(runner, registry, fileSystem, Path.Combine(_workspace.Root, "profile-relocation"));

    private static FakeRegistry CreateRegistry()
    {
        var registry = new FakeRegistry();
        registry.Profiles.Add(new ProfileInfo(CurrentSid, "hupo", @"C:\Users\hupo", true));
        registry.Profiles.Add(new ProfileInfo(OtherSid, "alice", @"C:\Users\alice", false));
        return registry;
    }

    private static void AddKnownFolders(FakeRegistry registry, FakeFileSystem fileSystem)
    {
        (string ValueName, string SubFolder)[] folders =
        [
            ("Desktop", "Desktop"),
            ("Personal", "Documents"),
            ("{374DE290-123F-4565-9164-39C4925E467B}", "Downloads"),
            ("My Pictures", "Pictures"),
            ("My Music", "Music"),
            ("My Video", "Videos")
        ];
        foreach (var (valueName, subFolder) in folders)
        {
            var expanded = $@"C:\Users\hupo\{subFolder}";
            registry.KnownFolders[valueName] = new KnownFolderState(valueName, $@"%USERPROFILE%\{subFolder}", expanded, true);
            fileSystem.Directories.Add(expanded);
        }
    }

    private sealed class FakeRegistry : IProfileRegistry
    {
        public string UserName { get; set; } = "hupo";

        public string UserProfilePath { get; set; } = @"C:\Users\hupo";

        public List<ProfileInfo> Profiles { get; } = [];

        public Dictionary<string, KnownFolderState> KnownFolders { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Operations { get; } = [];

        public string? FailOnPrefix { get; set; }

        public string GetCurrentUserName() => UserName;

        public string GetCurrentProfilePath() => UserProfilePath;

        public IReadOnlyList<ProfileInfo> ListProfiles() => Profiles.ToList();

        public KnownFolderState ReadUserShellFolder(string valueName)
            => KnownFolders.TryGetValue(valueName, out var state)
                ? state
                : new KnownFolderState(valueName, null, null, false);

        public Task<RegistryOperationResult> SetUserShellFolderAsync(
            string valueName,
            string value,
            CancellationToken cancellationToken)
        {
            Operations.Add("set-shell:" + valueName + "=" + value);
            if (Fails("set-shell"))
            {
                return Task.FromResult(new RegistryOperationResult(false, 1, "denied"));
            }

            KnownFolders[valueName] = new KnownFolderState(valueName, value, value, true);
            return Task.FromResult(new RegistryOperationResult(true, 0, string.Empty));
        }

        public Task<RegistryOperationResult> DeleteUserShellFolderAsync(string valueName, CancellationToken cancellationToken)
        {
            Operations.Add("delete-shell:" + valueName);
            if (Fails("delete-shell"))
            {
                return Task.FromResult(new RegistryOperationResult(false, 1, "denied"));
            }

            KnownFolders.Remove(valueName);
            return Task.FromResult(new RegistryOperationResult(true, 0, string.Empty));
        }

        public Task<RegistryOperationResult> SetProfileImagePathAsync(
            string sid,
            string value,
            CancellationToken cancellationToken)
        {
            Operations.Add("set-profile:" + sid + "=" + value);
            if (Fails("set-profile"))
            {
                return Task.FromResult(new RegistryOperationResult(false, 1, "denied"));
            }

            var index = Profiles.FindIndex(profile => string.Equals(profile.Sid, sid, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                Profiles[index] = Profiles[index] with { ImagePath = value };
            }

            return Task.FromResult(new RegistryOperationResult(true, 0, string.Empty));
        }

        public Task<RegistryOperationResult> ExportProfileListKeyAsync(
            string sid,
            string filePath,
            CancellationToken cancellationToken)
        {
            Operations.Add("export:" + sid + "=" + filePath);
            return Task.FromResult(Fails("export")
                ? new RegistryOperationResult(false, 1, "denied")
                : new RegistryOperationResult(true, 0, string.Empty));
        }

        private bool Fails(string operation)
            => FailOnPrefix is not null && operation.StartsWith(FailOnPrefix, StringComparison.Ordinal);
    }

    private sealed class FakeFileSystem : IProfileFileSystem
    {
        public HashSet<string> Directories { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> NonEmptyDirectories { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> ReadyDrives { get; } = new(StringComparer.OrdinalIgnoreCase) { @"C:", @"D:" };

        public bool DirectoryExists(string path) => Directories.Contains(Trim(path));

        public bool IsDirectoryEmpty(string path) => !NonEmptyDirectories.Contains(Trim(path));

        public bool IsDriveReady(string driveRoot) => ReadyDrives.Contains(Trim(driveRoot));

        public void CreateDirectory(string path) => Directories.Add(Trim(path));

        private static string Trim(string path) => path.TrimEnd('\\');
    }

    private sealed class FakeRunner : IProcessRunner
    {
        public List<ProcessRequest> Requests { get; } = [];

        public Func<ProcessRequest, ProcessResult>? Handler { get; init; }

        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(Handler?.Invoke(request) ?? new ProcessResult(1, string.Empty, string.Empty, TimeSpan.Zero));
        }
    }
}
