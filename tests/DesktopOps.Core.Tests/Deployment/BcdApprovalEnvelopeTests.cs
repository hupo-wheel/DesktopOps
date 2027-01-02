using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DesktopOps.Core.Deployment;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Deployment;

public sealed class BcdApprovalEnvelopeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions CamelOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private sealed class Fixture : IDisposable
    {
        public Fixture()
        {
            Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            PublicKeyBlob = Key.ExportSubjectPublicKeyInfo();
            KeyId = BcdApprovalEnvelope.ComputeKeyId(PublicKeyBlob);
            Context = new BcdApprovalContext(
                new string('a', 64),
                "job-001",
                0,
                3,
                1,
                BcdBootMode.Uefi);
        }

        public ECDsa Key { get; }

        public byte[] PublicKeyBlob { get; }

        public string KeyId { get; }

        public BcdApprovalContext Context { get; }

        public string Token { get; set; } = string.Empty;

        public string Sign(BcdApprovalContext? context = null, DateTimeOffset? issued = null, TimeSpan? validity = null, string? nonce = null)
        {
            var payload = BcdApprovalEnvelope.CreatePayload(
                context ?? Context,
                KeyId,
                issued ?? Now,
                (issued ?? Now).Add(validity ?? TimeSpan.FromMinutes(5)),
                nonce);
            Token = BcdApprovalEnvelope.Sign(payload, Key);
            return Token;
        }

        public void Dispose() => Key.Dispose();
    }

    [Fact]
    public void Sign_And_Verify_RoundTrips()
    {
        using var fixture = new Fixture();
        var token = fixture.Sign();

        token.Should().StartWith("BCDSIG-v1.");
        var parse = BcdApprovalEnvelope.Parse(token);
        parse.Valid.Should().BeTrue();
        parse.Payload!.Action.Should().Be("BCD-OVERWRITE");
        parse.Payload.BootMode.Should().Be("uefi");
        parse.Payload.EspPartitionNumber.Should().Be(1);

        var verification = BcdApprovalEnvelope.Verify(
            token, fixture.KeyId, fixture.Key, fixture.Context, Now.AddMinutes(1));
        verification.Valid.Should().BeTrue();
        verification.Errors.Should().BeEmpty();
        verification.Payload!.Nonce.Should().Be(parse.Payload.Nonce);
    }

    [Fact]
    public void Legacy_Static_Token_Is_Rejected_With_Migration_Error()
    {
        using var fixture = new Fixture();

        var parse = BcdApprovalEnvelope.Parse("BCD-OVERWRITE-OK");
        parse.Valid.Should().BeFalse();
        parse.Errors.Should().Contain(error => error.Contains("已废弃"));

        var verification = BcdApprovalEnvelope.Verify(
            "BCD-OVERWRITE-OK", fixture.KeyId, fixture.Key, fixture.Context, Now);
        verification.Valid.Should().BeFalse();
        verification.Errors.Should().Contain(error => error.Contains("BCDSIG-v1"));
    }

    [Fact]
    public void Tampered_Payload_Is_Rejected()
    {
        using var fixture = new Fixture();
        var token = fixture.Sign();
        var parts = token.Split('.');

        var payloadJson = Encoding.UTF8.GetString(Base64UrlDecode(parts[1]));
        var tampered = payloadJson.Replace("\"diskNumber\":0", "\"diskNumber\":1", StringComparison.Ordinal);
        var tamperedToken = parts[0] + "." + Base64UrlEncode(Encoding.UTF8.GetBytes(tampered)) + "." + parts[2];

        var verification = BcdApprovalEnvelope.Verify(
            tamperedToken, fixture.KeyId, fixture.Key, fixture.Context, Now);
        verification.Valid.Should().BeFalse();
        verification.Errors.Should().Contain(error => error.Contains("签名校验失败"));
    }

    [Fact]
    public void Payload_Tamper_With_Recomputed_Valid_Signature_Still_Fails_Binding()
    {
        using var fixture = new Fixture();
        var token = fixture.Sign();
        var parts = token.Split('.');
        var payloadJson = Encoding.UTF8.GetString(Base64UrlDecode(parts[1]));
        var tamperedJson = payloadJson.Replace("\"diskNumber\":0", "\"diskNumber\":1", StringComparison.Ordinal);
        var tamperedBytes = Encoding.UTF8.GetBytes(tamperedJson);
        var signature = fixture.Key.SignData(
            tamperedBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var tamperedToken = parts[0] + "." + Base64UrlEncode(tamperedBytes) + "." + Base64UrlEncode(signature);

        var verification = BcdApprovalEnvelope.Verify(
            tamperedToken, fixture.KeyId, fixture.Key, fixture.Context, Now);
        verification.Valid.Should().BeFalse();
        verification.Errors.Should().Contain(error => error.Contains("目标磁盘/分区"));
    }

    [Fact]
    public void Wrong_Key_Is_Rejected()
    {
        using var fixture = new Fixture();
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var token = fixture.Sign();

        var verification = BcdApprovalEnvelope.Verify(token, fixture.KeyId, other, fixture.Context, Now);
        verification.Valid.Should().BeFalse();
        verification.Errors.Should().Contain(error => error.Contains("签名校验失败"));
    }

    [Fact]
    public void Wrong_KeyId_Is_Rejected()
    {
        using var fixture = new Fixture();
        var token = fixture.Sign();

        var verification = BcdApprovalEnvelope.Verify(
            token, new string('b', 64), fixture.Key, fixture.Context, Now);
        verification.Valid.Should().BeFalse();
        verification.Errors.Should().Contain(error => error.Contains("keyId"));
    }

    [Fact]
    public void Context_Mismatch_Is_Rejected_For_Hash_Job_Disk_Partition_Esp_And_BootMode()
    {
        using var fixture = new Fixture();
        var token = fixture.Sign();

        var cases = new (BcdApprovalContext Context, string ErrorPart)[]
        {
            (fixture.Context with { PlanSha256 = new string('b', 64) }, "计划哈希"),
            (fixture.Context with { JobId = "other-job" }, "jobId"),
            (fixture.Context with { DiskNumber = 1 }, "目标磁盘/分区"),
            (fixture.Context with { WindowsPartitionNumber = 4 }, "目标磁盘/分区"),
            (fixture.Context with { EspPartitionNumber = 2 }, "目标磁盘/分区"),
            (fixture.Context with { BootMode = BcdBootMode.Legacy }, "引导固件模式")
        };

        foreach (var (context, errorPart) in cases)
        {
            var verification = BcdApprovalEnvelope.Verify(token, fixture.KeyId, fixture.Key, context, Now);
            verification.Valid.Should().BeFalse();
            verification.Errors.Should().Contain(error => error.Contains(errorPart));
        }
    }

    [Fact]
    public void Expired_And_Future_Issued_Tokens_Are_Rejected()
    {
        using var fixture = new Fixture();
        var token = fixture.Sign(validity: TimeSpan.FromMinutes(5));

        BcdApprovalEnvelope.Verify(token, fixture.KeyId, fixture.Key, fixture.Context, Now.AddMinutes(5))
            .Errors.Should().Contain(error => error.Contains("已过期"));
        BcdApprovalEnvelope.Verify(token, fixture.KeyId, fixture.Key, fixture.Context, Now.AddMinutes(6))
            .Valid.Should().BeFalse();

        var future = new Fixture();
        using (future)
        {
            var futureToken = future.Sign(issued: Now.AddMinutes(3));
            BcdApprovalEnvelope.Verify(futureToken, future.KeyId, future.Key, future.Context, Now)
                .Errors.Should().Contain(error => error.Contains("晚于当前时间"));
        }
    }

    [Fact]
    public void Validity_Longer_Than_Hard_Cap_Is_Rejected_At_Creation()
    {
        using var fixture = new Fixture();

        var act = () => fixture.Sign(validity: TimeSpan.FromMinutes(46));

        act.Should().Throw<ArgumentException>().WithMessage("*45 分钟*");
    }

    [Fact]
    public void Validity_Over_Trust_Anchor_Policy_Is_Rejected_At_Verify()
    {
        using var fixture = new Fixture();
        var token = fixture.Sign(validity: TimeSpan.FromMinutes(30));

        // 人工锚（缺省上限 10 分钟）不接受 30 分钟信封；无人值守机器锚（45 分钟）接受，且仍受自身到期约束。
        BcdApprovalEnvelope.Verify(token, fixture.KeyId, fixture.Key, fixture.Context, Now)
            .Errors.Should().Contain(error => error.Contains("信任锚上限"));
        BcdApprovalEnvelope.Verify(
                token, fixture.KeyId, fixture.Key, fixture.Context, Now, BcdApprovalEnvelope.UnattendedMaxValidity)
            .Valid.Should().BeTrue();
        BcdApprovalEnvelope.Verify(
                token, fixture.KeyId, fixture.Key, fixture.Context,
                Now.AddMinutes(30), BcdApprovalEnvelope.UnattendedMaxValidity)
            .Errors.Should().Contain(error => error.Contains("已过期"));
    }

    [Fact]
    public void Non_Canonical_Or_Malformed_Tokens_Are_Rejected()
    {
        using var fixture = new Fixture();
        var token = fixture.Sign();
        var parts = token.Split('.');

        BcdApprovalEnvelope.Parse("BCDSIG-v1.abc").Valid.Should().BeFalse();
        BcdApprovalEnvelope.Parse("BCDSIG-v2." + parts[1] + "." + parts[2]).Valid.Should().BeFalse();
        BcdApprovalEnvelope.Parse(parts[0] + "." + parts[1] + "=." + parts[2]).Valid.Should().BeFalse();
        BcdApprovalEnvelope.Parse(parts[0] + "." + parts[1] + "." + parts[2] + "A").Valid.Should().BeFalse();
        BcdApprovalEnvelope.Parse(null).Valid.Should().BeFalse();
        BcdApprovalEnvelope.Parse(new string('x', BcdApprovalEnvelope.MaxTokenLength + 1)).Valid.Should().BeFalse();

        // 任意非规范负载（改键名/非固定顺序）都必须按非规范格式拒绝。
        var payload = Encoding.UTF8.GetString(Base64UrlDecode(parts[1]));
        payload.Should().Contain("\"schemaVersion\":1");
        var nonCanonicalToken = parts[0] + "." + Base64UrlEncode(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["z"] = 1
            }))) + "." + parts[2];
        BcdApprovalEnvelope.Parse(nonCanonicalToken).Valid.Should().BeFalse();
    }

    [Fact]
    public void Payload_Rejects_Invalid_JobId_Nonce_And_Offsets()
    {
        using var fixture = new Fixture();

        var actNonce = () => BcdApprovalEnvelope.CreatePayload(
            fixture.Context, fixture.KeyId, Now, Now.AddMinutes(5), "not-a-16-byte-nonce");
        actNonce.Should().Throw<ArgumentException>();

        var actJob = () => BcdApprovalEnvelope.CreatePayload(
            fixture.Context with { JobId = "bad\njob" }, fixture.KeyId, Now, Now.AddMinutes(5));
        actJob.Should().Throw<ArgumentException>();

        var payload = BcdApprovalEnvelope.CreatePayload(
            fixture.Context, fixture.KeyId, Now, Now.AddMinutes(5));
        var tampered = payload with { ExpiresAtUtc = payload.ExpiresAtUtc.ToOffset(TimeSpan.FromHours(8)) };
        var token = BcdApprovalEnvelope.Sign(payload, fixture.Key);
        var tamperedToken = ReplacePayload(token, tampered);
        BcdApprovalEnvelope.Parse(tamperedToken).Valid.Should().BeFalse();
    }

    private static string ReplacePayload(string token, BcdApprovalPayload payload)
    {
        var parts = token.Split('.');
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, CamelOptions);
        return parts[0] + "." + Base64UrlEncode(json) + "." + parts[2];
    }

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - (value.Length % 4)) % 4);
        return Convert.FromBase64String(padded);
    }

    private static string Base64UrlEncode(byte[] value)
        => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
