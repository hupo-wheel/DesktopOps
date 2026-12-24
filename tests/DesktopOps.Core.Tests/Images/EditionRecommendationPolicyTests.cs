using DesktopOps.Core.Images;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Images;

public sealed class EditionRecommendationPolicyTests
{
    private static ImageIndexInfo Index(
        int index,
        string name,
        string? edition = null,
        string? description = null)
        => new(index, name, description, Edition: edition);

    private static IReadOnlyList<ImageIndexInfo> ConsumerIndexes()
        =>
        [
            Index(1, "Windows 11 家庭中文版", "Core"),
            Index(2, "Windows 11 专业版", "Professional"),
            Index(3, "Windows 11 教育版", "Education")
        ];

    private static IReadOnlyList<ImageIndexInfo> BusinessIndexes()
        =>
        [
            Index(1, "Windows 11 专业版", "Professional"),
            Index(2, "Windows 11 企业版", "Enterprise"),
            Index(3, "Windows 11 专业工作站版", "ProfessionalWorkstation")
        ];

    private static IReadOnlyList<ImageIndexInfo> ServerIndexes()
        =>
        [
            Index(1, "Windows Server 2022 Standard", "ServerStandard"),
            Index(2, "Windows Server 2022 Datacenter (Desktop Experience)", "ServerDatacenter"),
            Index(3, "Windows Server 2022 Datacenter Core", "ServerDatacenter")
        ];

    private static HostEditionSnapshot Host(
        bool isOem = false,
        WindowsEditionKind keyEdition = WindowsEditionKind.Unknown,
        bool keyDetected = true,
        bool hasMsdm = true,
        bool hasSlic = false,
        bool firmwareProbeSucceeded = true,
        bool hardwareProbeSucceeded = true,
        bool isVirtualMachine = false)
        => new(
            HardwareProbeSucceeded: hardwareProbeSucceeded,
            FirmwareProbeSucceeded: firmwareProbeSucceeded,
            IsVirtualMachine: isVirtualMachine,
            SystemManufacturer: isOem ? "LENOVO" : "ASUSTeK COMPUTER INC.",
            SystemProduct: "Test",
            BoardManufacturer: "ASUSTeK COMPUTER INC.",
            BoardProduct: "PRIME Z790-P",
            IsOemBoard: isOem,
            OemEvidence: isOem ? "整机厂商：联想（Lenovo）" : "未命中 OEM 整机厂商且无固件 OEM 标记（按零售/DIY 处理）",
            HasSlic: hasSlic,
            HasMsdm: hasMsdm,
            LicenseKeyDetected: keyDetected,
            ProductKeyLast5: keyDetected ? "ABCDE" : null,
            LicenseKeyEdition: keyEdition);

    [Theory]
    [InlineData("Windows 11 家庭中文版", "Core", WindowsEditionKind.Home)]
    [InlineData("Windows 11 Home", "CoreSingleLanguage", WindowsEditionKind.Home)]
    [InlineData("Windows 11 专业版", "Professional", WindowsEditionKind.Professional)]
    [InlineData("Windows 10 Pro", "Pro", WindowsEditionKind.Professional)]
    [InlineData("Windows 11 专业工作站版", "ProfessionalWorkstation", WindowsEditionKind.ProWorkstation)]
    [InlineData("Windows 11 Pro for Workstations", null, WindowsEditionKind.ProWorkstation)]
    [InlineData("Windows 11 企业版", "Enterprise", WindowsEditionKind.Enterprise)]
    [InlineData("Windows 11 Education", "Education", WindowsEditionKind.Education)]
    [InlineData("Windows Server 2022 Datacenter (Desktop Experience)", "ServerDatacenter", WindowsEditionKind.ServerDatacenter)]
    [InlineData("Windows Server 2022 Standard", "ServerStandard", WindowsEditionKind.ServerStandard)]
    [InlineData("Windows Server 2022 Standard (Server Core)", "ServerStandard", WindowsEditionKind.ServerStandard)]
    public void Classify_Recognizes_Common_Editions(string name, string? editionId, WindowsEditionKind expected)
    {
        WindowsEditionClassifier.Classify(name, editionId).Should().Be(expected);
    }

    [Fact]
    public void Classify_Unknown_Text_Returns_Unknown()
    {
        WindowsEditionClassifier.Classify("Custom Image", null).Should().Be(WindowsEditionKind.Unknown);
        WindowsEditionClassifier.Classify((ImageIndexInfo?)null).Should().Be(WindowsEditionKind.Unknown);
    }

