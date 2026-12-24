using System.Text;
using DesktopOps.Core.Images;
using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class FirmwareLicenseProbeTests
{
    private const string SampleKey = "ABCDE-12345-FGHIJ-67890-KLMNO";

    private static byte[] BuildAcpiTable(
        string signature,
        byte[]? body = null,
        string? oemId = null,
        string? oemTableId = null)
    {
        body ??= [];
        var length = 36 + body.Length;
        var table = new byte[length];
        Encoding.ASCII.GetBytes(signature, table.AsSpan(0, 4));
        BitConverter.GetBytes((uint)length).CopyTo(table, 4);
        table[8] = 2;
        if (oemId is not null)
        {
            Encoding.ASCII.GetBytes(oemId, table.AsSpan(10, Math.Min(6, oemId.Length)));
        }

        if (oemTableId is not null)
        {
            Encoding.ASCII.GetBytes(oemTableId, table.AsSpan(16, Math.Min(8, oemTableId.Length)));
        }

        body.CopyTo(table, 36);
        return table;
    }

    private static byte[] BuildMsdmTable(string key)
    {
        var keyBytes = Encoding.ASCII.GetBytes(key);
        var body = new byte[12 + keyBytes.Length];
        body[0] = 1;
        body[4] = 1;
        BitConverter.GetBytes((uint)keyBytes.Length).CopyTo(body, 8);
        keyBytes.CopyTo(body, 12);
        return BuildAcpiTable("MSDM", body, "LENOVO", "MSDM");
    }

    [Fact]
    public void ParseTables_Extracts_Msdm_Key_And_Slic_OemId()
    {
        var tables = new[]
        {
            BuildMsdmTable(SampleKey),
            BuildAcpiTable("SLIC", new byte[40], "LENOVO", "SLIC-MPC")
        };

        var result = AcpiFirmwareTableParser.ParseTables(tables);

        result.ProbeSucceeded.Should().BeTrue();
        result.HasMsdm.Should().BeTrue();
        result.MsdmProductKey.Should().Be(SampleKey);
        result.HasSlic.Should().BeTrue();
        result.SlicOemId.Should().Be("LENOVO SLIC-MPC");
    }

    [Fact]
    public void ParseTables_Ignores_Invalid_Or_Unrelated_Tables()
    {
        var malformed = BuildAcpiTable("MSDM", Encoding.ASCII.GetBytes(SampleKey));
        BitConverter.GetBytes((uint)9999).CopyTo(malformed, 4);

        var result = AcpiFirmwareTableParser.ParseTables(
        [
            [],
            new byte[10],
            malformed,
            BuildAcpiTable("FACP", new byte[8])
        ]);

        result.ProbeSucceeded.Should().BeTrue();
        result.HasMsdm.Should().BeFalse();
        result.HasSlic.Should().BeFalse();
        result.MsdmProductKey.Should().BeNull();
    }

    [Fact]
    public void ParseTables_Without_MsdM_Key_Still_Reports_Msdm_Table()
    {
        var result = AcpiFirmwareTableParser.ParseTables([BuildMsdmTable(string.Empty)]);

        result.HasMsdm.Should().BeTrue();
        result.MsdmProductKey.Should().BeNull();
    }

    [Fact]
    public void LicensingProductParser_Matches_Last5_And_Prefers_Licensed_Product()
    {
        const string output = """
            DESKTOPOPS_LIC=KL MNO|0|Windows(R), Home edition|OEM_DM channel
            DESKTOPOPS_LIC=KLMNO|1|Windows(R), Professional edition|OEM_DM channel
            DESKTOPOPS_LIC=XXXXX|1|Windows(R), Enterprise edition|Volume
            """;

        var edition = LicensingProductParser.FindEditionForProductKey(SampleKey, output);

        edition.Should().Be(WindowsEditionKind.Professional);
    }

    [Fact]
    public void LicensingProductParser_Returns_Unknown_When_No_PartialKey_Match()
    {
        const string output = "DESKTOPOPS_LIC=ZZZZZ|1|Windows(R), Enterprise edition|Volume";

        LicensingProductParser.FindEditionForProductKey(SampleKey, output)
            .Should().Be(WindowsEditionKind.Unknown);
        LicensingProductParser.FindEditionForProductKey(null, output)
            .Should().Be(WindowsEditionKind.Unknown);
        LicensingProductParser.FindEditionForProductKey(SampleKey, null)
            .Should().Be(WindowsEditionKind.Unknown);
    }

    [Fact]
    public void Generic_Key_Manifest_Resolves_Edition()
    {
        const string yaml = """
            schemaVersion: 1
            kind: 'oem.license-edition-keys'
            keys:
              - edition: 'Enterprise'
                keys:
                  - 'NPPR9-FWDCX-D2C8J-H872K-2YT43'
            """;
        var manifest = LicenseEditionKeyLoader.Parse(yaml, "license-edition-keys.yaml");
        var store = LicenseEditionKeyStore.FromManifest(manifest);

        store.TryResolve("nppr9-fwdcx-d2c8j-h872k-2yt43", out var edition).Should().BeTrue();
        edition.Should().Be(WindowsEditionKind.Enterprise);
        store.TryResolve(SampleKey, out _).Should().BeFalse();
    }

    [Fact]
    public void Generic_Key_Manifest_Rejects_Invalid_Content()
    {
        const string wrongKind = """
            schemaVersion: 1
            kind: 'other'
            keys:
              - edition: 'Enterprise'
                keys: ['A']
            """;
        const string unknownEdition = """
            schemaVersion: 1
            kind: 'oem.license-edition-keys'
            keys:
              - edition: 'NotAnEdition'
                keys: ['A']
            """;

        var actWrongKind = () => LicenseEditionKeyLoader.Parse(wrongKind, "x.yaml");
        var actUnknownEdition = () => LicenseEditionKeyLoader.Parse(unknownEdition, "x.yaml");

        actWrongKind.Should().Throw<InvalidDataException>();
        actUnknownEdition.Should().Throw<InvalidDataException>();
    }

    private sealed class FakeTableSource(AcpiFirmwareTables tables) : IAcpiFirmwareTableSource
    {
        public AcpiFirmwareTables Read() => tables;
    }

    [Fact]
    public async Task Probe_Resolves_Edition_From_Manifest_Key_Without_Running_Shell()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var manifest = LicenseEditionKeyLoader.Parse(
            """
            schemaVersion: 1
            kind: 'oem.license-edition-keys'
            keys:
              - edition: 'ProWorkstation'
                keys: ['NRG8B-VKK3Q-CXVCJ-9G2XF-6Q84J']
            """,
            "license-edition-keys.yaml");
        var probe = new FirmwareLicenseProbe(
            new FakeTableSource(AcpiFirmwareTables.Empty with
            {
                HasMsdm = true,
                MsdmProductKey = "NRG8B-VKK3Q-CXVCJ-9G2XF-6Q84J"
            }),
            runner.Object,
            LicenseEditionKeyStore.FromManifest(manifest));

        var result = await probe.TryGetAsync();

        result.ProbeSucceeded.Should().BeTrue();
        result.HasMsdm.Should().BeTrue();
        result.LicenseKeyDetected.Should().BeTrue();
        result.ProductKeyLast5.Should().Be("6Q84J");
        result.LicenseKeyEdition.Should().Be(WindowsEditionKind.ProWorkstation);
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Probe_Resolves_Edition_From_Live_Licensing_Output()
    {
        var runner = new Mock<IProcessRunner>();
        runner
            .Setup(instance => instance.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(
                0,
                "DESKTOPOPS_LIC=KLMNO|1|Windows(R), Enterprise edition|OEM_DM channel",
                string.Empty,
                TimeSpan.Zero));
        var probe = new FirmwareLicenseProbe(
            new FakeTableSource(AcpiFirmwareTables.Empty with
            {
                HasMsdm = true,
                MsdmProductKey = SampleKey
            }),
            runner.Object);

        var result = await probe.TryGetAsync();

        result.LicenseKeyDetected.Should().BeTrue();
        result.ProductKeyLast5.Should().Be("KLMNO");
        result.LicenseKeyEdition.Should().Be(WindowsEditionKind.Enterprise);
    }

    [Fact]
    public async Task Probe_Returns_No_Key_When_Msdm_Absent()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var probe = new FirmwareLicenseProbe(
            new FakeTableSource(AcpiFirmwareTables.Empty with { HasSlic = true, SlicOemId = "LENOVO" }),
            runner.Object);

        var result = await probe.TryGetAsync();

        result.ProbeSucceeded.Should().BeTrue();
        result.HasSlic.Should().BeTrue();
        result.LicenseKeyDetected.Should().BeFalse();
        result.LicenseKeyEdition.Should().Be(WindowsEditionKind.Unknown);
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Probe_Returns_Failed_When_Firmware_Source_Failed()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var probe = new FirmwareLicenseProbe(
            new FakeTableSource(AcpiFirmwareTables.Failed),
            runner.Object);

        var result = await probe.TryGetAsync();

        result.ProbeSucceeded.Should().BeFalse();
        result.LicenseKeyDetected.Should().BeFalse();
    }
}
