using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Tools;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Tools;

/// <summary>用随仓库分发的官方 embeddable Python 做端到端验证（解压、版本探测、子进程执行）。</summary>
public sealed class BundledPythonRuntimeTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-bundled-python-tests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task Extracts_Probes_And_Runs_Inline_Code_With_Utf8()
    {
        var runtime = CreateRuntime(out var installRoot);

        var status = await runtime.GetStatusAsync();

        status.Available.Should().BeTrue(status.Message);
        status.Version.Should().StartWith("3.15");
        File.Exists(Path.Combine(installRoot, "python.exe")).Should().BeTrue();
        File.Exists(Path.Combine(installRoot, ".desktopops-python-version")).Should().BeTrue();

        var result = await runtime.ExecuteAsync(new PythonExecutionRequest
        {
            Code = "import sys; print('你好', sys.argv[1])",
            Arguments = ["世界"]
        });

        result.TimedOut.Should().BeFalse();
        result.Succeeded.Should().BeTrue(result.Message + "\n" + result.StandardError);
        result.ExitCode.Should().Be(0);
        result.StandardOutput.Trim().Should().Be("你好 世界");
    }

    [Fact]
    public async Task Reuses_Existing_Extraction_And_Reports_NonZero_Exit()
    {
        var first = CreateRuntime(out var installRoot);
        (await first.GetStatusAsync()).Available.Should().BeTrue();

        var second = CreateRuntime(out var sameRoot);
        sameRoot.Should().Be(installRoot);
        (await second.GetStatusAsync()).Available.Should().BeTrue();

        var failed = await second.ExecuteAsync(new PythonExecutionRequest
        {
            Code = "import sys; print('bad', file=sys.stderr); sys.exit(3)"
        });

        failed.Succeeded.Should().BeFalse();
        failed.ExitCode.Should().Be(3);
        failed.Message.Should().Contain("3");
        failed.StandardError.Should().Contain("bad");
    }

    [Fact]
    public async Task ToolService_Executes_Manifest_Python_Tool_End_To_End()
    {
        var runtime = CreateRuntime(out _);
        var scripts = Path.Combine(_root, "scripts");
        Directory.CreateDirectory(scripts);
        File.WriteAllText(Path.Combine(scripts, "echo_args.py"), "import sys\nprint('args=' + '|'.join(sys.argv[1:]))\n");
        const string catalogYaml = """
            schemaVersion: 1
            kind: 'tool.catalog'
            metadata:
              id: 'python-test'
              displayName: 'Python 测试'
              description: '测试清单'
            tools:
              - id: 'echo-args'
                name: '参数回显'
                description: '回显参数'
                kind: 'python'
                script: 'echo_args.py'
                args: ['alpha', 'beta']
                riskLevel: 'low'
                recovery: '只读输出，无副作用。'
            """;
        var service = new ToolService(
            () => [ToolCatalogLoader.Parse(catalogYaml, "catalog.yaml")],
            [new PythonToolHandler(runtime, scripts)]);

        var dryRun = await service.ExecuteAsync(new ToolExecutionRequest("echo-args"));
        dryRun.Succeeded.Should().BeTrue();
        dryRun.DryRun.Should().BeTrue();
        dryRun.Message.Should().Contain("预演");

        var executed = await service.ExecuteAsync(new ToolExecutionRequest("echo-args", DryRun: false, Confirmed: true));
        executed.Succeeded.Should().BeTrue(executed.Message);
        executed.DryRun.Should().BeFalse();
        executed.Message.Should().Contain("args=alpha|beta");
    }

    private BundledPythonRuntime CreateRuntime(out string installRoot)
    {
        installRoot = Path.Combine(_root, "python", "3.15.3");
        return new BundledPythonRuntime(
            new PythonRuntimeOptions(FindArchive(), installRoot, "3.15.3"),
            new ProcessRunner());
    }

    private static string FindArchive()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "assets", "python", "python_embed_3153.zip");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 assets/python/python_embed_3153.zip。");
    }
}