    [Fact]
    public void DetectFamily_Distinguishes_Consumer_Business_And_Server()
    {
        EditionRecommendationPolicy.DetectFamily(ConsumerIndexes()).Should().Be(EditionImageFamily.Consumer);
        EditionRecommendationPolicy.DetectFamily(BusinessIndexes()).Should().Be(EditionImageFamily.Business);
        EditionRecommendationPolicy.DetectFamily(ServerIndexes()).Should().Be(EditionImageFamily.Server);
        EditionRecommendationPolicy.DetectFamily([Index(1, "Windows 11 Pro", "Professional")], isServerHint: true)
            .Should().Be(EditionImageFamily.Server);
    }

    [Fact]
    public void Consumer_Uses_Firmware_Key_When_Home_Key_Detected()
    {
        var result = EditionRecommendationPolicy.Recommend(
            ConsumerIndexes(),
            isServerImage: false,
            Host(isOem: false, keyEdition: WindowsEditionKind.Home));

        result.Index!.Index.Should().Be(1);
        result.Edition.Should().Be(WindowsEditionKind.Home);
        result.Basis.Should().Be(EditionRecommendationBasis.LicenseKey);
        result.RequiresManualSelection.Should().BeFalse();
    }

    [Fact]
    public void Consumer_Uses_Firmware_Key_When_Pro_Key_Detected()
    {
        var result = EditionRecommendationPolicy.Recommend(
            ConsumerIndexes(),
            isServerImage: false,
            Host(isOem: true, keyEdition: WindowsEditionKind.Professional));

        result.Index!.Index.Should().Be(2);
        result.Edition.Should().Be(WindowsEditionKind.Professional);
        result.Basis.Should().Be(EditionRecommendationBasis.LicenseKey);
    }

    [Theory]
    [InlineData(true, 1, WindowsEditionKind.Home, EditionRecommendationBasis.OemHome)]
    [InlineData(false, 2, WindowsEditionKind.Professional, EditionRecommendationBasis.NonOemPro)]
    public void Consumer_Without_Matching_Key_Falls_Back_To_Oem_Rule(
        bool isOem,
        int expectedIndex,
        WindowsEditionKind expectedEdition,
        EditionRecommendationBasis expectedBasis)
    {
        var result = EditionRecommendationPolicy.Recommend(
            ConsumerIndexes(),
            isServerImage: false,
            Host(isOem: isOem, keyEdition: WindowsEditionKind.Unknown));

        result.Index!.Index.Should().Be(expectedIndex);
        result.Edition.Should().Be(expectedEdition);
        result.Basis.Should().Be(expectedBasis);
        result.RequiresManualSelection.Should().BeFalse();
    }

    [Fact]
    public void Consumer_No_Key_Uses_Oem_Rule()
    {
        var oem = EditionRecommendationPolicy.Recommend(
            ConsumerIndexes(),
            isServerImage: false,
            Host(isOem: true, keyDetected: false, hasMsdm: false));
        oem.Index!.Index.Should().Be(1);
        oem.Basis.Should().Be(EditionRecommendationBasis.OemHome);

        var nonOem = EditionRecommendationPolicy.Recommend(
            ConsumerIndexes(),
            isServerImage: false,
            Host(isOem: false, keyDetected: false, hasMsdm: false));
        nonOem.Index!.Index.Should().Be(2);
        nonOem.Basis.Should().Be(EditionRecommendationBasis.NonOemPro);
    }

    [Fact]
    public void Consumer_Missing_Target_Edition_Falls_Back_To_Other_Candidate()
    {
        IReadOnlyList<ImageIndexInfo> proOnly = [Index(1, "Windows 11 专业版", "Professional")];
        var oem = EditionRecommendationPolicy.Recommend(
            proOnly,
            isServerImage: false,
            Host(isOem: true, keyDetected: false, hasMsdm: false));
        oem.Index!.Index.Should().Be(1);
        oem.Basis.Should().Be(EditionRecommendationBasis.CandidateFallback);

        IReadOnlyList<ImageIndexInfo> homeOnly = [Index(1, "Windows 11 家庭中文版", "Core")];
        var nonOem = EditionRecommendationPolicy.Recommend(
            homeOnly,
            isServerImage: false,
            Host(isOem: false, keyDetected: false, hasMsdm: false));
        nonOem.Index!.Index.Should().Be(1);
        nonOem.Basis.Should().Be(EditionRecommendationBasis.CandidateFallback);
    }

    [Fact]
    public void Consumer_Probe_Failure_Is_Treated_As_NonOem_And_Still_Recommends_Pro()
    {
        var result = EditionRecommendationPolicy.Recommend(
            ConsumerIndexes(),
            isServerImage: false,
            Host(isOem: false, keyDetected: false, hasMsdm: false, firmwareProbeSucceeded: false, hardwareProbeSucceeded: false));

        result.Index!.Index.Should().Be(2);
        result.Basis.Should().Be(EditionRecommendationBasis.NonOemPro);
        result.HostSummary.Should().Contain("非 OEM");
        result.HostSummary.Should().Contain("固件许可证探测失败");
    }

