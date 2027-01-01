using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Logging;

public sealed class LogWriteSourceGovernanceTests
{
    private static readonly HashSet<string> AllowedAppendFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "JsonLineFileLogSink.cs",
        "PeGuidedOrchestrator.cs",
        "EvidenceRemoteExecutor.cs",
        // 崩溃兜底落盘：进程可能已不可用，无法走结构化日志器，但内容同样经 LogRedactor 脱敏。
        "Program.cs",
        "App.xaml.cs"
    };

    [Fact]
    public void Direct_AppendText_Log_Writers_Are_Allowlisted_And_Redacted()
    {
        var root = FindRepositoryRoot();
        var sourceRoot = Path.Combine(root, "src");
        var offenders = new List<string>();
        var allowedSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            if (!text.Contains("File.AppendAllText", StringComparison.Ordinal))
            {
                continue;
            }

            var name = Path.GetFileName(file);
            if (!AllowedAppendFiles.Contains(name))
            {
                offenders.Add(Path.GetRelativePath(root, file));
                continue;
            }

            allowedSeen.Add(name);
            text.Should().Contain("LogRedactor", name + " 直接追加日志必须经过统一脱敏");
        }

        offenders.Should().BeEmpty("白名单外的源码不得直接 AppendAllText 落盘日志");
        allowedSeen.Should().BeEquivalentTo(AllowedAppendFiles);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DesktopOps.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("未找到仓库根目录。");
    }
}
