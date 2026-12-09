using System.Xml.Linq;
using DesktopOps.Core.Unattend;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Ui;

public sealed class StepStringsTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly string[] FrozenKeys =
    [
        "Common.OptionalBadge",
        "Common.AdvancedToggle",
        "Common.AdvancedToggleCollapse",
        "Common.RiskTitle",
        "Common.SkipHint",
        "Mode.Novice",
        "Mode.Expert",
        "Mode.NoviceTip",
        "Mode.ExpertTip",
        "Join.StepTitle",
        "Join.ToggleTitle",
        "Join.ToggleSubtitle",
        "Join.OffDescription",
        "Join.AdvancedToggle",
        "Join.RiskBody",
        "Join.SummarySkipped",
        "Join.SummaryConfigured",
        "Net.StepTitle",
        "Net.ToggleTitle",
        "Net.ToggleSubtitle",
        "Net.OffDescription",
        "Net.AdvancedToggle",
        "Net.RiskBody",
        "Net.InterfaceHint",
        "Net.SummarySkipped",
        "Net.SummaryConfigured",
        "Err.DomainRequired",
        "Err.CredentialRequired",
        "Err.OuFormat",
        "Err.IpInvalid",
        "Err.MaskInvalid",
        "Err.GatewayNotSame",
        "Err.DnsInvalid",
        "Err.MacRequired",
        "Plan.JoinSkipped",
        "Plan.NetSkipped"
    ];

    private static readonly string[] ValidatorKeys =
    [
        UnattendTextKeys.DomainRequired,
        UnattendTextKeys.CredentialRequired,
        UnattendTextKeys.OuFormat,
        UnattendTextKeys.IpInvalid,
        UnattendTextKeys.MaskInvalid,
        UnattendTextKeys.GatewayNotSame,
        UnattendTextKeys.DnsInvalid,
        UnattendTextKeys.MacRequired,
        UnattendTextKeys.JoinSkipped,
        UnattendTextKeys.NetSkipped
    ];

    private static List<(string Key, string Value)> LoadEntries()
    {
        var document = XDocument.Load(TestPaths.AppSource("Strings/StepStrings.xaml"));
        document.Root!.Name.LocalName.Should().Be("ResourceDictionary");
        return document.Root.Elements()
            .Select(element => (
                Key: (string)element.Attribute(Xaml + "Key")!,
                Value: (string)element))
            .ToList();
    }

    [Fact]
    public void StepStrings_Matches_Frozen_Key_Set()
    {
        var entries = LoadEntries();

        entries.Should().HaveCount(36);
        entries.Select(entry => entry.Key).Should().BeEquivalentTo(FrozenKeys);
    }

    [Fact]
    public void StepStrings_Has_No_Duplicate_Keys()
    {
        LoadEntries().Select(entry => entry.Key).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void StepStrings_Has_No_Empty_Values()
    {
        LoadEntries().Should().OnlyContain(entry => !string.IsNullOrWhiteSpace(entry.Value));
    }

    [Fact]
    public void StepStrings_Contains_All_Validator_Resource_Keys()
    {
        var keys = LoadEntries().Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);

        keys.Should().Contain(ValidatorKeys);
    }

    [Fact]
    public void App_Merges_StepStrings_Dictionary()
    {
        var document = XDocument.Load(TestPaths.AppSource("App.xaml"));

        var sources = document.Descendants()
            .Where(element => element.Name.LocalName == "ResourceDictionary")
            .Select(element => (string?)element.Attribute("Source"))
            .OfType<string>();

        sources.Should().Contain("ms-appx:///Strings/StepStrings.xaml");
    }
}
