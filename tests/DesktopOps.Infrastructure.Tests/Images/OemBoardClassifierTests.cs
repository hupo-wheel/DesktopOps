using DesktopOps.Infrastructure.Images;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class OemBoardClassifierTests
{
    private const string ManifestText = """
        schemaVersion: 1
        kind: 'oem.system-builders'
        builders:
          - id: 'lenovo'
            displayName: '联想（Lenovo）'
            match: ['LENOVO']
          - id: 'dell'
            displayName: '戴尔（Dell）'
            match: ['Dell']
        """;

    private static OemSystemBuilderManifest Manifest()
        => OemSystemBuilderLoader.Parse(ManifestText, "oem-system-builders.yaml");

    private static HardwarePlatformInfo Platform(
        string systemManufacturer = "ASUSTeK COMPUTER INC.",
        string boardManufacturer = "ASUSTeK COMPUTER INC.",
        string boardProduct = "PRIME Z790-P",
        string cpu = "Intel(R) Core(TM) i9-9900K CPU @ 3.60GHz",
        string biosVendor = "American Megatrends Inc.")
        => new(cpu, systemManufacturer, "System Product Name", boardManufacturer, boardProduct, biosVendor);

    [Fact]
    public void Virtual_Machine_Is_Never_Oem_Even_With_Slic_Or_Msdm()
    {
        var vm = new HardwarePlatformInfo(
            "Intel(R) Xeon(R) CPU",
            "VMware, Inc.",
            "VMware Virtual Platform",
            "Intel Corporation",
            "440BX Desktop Reference Platform",
            "VMware, Inc.");

        var assessment = OemBoardClassifier.Classify(vm, hasSlic: true, hasMsdm: true, Manifest());

        assessment.IsOem.Should().BeFalse();
        assessment.Evidence.Should().Contain("虚拟机");
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Slic_Or_Msdm_Marks_Oem_Board(bool hasSlic, bool hasMsdm)
    {
        var assessment = OemBoardClassifier.Classify(Platform(), hasSlic, hasMsdm, Manifest());

        assessment.IsOem.Should().BeTrue();
    }

    [Fact]
    public void System_Builder_Manufacturer_Is_Oem()
    {
        var lenovo = OemBoardClassifier.Classify(
            Platform(systemManufacturer: "LENOVO", boardManufacturer: "LENOVO"),
            hasSlic: false,
            hasMsdm: false,
            Manifest());

        lenovo.IsOem.Should().BeTrue();
        lenovo.Evidence.Should().Contain("联想");
    }

    [Theory]
    [InlineData("ASUSTeK COMPUTER INC.", "PRIME Z790-P")]
    [InlineData("Gigabyte Technology Co., Ltd.", "B760M AORUS ELITE AX")]
    [InlineData("Micro-Star International Co., Ltd.", "MPG B550 GAMING PLUS")]
    [InlineData("ASRock", "B650M Pro RS")]
    public void Retail_Diy_Boards_Without_Firmware_Markers_Are_Not_Oem(string boardManufacturer, string boardProduct)
    {
        var platform = Platform(
            systemManufacturer: boardManufacturer,
            boardManufacturer: boardManufacturer,
            boardProduct: boardProduct);

        var assessment = OemBoardClassifier.Classify(platform, hasSlic: false, hasMsdm: false, Manifest());

        assessment.IsOem.Should().BeFalse();
    }

    [Fact]
    public void Failed_Hardware_Probe_Without_Markers_Is_NonOem()
    {
        var assessment = OemBoardClassifier.Classify(null, hasSlic: false, hasMsdm: false, Manifest());

        assessment.IsOem.Should().BeFalse();
        assessment.Evidence.Should().Contain("探测失败");
    }

    [Fact]
    public void Manifest_Without_List_Still_Uses_Firmware_Markers()
    {
        OemBoardClassifier.Classify(Platform(), hasSlic: true, hasMsdm: false, manifest: null)
            .IsOem.Should().BeTrue();
        OemBoardClassifier.Classify(Platform(systemManufacturer: "LENOVO"), false, false, manifest: null)
            .IsOem.Should().BeFalse();
    }

    [Fact]
    public void Loader_Rejects_Invalid_Manifest()
    {
        var act = () => OemSystemBuilderLoader.Parse("schemaVersion: 1\nkind: 'other'\nbuilders: []", "x.yaml");

        act.Should().Throw<OemSystemBuilderException>();
    }
}
