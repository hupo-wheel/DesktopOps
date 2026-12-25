using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Tools;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Tools;

public sealed class PythonToolHandlerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-python-handler-tests",
        Guid.NewGuid().ToString("N"));
    private readonly string _scripts;

    public PythonToolHandlerTests()
    {
        _scripts = Path.Combine(_root, "scripts");
        Directory.CreateDirectory(_scripts);
    }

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
    public async Task DryRun_Does_Not_Invoke_Runtime()
    {
        File.WriteAllText(Path.Combine(_scripts, "hello.py"), "print('hi')");
        var runtime = new FakePythonRuntime();
        var handler = new PythonToolHandler(runtime, _scripts);

        var result = await handler.ExecuteAsync(Tool("hello.py"), new ToolExecutionRequest("t", DryRun: true), null, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.DryRun.Should().BeTrue();
        result.Message.Should().Contain("预演");
        runtime.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Dispatches_Script_Arguments_And_Timeout_To_Runtime()
    {
        var script = Path.Combine(_scripts, "hello.py");
        File.WriteAllText(script, "print('hi')");
        var runtime = new FakePythonRuntime
        {
            Result = new PythonExecutionResult(true, 0, "hello output\n", "", TimeSpan.FromMilliseconds(5), "ok")
        };
        var handler = new PythonToolHandler(runtime, _scripts);
        var tool = Tool("hello.py", ["--name", "world"], timeoutMinutes: 30);

        var result = await handler.ExecuteAsync(tool, new ToolExecutionRequest("t", DryRun: false), null, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Contain("hello output");
        var request = runtime.Requests.Should().ContainSingle().Subject;
        request.ScriptPath.Should().Be(Path.GetFullPath(script));
        request.Arguments.Should().Equal("--name", "world");
        request.Timeout.Should().Be(TimeSpan.FromMinutes(30));
    }

    [Fact]
    public async Task Rejects_Path_Traversal_And_Missing_Script()
    {
        var runtime = new FakePythonRuntime();
        var handler = new PythonToolHandler(runtime, _scripts);

        var traversal = await handler.ExecuteAsync(Tool("../evil.py"), new ToolExecutionRequest("t"), null, CancellationToken.None);
        traversal.Succeeded.Should().BeFalse();
        traversal.Message.Should().Contain("越界");

        var missing = await handler.ExecuteAsync(Tool("missing.py"), new ToolExecutionRequest("t"), null, CancellationToken.None);
        missing.Succeeded.Should().BeFalse();
        missing.Message.Should().Contain("未找到 Python 脚本");
        runtime.Requests.Should().BeEmpty();
    }

    private static ToolDescriptor Tool(string script, IReadOnlyList<string>? args = null, int timeoutMinutes = 10)
        => new(
            "test-tool",
            "测试工具",
            "说明",
            PythonToolHandler.HandlerKind,
            ToolRiskLevel.Low,
            RequiresConfirmation: false,
            SupportsDryRun: true,
            Group: "Python",
            RecoveryNote: "恢复说明")
        {
            Script = script,
            Arguments = args ?? [],
            TimeoutMinutes = timeoutMinutes
        };

    private sealed class FakePythonRuntime : IPythonRuntime
    {
        public List<PythonExecutionRequest> Requests { get; } = [];

        public PythonExecutionResult Result { get; init; } =
            new(true, 0, "ok", "", TimeSpan.Zero, "ok");

        public Task<PythonRuntimeStatus> GetStatusAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new PythonRuntimeStatus(true, "3.15.3", "python.exe", "ready"));

        public Task<PythonExecutionResult> ExecuteAsync(PythonExecutionRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(Result);
        }
    }
}
