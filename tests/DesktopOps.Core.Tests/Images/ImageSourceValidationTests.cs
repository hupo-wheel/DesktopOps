using DesktopOps.Core.Images;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Images;

public sealed class ImageSourceValidationTests
{
    [Fact]
    public void Validate_Accepts_Absolute_Local_Path()
    {
        var source = new ImageSourceDescriptor(
            ImageSourceKind.LocalFile,
            Path.Combine(Path.GetTempPath(), "install.wim"));

        ImageSourceValidator.Validate(source).Should().BeEmpty();
    }

    [Fact]
    public void Validate_Rejects_Unc_Path_As_Local_File()
    {
        var source = new ImageSourceDescriptor(ImageSourceKind.LocalFile, @"\\server\share\install.wim");

        ImageSourceValidator.Validate(source)
            .Should().ContainSingle(message => message.Contains("SMB", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Accepts_Unc_Path_As_Smb()
    {
        var source = new ImageSourceDescriptor(ImageSourceKind.SmbShare, @"\\server\share\install.wim");

        ImageSourceValidator.Validate(source).Should().BeEmpty();
    }

    [Fact]
    public void Validate_Accepts_Https_With_Query()
    {
        var source = new ImageSourceDescriptor(
            ImageSourceKind.Http,
            "https://downloads.example.invalid/install.wim?token=abc");

        ImageSourceValidator.Validate(source).Should().BeEmpty();
    }

    [Fact]
    public void Validate_Rejects_Http_Url_With_Embedded_Credentials()
    {
        var source = new ImageSourceDescriptor(
            ImageSourceKind.Http,
            "https://user:secret@downloads.example.invalid/install.wim");

        ImageSourceValidator.Validate(source)
            .Should().ContainSingle(message => message.Contains("凭据", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Rejects_Unsupported_Scheme()
    {
        var source = new ImageSourceDescriptor(
            ImageSourceKind.Http,
            "ftp://downloads.example.invalid/install.wim");

        ImageSourceValidator.Validate(source).Should().NotBeEmpty();
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("  ", true)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", true)]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", true)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", false)]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz", false)]
    public void TryNormalize_Validates_Sha256(string? value, bool expected)
    {
        var result = ImageHash.TryNormalize(value, out var normalized);

        result.Should().Be(expected);
        if (expected && !string.IsNullOrWhiteSpace(value))
        {
            normalized.Should().Be(value.Trim().ToLowerInvariant());
        }
    }

    [Fact]
    public void GetSafeDisplay_Removes_User_Info_And_Query()
    {
        var source = new ImageSourceDescriptor(
            ImageSourceKind.Http,
            "https://user:secret@downloads.example.invalid/path/install.wim?token=abc#fragment");

        ImageSourceDisplay.GetSafeDisplay(source)
            .Should().Be("https://downloads.example.invalid/path/install.wim");
    }
}
