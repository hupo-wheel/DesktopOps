using System.Diagnostics;
using System.Security.Cryptography;
using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Security;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Security;

public sealed class BcdApprovalSecurityTests
{
    private static readonly DateTimeOffset Now =
        DateTimeOffset.Parse("2026-12-30T04:00:00+00:00", System.Globalization.CultureInfo.InvariantCulture);

    private static BcdApprovalContext Context(string planSha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")
        => new(planSha, "job-1", 0, 3, 1, BcdBootMode.Uefi);

    [Fact]
    public void CngKeyPolicy_Uses_ForceHighProtection_NoExport_MachineKey()
    {
        var parameters = CngBcdApprovalKeyPolicy.CreateParameters((nint)0x1234);

        CngBcdApprovalKeyPolicy.KeyName.Should().Be("DesktopOps-BcdApproval-v1");
        CngBcdApprovalKeyPolicy.ProtectionLevel.Should().Be(CngUIProtectionLevels.ForceHighProtection);
        parameters.ExportPolicy.Should().Be(CngExportPolicies.None);
        parameters.KeyCreationOptions.Should().Be(CngKeyCreationOptions.MachineKey);
        parameters.KeyUsage.Should().Be(CngKeyUsages.Signing);
        parameters.Provider.Should().Be(CngProvider.MicrosoftSoftwareKeyStorageProvider);
        parameters.ParentWindowHandle.Should().Be((nint)0x1234);
        parameters.UIPolicy.Should().NotBeNull();
        parameters.UIPolicy!.ProtectionLevel.Should().Be(CngUIProtectionLevels.ForceHighProtection);
    }

    [Fact]
    public void CngUnattendedKeyPolicy_Uses_NoUi_NoExport_MachineKey_And_SeparateKeyName()
    {
        var parameters = CngBcdApprovalKeyPolicy.CreateUnattendedParameters();

        CngBcdApprovalKeyPolicy.UnattendedKeyName.Should().Be("DesktopOps-BcdApproval-Auto-v1");
        CngBcdApprovalKeyPolicy.GetKeyName(BcdApprovalProtectionMode.Unattended)
            .Should().Be(CngBcdApprovalKeyPolicy.UnattendedKeyName);
        CngBcdApprovalKeyPolicy.GetKeyName(BcdApprovalProtectionMode.Interactive)
            .Should().Be(CngBcdApprovalKeyPolicy.KeyName);
        parameters.ExportPolicy.Should().Be(CngExportPolicies.None);
        parameters.KeyCreationOptions.Should().Be(CngKeyCreationOptions.MachineKey);
        parameters.KeyUsage.Should().Be(CngKeyUsages.Signing);
        parameters.Provider.Should().Be(CngProvider.MicrosoftSoftwareKeyStorageProvider);
        parameters.UIPolicy.Should().BeNull();
        parameters.ParentWindowHandle.Should().Be((nint)0);
    }

    [Fact]
    public void TrustAnchor_AutoPath_IsDistinct_From_ManualPath()
    {
        BcdTrustAnchorStore.GetStagedTrustPath("C:\\stage", unattended: true)
            .Should().EndWith("security\\" + BcdTrustAnchorStore.AutoTrustFileName);
        BcdTrustAnchorStore.GetStagedTrustPath("C:\\stage")
            .Should().EndWith("security\\" + BcdTrustAnchorStore.TrustFileName);
    }

    [Fact]
    public void BuildPublicKeyBlobFromParameters_Matches_Cng_Export()
    {
        using var key = new BcdApprovalTestKey();
        using var imported = CngKey.Import(key.PublicKeyBlob, CngKeyBlobFormat.EccPublicBlob);
        using var ecdsa = new ECDsaCng(imported);

        var built = BcdTrustAnchorStore.BuildPublicKeyBlobFromParameters(ecdsa.ExportParameters(false));

        built.Should().Equal(key.PublicKeyBlob);
        built.Should().HaveCount(BcdApprovalEnvelope.PublicKeyBlobLength);
    }

    [Fact]
    public void TrustAnchor_Loads_Valid_Blob_And_Verifies_Envelope()
    {
        using var key = new BcdApprovalTestKey();
        using var otherKey = new BcdApprovalTestKey();
        using var workspace = new TestWorkspace();
        var path = key.WriteTrustFile(workspace.Root);

        var anchor = BcdTrustAnchorStore.Load(path, out var error);

        error.Should().BeNull();
        anchor.Should().NotBeNull();
        anchor!.KeyId.Should().Be(key.KeyId);

        var context = Context();
        var token = key.Sign(context, Now);
        anchor.Verify(token, context, Now).Valid.Should().BeTrue();

        anchor.Verify(token, context, Now.AddMinutes(11)).Errors
            .Should().Contain(item => item.Contains("已过期"));
        anchor.Verify(token, Context(new string('b', 64)), Now).Valid.Should().BeFalse();
        anchor.Verify(otherKey.Sign(context, Now), context, Now).Errors
            .Should().Contain(item => item.Contains("keyId"));
        anchor.Verify("BCD-OVERWRITE-OK", context, Now).Errors
            .Should().Contain(item => item.Contains("已废弃"));
        anchor.Verify(token[..^2] + "xx", context, Now).Valid.Should().BeFalse();
    }

    [Fact]
    public void Auto_Trust_Anchor_Extends_Validity_Manual_Anchor_Keeps_Short_Window()
    {
        using var key = new BcdApprovalTestKey();
        using var workspace = new TestWorkspace();
        var manualPath = key.WriteTrustFile(workspace.Root);
        var autoPath = BcdTrustAnchorStore.GetStagedTrustPath(workspace.Root, unattended: true);

        var autoAnchor = BcdTrustAnchorStore.Load(autoPath, out var autoError);
        var manualAnchor = BcdTrustAnchorStore.Load(manualPath, out var manualError);

        autoError.Should().BeNull();
        manualError.Should().BeNull();
        autoAnchor!.Unattended.Should().BeTrue();
        manualAnchor!.Unattended.Should().BeFalse();
        autoAnchor.MaxValidity.Should().Be(BcdApprovalEnvelope.UnattendedMaxValidity);
        manualAnchor.MaxValidity.Should().Be(BcdApprovalEnvelope.MaxValidity);

        var context = Context();
        var token = key.Sign(context, Now, TimeSpan.FromMinutes(30));

        // 主机端确认后走一次性重启进 PE：无人值守锚必须活过 PE 载入耗时。
        autoAnchor.Verify(token, context, Now.AddMinutes(29)).Valid.Should().BeTrue();
        manualAnchor.Verify(token, context, Now).Errors
            .Should().Contain(item => item.Contains("信任锚上限"));
    }

    [Fact]
    public void TrustAnchor_Load_Rejects_Missing_Size_And_Invalid_Blob()
    {
        using var workspace = new TestWorkspace();
        BcdTrustAnchorStore.Load(Path.Combine(workspace.Root, "missing.pub"), out var missing)
            .Should().BeNull();
        missing.Should().Contain("未找到");

        var tiny = workspace.CreateFile("tiny.pub", "12345678");
        BcdTrustAnchorStore.Load(tiny, out var tinyError).Should().BeNull();
        tinyError.Should().Contain("大小非法");

        var hugePath = Path.Combine(workspace.Root, "huge.pub");
        File.WriteAllBytes(hugePath, new byte[129]);
        BcdTrustAnchorStore.Load(hugePath, out var hugeError).Should().BeNull();
        hugeError.Should().Contain("大小非法");

        var wrongLength = Path.Combine(workspace.Root, "wrong-length.pub");
        File.WriteAllBytes(wrongLength, new byte[70]);
        BcdTrustAnchorStore.Load(wrongLength, out var lengthError).Should().BeNull();
        lengthError.Should().Contain("72 字节");

        var invalidBlob = Path.Combine(workspace.Root, "invalid.pub");
        File.WriteAllBytes(invalidBlob, new byte[72]);
        BcdTrustAnchorStore.Load(invalidBlob, out var blobError).Should().BeNull();
        blobError.Should().Contain("不是合法的 CNG 公钥 blob");
    }

    [Fact]
    public void TrustAnchor_Load_Rejects_ReparsePoint_Directory()
    {
        using var workspace = new TestWorkspace();
        using var key = new BcdApprovalTestKey();
        var real = workspace.CreateDirectory("real");
        key.WriteTrustFile(real);
        var link = Path.Combine(workspace.Root, "link");
        CreateJunction(link, real);
        try
        {
            var viaLink = Path.Combine(link, BcdTrustAnchorStore.TrustRelativeDirectory, BcdTrustAnchorStore.TrustFileName);
            BcdTrustAnchorStore.Load(viaLink, out var error).Should().BeNull();
            error.Should().Contain("重解析点");
        }
        finally
        {
            Directory.Delete(link, recursive: false);
        }
    }

    [Fact]
    public void ConsumptionStore_FirstWrite_Is_Idempotent_For_SameJob()
    {
        using var workspace = new TestWorkspace();
        var ledger = Path.Combine(workspace.Root, "esp", "bcd-approval-consumed.json");
        var planSha = new string('a', 64);

        var first = BcdApprovalConsumptionStore.Consume(ledger, "nonce-1", planSha, "job-1", Now);

        first.Succeeded.Should().BeTrue();
        first.AlreadyConsumedBySameJob.Should().BeFalse();
        first.Error.Should().BeNull();
        var record = BcdApprovalConsumptionStore.TryRead(ledger);
        record.Should().NotBeNull();
        record!.Nonce.Should().Be("nonce-1");
        record.PlanSha256.Should().Be(planSha);
        record.JobId.Should().Be("job-1");
        record.ConsumedAtUtc.Should().Be(Now.ToUniversalTime());

        var retry = BcdApprovalConsumptionStore.Consume(ledger, "nonce-1", planSha, "job-1", Now.AddMinutes(1));

        retry.Succeeded.Should().BeTrue();
        retry.AlreadyConsumedBySameJob.Should().BeTrue();
        BcdApprovalConsumptionStore.TryRead(ledger)!.ConsumedAtUtc.Should().Be(Now.ToUniversalTime());
    }

    [Fact]
    public void ConsumptionStore_Rejects_CrossJob_And_CrossPlan_Replay()
    {
        using var workspace = new TestWorkspace();
        var ledger = Path.Combine(workspace.Root, "consumed.json");
        var planSha = new string('a', 64);
        BcdApprovalConsumptionStore.Consume(ledger, "nonce-1", planSha, "job-1", Now).Succeeded.Should().BeTrue();

        var otherJob = BcdApprovalConsumptionStore.Consume(ledger, "nonce-1", planSha, "job-2", Now);
        otherJob.Succeeded.Should().BeFalse();
        otherJob.Error.Should().Contain("重放");

        var otherPlan = BcdApprovalConsumptionStore.Consume(ledger, "nonce-1", new string('b', 64), "job-1", Now);
        otherPlan.Succeeded.Should().BeFalse();
        otherPlan.Error.Should().Contain("重放");

        BcdApprovalConsumptionStore.TryRead(ledger)!.JobId.Should().Be("job-1");
    }

    [Fact]
    public void ConsumptionStore_SameJob_NewNonce_Overwrites_Ledger()
    {
        using var workspace = new TestWorkspace();
        var ledger = Path.Combine(workspace.Root, "consumed.json");
        var planSha = new string('a', 64);
        BcdApprovalConsumptionStore.Consume(ledger, "nonce-1", planSha, "job-1", Now).Succeeded.Should().BeTrue();

        var second = BcdApprovalConsumptionStore.Consume(ledger, "nonce-2", planSha, "job-1", Now.AddMinutes(2));

        second.Succeeded.Should().BeTrue();
        second.AlreadyConsumedBySameJob.Should().BeFalse();
        BcdApprovalConsumptionStore.TryRead(ledger)!.Nonce.Should().Be("nonce-2");
    }

    [Fact]
    public void ConsumptionStore_Corrupt_Or_Incomplete_Ledger_FailsClosed()
    {
        using var workspace = new TestWorkspace();
        var corrupt = workspace.CreateFile("corrupt.json", "{ not json");
        var corruptResult = BcdApprovalConsumptionStore.Consume(corrupt, "nonce-1", new string('a', 64), "job-1", Now);
        corruptResult.Succeeded.Should().BeFalse();
        corruptResult.Error.Should().Contain("无法读取或已损坏");

        var incomplete = workspace.CreateFile("incomplete.json", "{\"nonce\":\"only-nonce\"}");
        var incompleteResult = BcdApprovalConsumptionStore.Consume(incomplete, "nonce-1", new string('a', 64), "job-1", Now);
        incompleteResult.Succeeded.Should().BeFalse();
        incompleteResult.Error.Should().Contain("不完整");
    }

    [Fact]
    public void ConsumptionStore_WriteFailure_FailsClosed_Without_Leftovers()
    {
        using var workspace = new TestWorkspace();
        var blocker = workspace.CreateFile("blocker", "x");
        var ledger = Path.Combine(blocker, "consumed.json");

        var result = BcdApprovalConsumptionStore.Consume(ledger, "nonce-1", new string('a', 64), "job-1", Now);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().Contain("fail-closed");
        File.Exists(blocker).Should().BeTrue();
        Directory.GetFiles(workspace.Root, "*.tmp-*").Should().BeEmpty();
    }

    private static void CreateJunction(string linkPath, string targetPath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c mklink /J \"" + linkPath + "\" \"" + targetPath + "\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(startInfo)!;
        process.WaitForExit(15000).Should().BeTrue();
        process.ExitCode.Should().Be(0, "mklink /J 是测试夹具创建目录联接的必要步骤");
    }
}