    [Theory]
    [InlineData(WindowsEditionKind.Enterprise, 2, WindowsEditionKind.Enterprise)]
    [InlineData(WindowsEditionKind.ProWorkstation, 3, WindowsEditionKind.ProWorkstation)]
    public void Business_Uses_Exactly_The_Detected_License_Key_Edition(
        WindowsEditionKind keyEdition,
        int expectedIndex,
        WindowsEditionKind expectedEdition)
    {
        var result = EditionRecommendationPolicy.Recommend(
            BusinessIndexes(),
            isServerImage: false,
            Host(isOem: false, keyEdition: keyEdition));

        result.Index!.Index.Should().Be(expectedIndex);
        result.Edition.Should().Be(expectedEdition);
        result.Basis.Should().Be(EditionRecommendationBasis.LicenseKey);
        result.RequiresManualSelection.Should().BeFalse();
    }

    [Fact]
    public void Business_Does_Not_Guess_From_Oem_Status_Without_Key()
    {
        var oem = EditionRecommendationPolicy.Recommend(
            BusinessIndexes(),
            isServerImage: false,
            Host(isOem: true, keyDetected: false, hasMsdm: false));

        oem.Index.Should().BeNull();
        oem.RequiresManualSelection.Should().BeTrue();
        oem.Basis.Should().Be(EditionRecommendationBasis.None);

        var nonOem = EditionRecommendationPolicy.Recommend(
            BusinessIndexes(),
            isServerImage: false,
            Host(isOem: false, keyDetected: false, hasMsdm: false));

        nonOem.Index.Should().BeNull();
        nonOem.RequiresManualSelection.Should().BeTrue();
    }

    [Theory]
    [InlineData(WindowsEditionKind.Unknown, true)]
    [InlineData(WindowsEditionKind.Home, true)]
    [InlineData(WindowsEditionKind.Professional, true)]
    [InlineData(WindowsEditionKind.Education, true)]
    public void Business_Non_Matching_Key_Requires_Manual_Selection(
        WindowsEditionKind keyEdition,
        bool hasMsdm)
    {
        var result = EditionRecommendationPolicy.Recommend(
            BusinessIndexes(),
            isServerImage: false,
            Host(isOem: false, keyEdition: keyEdition, hasMsdm: hasMsdm));

        result.Index.Should().BeNull();
        result.RequiresManualSelection.Should().BeTrue();
        result.Basis.Should().Be(EditionRecommendationBasis.None);
    }

    [Fact]
    public void Business_Key_Edition_Missing_From_Image_Requires_Manual_Selection()
    {
        IReadOnlyList<ImageIndexInfo> enterpriseOnly = [Index(1, "Windows 11 企业版", "Enterprise")];
        var result = EditionRecommendationPolicy.Recommend(
            enterpriseOnly,
            isServerImage: false,
            Host(keyEdition: WindowsEditionKind.ProWorkstation));

        result.Index.Should().BeNull();
        result.RequiresManualSelection.Should().BeTrue();
        result.Message.Should().Contain("专业工作站版");
    }

    [Fact]
    public void Server_Defaults_To_Datacenter_Desktop_Experience()
    {
        var result = EditionRecommendationPolicy.Recommend(
            ServerIndexes(),
            isServerImage: false,
            Host(isOem: true, keyEdition: WindowsEditionKind.Enterprise));

        result.Index!.Index.Should().Be(2);
        result.Edition.Should().Be(WindowsEditionKind.ServerDatacenter);
        result.Family.Should().Be(EditionImageFamily.Server);
        result.Basis.Should().Be(EditionRecommendationBasis.ServerDefault);
    }

    [Fact]
    public void Server_Without_Datacenter_Requires_Manual_Selection()
    {
        IReadOnlyList<ImageIndexInfo> standardOnly = [Index(1, "Windows Server 2022 Standard", "ServerStandard")];
        var result = EditionRecommendationPolicy.Recommend(standardOnly, isServerImage: false, Host());

        result.Index.Should().BeNull();
        result.RequiresManualSelection.Should().BeTrue();
    }

    [Fact]
    public void HostSummary_Reports_Oem_And_Key_Details()
    {
        var summary = EditionRecommendationPolicy.BuildHostSummary(
            Host(isOem: true, keyEdition: WindowsEditionKind.Enterprise, hasSlic: true));

        summary.Should().Contain("OEM 主板");
        summary.Should().Contain("整机厂商：联想");
        summary.Should().Contain("企业版");
        summary.Should().Contain("ABCDE");
    }
}
