using DesktopOps.Core.Deployment;
using DesktopOps.Core.Images;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Manifests.Debloat;
using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class DeploymentDraftStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-draft-" + Guid.NewGuid().ToString("N"));

    public DeploymentDraftStoreTests()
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
    }

    [Fact]
    public void CreateDefault_FillsExpectedDefaults()
    {
        var draft = DeploymentDraft.CreateDefault();

        draft.JobId.Should().Be(DeploymentDraft.DefaultJobId);
        draft.StagingDirectory.Should().Be(@"C:\DesktopOpsPE");
        draft.Description.Should().Be(DeploymentDraft.DefaultDescription);
        draft.ModeIndex.Should().Be(2);
        draft.RebootOnSuccess.Should().BeTrue();
        draft.EmitFirstBootEvidence.Should().BeTrue();
        draft.CarrierPath.Should().BeEmpty();
        draft.ConfirmToken.Should().BeEmpty();
    }

    [Fact]
    public void Save_And_TryLoad_RoundTrips_AllFields()
    {
        var store = new DeploymentDraftStore(_root);
        var draft = SampleDraft("draft");

        var path = store.Save(draft);

        path.Should().Be(store.GetDraftPath("draft"));
        File.Exists(path).Should().BeTrue();
        File.Exists(path + ".tmp").Should().BeFalse();
        var loaded = store.TryLoad("draft", out var error);
        error.Should().BeNull();
        loaded.Should().NotBeNull();
        loaded!.JobId.Should().Be("draft");
        loaded.ImageFileName.Should().Be("Win11.iso");
        loaded.ImageSha256.Should().Be(new string('a', 64));
        loaded.ImageSourceKind.Should().Be(ImageSourceKind.LocalFile);
        loaded.SelectedIndex.Should().Be(2);
        loaded.SelectedIndexName.Should().Be("Windows 11 专业版");
        loaded.TargetDiskNumber.Should().Be(0);
        loaded.TargetPartitionNumber.Should().Be(3);
        loaded.TargetEspPartitionNumber.Should().Be(1);
        loaded.TargetIsReady.Should().BeTrue();
        loaded.CarrierKindIndex.Should().Be(1);
        loaded.CarrierPath.Should().Be(@"D:\FirPE.iso");
        loaded.InjectedWimPath.Should().Be(@"C:\ProgramData\DesktopOps\pe-builds\x\DesktopOps-PE.WIM");
        loaded.TargetSnapshot.Should().NotBeNull();
        loaded.TargetSnapshot!.FirmwareType.Should().Be("UEFI");
        loaded.TargetSnapshot.Disks.Should().ContainSingle();
        loaded.TargetSnapshot.Volumes.Should().ContainSingle(v => v.FileSystemLabel == "WINDOWS");
        loaded.TargetSnapshot.EspCandidates.Should().ContainSingle(c => c.DriveLetter == "S:");
    }

    [Fact]
    public void TryLoadLatest_Returns_MostRecentlyUpdated()
    {
        var store = new DeploymentDraftStore(_root);
        var older = SampleDraft("deploy-20261220-100000");
        var newer = SampleDraft("deploy-20261220-110000");
        store.Save(older);
        Thread.Sleep(20);
        store.Save(newer);

        var latest = store.TryLoadLatest(out var error);

        error.Should().BeNull();
        latest!.JobId.Should().Be("deploy-20261220-110000");
    }

    [Fact]
    public void TryLoad_Missing_ReturnsNullWithError()
    {
        var store = new DeploymentDraftStore(_root);

        var loaded = store.TryLoad("nope", out var error);

        loaded.Should().BeNull();
        error.Should().Contain("草稿不存在");
    }

    [Fact]
    public void TryLoad_CorruptJson_ReturnsNullWithError()
    {
        var store = new DeploymentDraftStore(_root);
        var path = store.GetDraftPath("broken");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ not-json");

        var loaded = store.TryLoad("broken", out var error);

        loaded.Should().BeNull();
        error.Should().Contain("解析失败");
    }

    [Fact]
    public void TryLoadLatest_EmptyRoot_ReturnsNull()
    {
        var store = new DeploymentDraftStore(_root);

        store.TryLoadLatest(out var error).Should().BeNull();
        error.Should().BeNull();
    }

    [Fact]
    public void Save_And_TryLoad_RoundTrips_AdvancedConfig()
    {
        var store = new DeploymentDraftStore(_root);
        var draft = DeploymentDraft.CreateDefault();
        draft.Account.UserName = "admin";
        draft.Account.AddToAdministrators = false;
        draft.DeviceName.ComputerName = "PC-01";
        draft.DomainJoin.IsJoinEnabled = true;
        draft.DomainJoin.Mode = "OnlineSpecialize";
        draft.DomainJoin.Domain = "contoso.local";
        draft.DomainJoin.OuPath = "OU=PC,DC=contoso,DC=local";
        draft.DomainJoin.UserName = "joiner";
        draft.Network.IsStaticIpEnabled = true;
        draft.Network.MacAddress = "AA-BB-CC-DD-EE-FF";
        draft.Network.IpAddress = "192.168.1.20";
        draft.Network.SubnetMask = "255.255.255.0";
        draft.Network.Gateway = "192.168.1.1";
        draft.Network.DnsSource = "Custom";
        draft.Network.CustomDnsServers = "8.8.8.8,1.1.1.1";
        draft.Optimization.Debloat = new DebloatSelection(
            true,
            ["bingnews"],
            true,
            ["telemetry"],
            true,
            ["tamperProtection"]);
        var catalog = new OptimizeCatalogSelection();
        catalog.EnabledItems.Add("item-1");
        catalog.ComboOptions["combo-1"] = "opt-a";
        draft.Optimization.Catalog = catalog;
        draft.Optimization.OemEnabled = false;
        draft.Optimization.ImmunityEnabled = false;

        store.Save(draft);
        var loaded = store.TryLoad("draft", out var error);

        error.Should().BeNull();
        loaded!.Account.UserName.Should().Be("admin");
        loaded.Account.AddToAdministrators.Should().BeFalse();
        loaded.DeviceName.ComputerName.Should().Be("PC-01");
        loaded.DomainJoin.IsJoinEnabled.Should().BeTrue();
        loaded.DomainJoin.Mode.Should().Be("OnlineSpecialize");
        loaded.DomainJoin.Domain.Should().Be("contoso.local");
        loaded.DomainJoin.OuPath.Should().Be("OU=PC,DC=contoso,DC=local");
        loaded.DomainJoin.UserName.Should().Be("joiner");
        loaded.Network.IsStaticIpEnabled.Should().BeTrue();
        loaded.Network.IpAddress.Should().Be("192.168.1.20");
        loaded.Network.DnsSource.Should().Be("Custom");
        loaded.Network.CustomDnsServers.Should().Be("8.8.8.8,1.1.1.1");
        loaded.Optimization.Debloat.Should().BeEquivalentTo(draft.Optimization.Debloat);
        loaded.Optimization.Catalog!.EnabledItems.Should().Equal("item-1");
        loaded.Optimization.Catalog.ComboOptions.Should().ContainKey("combo-1").WhoseValue.Should().Be("opt-a");
        loaded.Optimization.OemEnabled.Should().BeFalse();
        loaded.Optimization.ImmunityEnabled.Should().BeFalse();
    }

    [Fact]
    public void Save_And_TryLoad_RoundTrips_OptimizationConfiguredFlags_And_EmptyCatalog()
    {
        var store = new DeploymentDraftStore(_root);
        var draft = DeploymentDraft.CreateDefault();
        draft.Optimization.DebloatConfigured = true;
        draft.Optimization.CatalogConfigured = true;
        draft.Optimization.Catalog = new OptimizeCatalogSelection();

        store.Save(draft);
        var loaded = store.TryLoad("draft", out var error);

        error.Should().BeNull();
        loaded!.Optimization.DebloatConfigured.Should().BeTrue();
        loaded.Optimization.CatalogConfigured.Should().BeTrue();
        loaded.Optimization.Catalog.Should().NotBeNull();
        loaded.Optimization.Catalog!.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void CreateDefault_LeavesSoftwareSelectionUnconfigured()
    {
        var draft = DeploymentDraft.CreateDefault();

        draft.SoftwareSelection.Should().BeNull();
    }

    [Fact]
    public void Save_And_TryLoad_RoundTrips_SoftwareSelection()
    {
        var store = new DeploymentDraftStore(_root);
        var selected = SampleDraft("draft");
        selected.SoftwareSelection = ["vcredist-2005-x86", "7zip"];
        var none = SampleDraft("explicit-none");
        none.SoftwareSelection = [];

        store.Save(selected);
        store.Save(none);

        var loadedSelected = store.TryLoad("draft", out var selectedError);
        var loadedNone = store.TryLoad("explicit-none", out var noneError);

        selectedError.Should().BeNull();
        noneError.Should().BeNull();
        loadedSelected!.SoftwareSelection.Should().Equal("vcredist-2005-x86", "7zip");
        loadedNone!.SoftwareSelection.Should().NotBeNull();
        loadedNone.SoftwareSelection.Should().BeEmpty();
    }

    private static DeploymentDraft SampleDraft(string jobId) => new()
    {
        JobId = jobId,
        ImageFilePath = @"C:\ProgramData\DesktopOps\cache\images\win11.iso",
        ImageFileName = "Win11.iso",
        ImageSha256 = new string('a', 64),
        ImageSizeBytes = 5L * 1024 * 1024 * 1024,
        ImageSourceKind = ImageSourceKind.LocalFile,
        ImageSourceDisplay = "本地文件",
        SelectedIndex = 2,
        SelectedIndexName = "Windows 11 专业版",
        TargetDiskNumber = 0,
        TargetPartitionNumber = 3,
        TargetEspPartitionNumber = 1,
        TargetIsReady = true,
        TargetSummary = "磁盘 0 分区 3",
        TargetSnapshot = new EspProbeSnapshot(
            "PC",
            "C:",
            "UEFI",
            DateTimeOffset.Parse("2026-12-20T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            [new ProbeDisk(0, "Disk", "GPT", true, true, 500L * 1024 * 1024 * 1024, false)],
            [new ProbePartition(0, 3, 63L * 1024 * 1024 * 1024, 0, "Basic", null, ["C:"])],
            [new ProbeVolume("C:", "NTFS", "WINDOWS", 63L * 1024 * 1024 * 1024, 10L * 1024 * 1024 * 1024, @"C:\")],
            [new EspCandidate(0, 1, 100L * 1024 * 1024, "FAT32", true, "S:", "ESP")]),
        CarrierKindIndex = 1,
        CarrierPath = @"D:\FirPE.iso",
        PayloadDirectory = @"C:\payload",
        InjectedWimPath = @"C:\ProgramData\DesktopOps\pe-builds\x\DesktopOps-PE.WIM",
        InjectedSdiPath = @"C:\ProgramData\DesktopOps\pe-builds\x\BOOT.SDI",
        StagingDirectory = @"C:\DesktopOpsPE",
        Description = "测试",
        ModeIndex = 2,
        RebootOnSuccess = true,
        EmitFirstBootEvidence = true,
        Force = false,
        ConfirmToken = "DEPLOY-R-0-3-WINDOWS-63",
        BcdToken = "BCD-OVERWRITE-OK"
    };
}
