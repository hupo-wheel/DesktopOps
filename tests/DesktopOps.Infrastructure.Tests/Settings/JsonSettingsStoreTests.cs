using DesktopOps.Core.Settings;
using DesktopOps.Infrastructure.Settings;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Settings;

public sealed class JsonSettingsStoreTests
{
    [Fact]
    public void Load_Missing_File_Returns_Defaults()
    {
        using var workspace = new TestWorkspace();
        var store = new JsonSettingsStore(Path.Combine(workspace.Root, "settings.json"));

        store.Load().WizardMode.Should().Be(WizardMode.Novice);
    }

    [Fact]
    public void Save_Then_Load_Round_Trips_Expert_Mode()
    {
        using var workspace = new TestWorkspace();
        var path = Path.Combine(workspace.Root, "settings.json");
        var store = new JsonSettingsStore(path);

        store.Save(new AppSettings { WizardMode = WizardMode.Expert });

        File.Exists(path).Should().BeTrue();
        new JsonSettingsStore(path).Load().WizardMode.Should().Be(WizardMode.Expert);
    }

    [Fact]
    public void Save_Creates_Missing_Directory()
    {
        using var workspace = new TestWorkspace();
        var path = Path.Combine(workspace.Root, "nested", "settings.json");

        new JsonSettingsStore(path).Save(new AppSettings());

        File.Exists(path).Should().BeTrue();
    }

    [Fact]
    public void Load_Corrupt_File_Returns_Defaults()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("settings.json", "{ not json");

        new JsonSettingsStore(path).Load().WizardMode.Should().Be(WizardMode.Novice);
    }
}
