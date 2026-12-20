using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class MediaLocatorTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-media-" + Guid.NewGuid().ToString("N"));

    public MediaLocatorTests()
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
    public void Wim_Is_Preferred_When_Both_Exist()
    {
        WriteImage("install.wim");
        WriteImage("install.esd");

        MediaLocator.TryLocateAt(_root, out var imagePath, out var format).Should().BeTrue();

        imagePath.Should().Be(Path.Combine(_root, "sources", "install.wim"));
        format.Should().Be(ImageFileFormat.Wim);
    }

    [Fact]
    public void Esd_Is_Used_When_Wim_Missing()
    {
        WriteImage("install.esd");

        MediaLocator.TryLocateAt(_root, out var imagePath, out var format).Should().BeTrue();

        imagePath.Should().Be(Path.Combine(_root, "sources", "install.esd"));
        format.Should().Be(ImageFileFormat.Esd);
    }

    [Fact]
    public void Missing_Images_Returns_False()
    {
        Directory.CreateDirectory(Path.Combine(_root, "sources"));

        MediaLocator.TryLocateAt(_root, out var imagePath, out _).Should().BeFalse();

        imagePath.Should().BeEmpty();
    }

    [Fact]
    public void TryLocate_Finds_DesktopOpsMedia_Directory_Under_Candidate_Root()
    {
        var mediaSources = Path.Combine(_root, MediaLocator.MediaDirectoryName, "sources");
        Directory.CreateDirectory(mediaSources);
        File.WriteAllText(Path.Combine(mediaSources, "install.wim"), "stub");

        MediaLocator.TryLocate([_root], out var root, out var format).Should().BeTrue();

        root.Should().Be(Path.Combine(_root, MediaLocator.MediaDirectoryName));
        format.Should().Be(ImageFileFormat.Wim);
    }

    [Fact]
    public void TryLocate_Prefers_Root_Sources_Over_DesktopOpsMedia()
    {
        WriteImage("install.esd");
        var mediaSources = Path.Combine(_root, MediaLocator.MediaDirectoryName, "sources");
        Directory.CreateDirectory(mediaSources);
        File.WriteAllText(Path.Combine(mediaSources, "install.wim"), "stub");

        MediaLocator.TryLocate([_root], out var root, out var format).Should().BeTrue();

        root.Should().Be(_root.TrimEnd('\\'));
        format.Should().Be(ImageFileFormat.Esd);
    }

    private void WriteImage(string fileName)
    {
        var sources = Path.Combine(_root, "sources");
        Directory.CreateDirectory(sources);
        File.WriteAllText(Path.Combine(sources, fileName), "stub");
    }
}
