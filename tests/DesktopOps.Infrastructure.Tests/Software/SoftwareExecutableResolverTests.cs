using DesktopOps.Infrastructure.Software;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Software;

public sealed class SoftwareExecutableResolverTests
{
    [Fact]
    public void OrderPythonInstallDirectories_Sorts_By_Parsed_Version_Not_Lexical_Order()
    {
        var directories = new[]
        {
            @"C:\Program Files\Python39",
            @"C:\Program Files\Python315",
            @"C:\Program Files\Python312"
        };

        var ordered = SoftwareExecutableResolver.OrderPythonInstallDirectories(directories)
            .Select(Path.GetFileName)
            .ToArray();

        ordered.Should().Equal("Python315", "Python312", "Python39");
    }

    [Fact]
    public void ParsePythonDirectoryVersion_Parses_Python315_As_3_15()
    {
        SoftwareExecutableResolver.ParsePythonDirectoryVersion(@"C:\Program Files\Python315")
            .Should().Be(new Version(3, 15));
        SoftwareExecutableResolver.ParsePythonDirectoryVersion(@"C:\Program Files\Python39")
            .Should().Be(new Version(3, 9));
    }
}
