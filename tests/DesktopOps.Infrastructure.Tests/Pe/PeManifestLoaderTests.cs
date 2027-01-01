using DesktopOps.Infrastructure.Pe;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Pe;

public sealed class PeManifestLoaderTests
{
    [Fact]
    public void Load_Repository_FirPe_Manifest()
    {
        var manifest = PeManifestLoader.Load(Path.Combine(FindManifestRoot(), "firpe.yaml"));

        manifest.SchemaVersion.Should().Be(1);
        manifest.Kind.Should().Be("pe.source");
        manifest.Metadata!.Id.Should().Be("firpe");
        manifest.Metadata.RequiresApproval.Should().BeTrue();
        manifest.Source!.VolumeLabelPattern.Should().Be("(?i)^FIRPE");
        manifest.Source.RequiredFiles.Should().Contain(["BOOT/11PEX64.WIM", "BOOT/BOOT.SDI", "BOOT/BCD"]);
        manifest.Source.Wim!.Index.Should().Be(1);
        manifest.Source.Wim.MinBytes.Should().BeGreaterThan(0);
        manifest.Injection!.HookStage.Should().Be("onBootFinished");
        File.Exists(Path.Combine(FindManifestRoot(), manifest.Injection.HookAsset!)).Should().BeTrue();
    }

    [Fact]
    public void Hook_Asset_Launches_Payload_Console_And_Records_Evidence()
    {
        var manifest = PeManifestLoader.Load(Path.Combine(FindManifestRoot(), "firpe.yaml"));
        var hookPath = Path.Combine(FindManifestRoot(), manifest.Injection!.HookAsset!);
        var content = File.ReadAllText(hookPath);

        content.Should().Contain("%ProgramFiles%\\DesktopOps\\DesktopOps.Cli.exe");
        content.Should().Contain("start \"DesktopOps PE deploy\" cmd /k");
        content.Should().Contain("pe-guided --auto --force");
        // 钩子不再写死 C-F：PE 内盘符会漂移，必须全字母枚举（暂存目录可能在任意盘符下）。
        content.Should().Contain("do call :write %%L probe");
        content.Should().Contain("do call :write %%L payload");
        content.Should().Contain("for %%L in (A B C D E F G H I J K L M N O P Q R S T U V W X Y Z)");
        content.Should().NotContain("call :write C probe");
        content.Should().Contain("start \"DesktopOps PE probe\" cmd /k");
    }

    [Fact]
    public void Load_Throws_When_File_Missing()
    {
        using var workspace = new TestWorkspace();
        var action = () => PeManifestLoader.Load(Path.Combine(workspace.Root, "absent.yaml"));

        action.Should().Throw<PeManifestException>().WithMessage("*缺失*");
    }

    [Fact]
    public void Load_Throws_On_Wrong_Kind()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("pe/x.yaml", ValidYaml().Replace("kind: pe.source", "kind: pe.other"));

        var action = () => PeManifestLoader.Load(path);

        action.Should().Throw<PeManifestException>().WithMessage("*kind 必须为 pe.source*");
    }

    [Fact]
    public void Load_Throws_On_Missing_Approval()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("pe/x.yaml", ValidYaml().Replace("requiresApproval: true", "requiresApproval: false"));

        var action = () => PeManifestLoader.Load(path);

        action.Should().Throw<PeManifestException>().WithMessage("*requiresApproval*");
    }

    [Fact]
    public void Load_Throws_On_Unknown_HookStage()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("pe/x.yaml", ValidYaml().Replace("hookStage: onBootFinished", "hookStage: onLogin"));

        var action = () => PeManifestLoader.Load(path);

        action.Should().Throw<PeManifestException>().WithMessage("*hookStage*");
    }

    [Fact]
    public void Load_Throws_On_Parent_Traversal()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile(
            "pe/x.yaml",
            ValidYaml().Replace("hookAsset: assets/onBootFinished.cmd", "hookAsset: ../escape.cmd"));

        var action = () => PeManifestLoader.Load(path);

        action.Should().Throw<PeManifestException>().WithMessage("*..*");
    }

    [Fact]
    public void Load_Throws_On_Invalid_Volume_Pattern()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.CreateFile("pe/x.yaml", ValidYaml().Replace("(?i)^FIRPE", "(?i[FIRPE"));

        var action = () => PeManifestLoader.Load(path);

        action.Should().Throw<PeManifestException>().WithMessage("*正则*");
    }

    private static string ValidYaml() => """
        schemaVersion: 1
        kind: pe.source
        metadata:
          id: firpe
          displayName: FirPE
          requiresApproval: true
        source:
          volumeLabelPattern: "(?i)^FIRPE"
          requiredFiles:
            - BOOT/11PEX64.WIM
          wim:
            path: BOOT/11PEX64.WIM
            minBytes: 16
            index: 1
          extract:
            - BOOT/11PEX64.WIM
            - BOOT/BOOT.SDI
        injection:
          hookStage: onBootFinished
          hookAsset: assets/onBootFinished.cmd
          payloadTargetDir: "Program Files/DesktopOps"
        """;

    private static string FindManifestRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "pe");
            if (File.Exists(Path.Combine(candidate, "firpe.yaml")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("找不到 manifests/pe 目录。");
    }
}
