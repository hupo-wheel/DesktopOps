using DesktopOps.Infrastructure.Security;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Security;

public sealed class DpapiFileCredentialStoreTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public void ResolvePath_Combines_Directory_And_Name()
    {
        var directory = _workspace.CreateDirectory("credentials");
        var store = new DpapiFileCredentialStore(directory);

        store.ResolvePath("vm").Should().Be(Path.Combine(Path.GetFullPath(directory), "vm.bin"));
    }

    [Fact]
    public void Exists_Returns_False_For_Missing_Entry()
        => new DpapiFileCredentialStore(_workspace.Root).Exists("vm").Should().BeFalse();

    [Fact]
    public void Exists_Returns_True_After_File_Created()
    {
        var store = new DpapiFileCredentialStore(_workspace.Root);
        File.WriteAllText(store.ResolvePath("vm"), "binary");

        store.Exists("vm").Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("-vm")]
    [InlineData("vm*")]
    public void ResolvePath_Rejects_Invalid_Names(string name)
    {
        var store = new DpapiFileCredentialStore(_workspace.Root);

        var act = () => store.ResolvePath(name);

        act.Should().Throw<ArgumentException>();
    }
}
