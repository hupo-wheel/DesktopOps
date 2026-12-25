using DesktopOps.Infrastructure.Cleanup;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Cleanup;

public sealed class CleanupPathGuardTests
{
    [Fact]
    public void ResolveFolderContentsTarget_Allows_User_Temp_Subfolder()
    {
        var target = CleanupPathGuard.ResolveFolderContentsTarget("%TEMP%\\desktopops-cleanup-guard-test");

        var expected = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "desktopops-cleanup-guard-test"));
        target.Should().Be(expected);
    }

    [Theory]
    [InlineData("%SystemRoot%")]
    [InlineData("%SystemRoot%\\System32")]
    [InlineData("%USERPROFILE%")]
    [InlineData("%LOCALAPPDATA%")]
    [InlineData("%APPDATA%")]
    [InlineData("%ProgramData%")]
    [InlineData("%ProgramFiles%")]
    [InlineData("%TEMP%\\..\\escape")]
    [InlineData("%TEMP%\\*")]
    public void ResolveFolderContentsTarget_Rejects_Unsafe_Paths(string path)
    {
        var act = () => CleanupPathGuard.ResolveFolderContentsTarget(path);
        act.Should().Throw<CleanupPathException>();
    }

    [Fact]
    public void ResolveFolderContentsTarget_Rejects_Drive_Root_And_Ancestor()
    {
        var root = Path.GetPathRoot(Environment.SystemDirectory)!;
        var act = () => CleanupPathGuard.ResolveFolderContentsTarget(root);
        act.Should().Throw<CleanupPathException>();

        var userProfileParent = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (!string.IsNullOrEmpty(userProfileParent) && Path.GetPathRoot(userProfileParent) != userProfileParent)
        {
            var act2 = () => CleanupPathGuard.ResolveFolderContentsTarget(userProfileParent);
            act2.Should().Throw<CleanupPathException>();
        }
    }

    [Fact]
    public void ResolveFilePatternTarget_Allows_Exact_File_In_Windows_Directory()
    {
        var (directory, pattern) = CleanupPathGuard.ResolveFilePatternTarget("%SystemRoot%\\MEMORY.DMP");

        directory.Should().Be(Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
        pattern.Should().Be("MEMORY.DMP");
    }

    [Fact]
    public void ResolveFilePatternTarget_Allows_Wildcard_In_Safe_Directory()
    {
        var (directory, pattern) = CleanupPathGuard.ResolveFilePatternTarget(
            "%LOCALAPPDATA%\\Microsoft\\Windows\\Explorer\\thumbcache_*.db");

        pattern.Should().Be("thumbcache_*.db");
        directory.Should().EndWith("Microsoft\\Windows\\Explorer");
    }

    [Theory]
    [InlineData("%SystemRoot%\\*.dll")]
    [InlineData("%SystemRoot%\\System32\\notepad.exe")]
    [InlineData("%SystemRoot%\\SysWOW64\\kernel32.dll")]
    [InlineData("%USERPROFILE%\\*.txt")]
    [InlineData("%SystemRoot%")]
    public void ResolveFilePatternTarget_Rejects_Protected_Targets(string path)
    {
        var act = () => CleanupPathGuard.ResolveFilePatternTarget(path);
        act.Should().Throw<CleanupPathException>();
    }
}
