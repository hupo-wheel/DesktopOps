using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Tools;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Tools;

public sealed class ToolServiceTests
{
    private const string CatalogYaml = """
        schemaVersion: 1
        kind: 'tool.catalog'
        metadata:
          id: 'test-tools'
          displayName: '测试小工具'
          description: '测试清单'
        tools:
          - id: 'low-tool'
            name: '低风险工具'
            description: '说明'
            kind: 'command'
            riskLevel: 'low'
            recovery: '恢复说明'
          - id: 'danger-tool'
            name: '高风险工具'
            description: '说明'
            kind: 'command'
            riskLevel: 'high'
            requiresConfirmation: true
            recovery: '恢复说明'
          - id: 'orphan-tool'
            name: '未注册处理器'
            description: '说明'
            kind: 'builtin'
            riskLevel: 'low'
            recovery: '恢复说明'
        """;

    [Fact]
    public async Task ListAsync_Returns_Descriptors()
    {
        var service = CreateService();

        var result = await service.ListAsync();

        result.Available.Should().BeTrue();
        result.Message.Should().Contain("3");
        result.Items.Select(item => item.Id).Should().Equal("low-tool", "danger-tool", "orphan-tool");
        result.Items[1].RiskLevel.Should().Be(ToolRiskLevel.High);
        result.Items[1].RequiresConfirmation.Should().BeTrue();
        result.Items[0].SupportsDryRun.Should().BeTrue();
    }

    [Fact]
    public async Task ListAsync_Empty_Catalog_Reports_Reserved_State()
    {
        var yaml = """
            schemaVersion: 1
            kind: 'tool.catalog'
            metadata:
              id: 'empty-tools'
              displayName: '小工具'
              description: '接口预留'
            tools: []
            """;
        var service = new ToolService(() => [ToolCatalogLoader.Parse(yaml, "empty.yaml")]);

        var result = await service.ListAsync();

        result.Available.Should().BeTrue();
        result.Items.Should().BeEmpty();
        result.Message.Should().Contain("未配置");
    }

    [Fact]
    public async Task ListAsync_Invalid_Catalog_Returns_Unavailable()
    {
        var service = new ToolService(() => throw new ToolCatalogException("bad.yaml", "kind 必须为 tool.catalog"));

        var result = await service.ListAsync();

        result.Available.Should().BeFalse();
        result.Items.Should().BeEmpty();
        result.Message.Should().Contain("kind 必须为 tool.catalog");
    }

    [Fact]
    public async Task ExecuteAsync_Unknown_Tool_Fails()
    {
        var service = CreateService();

        var result = await service.ExecuteAsync(new ToolExecutionRequest("not-exist"));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("未找到小工具");
    }

    [Fact]
    public async Task ExecuteAsync_Unregistered_Kind_Fails_With_Reserved_Interface_Message()
    {
        var service = CreateService();

        var result = await service.ExecuteAsync(new ToolExecutionRequest("orphan-tool"));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("尚未注册小工具处理器");
        result.Message.Should().Contain("builtin");
    }

    [Fact]
    public async Task ExecuteAsync_Requires_Confirmation_Before_Dispatch()
    {
        var handler = new FakeHandler("command");
        var service = CreateService(handler);

        var rejected = await service.ExecuteAsync(new ToolExecutionRequest("danger-tool", DryRun: false));

        rejected.Succeeded.Should().BeFalse();
        rejected.Message.Should().Contain("二次确认");
        handler.Calls.Should().BeEmpty();

        var confirmed = await service.ExecuteAsync(new ToolExecutionRequest("danger-tool", DryRun: false, Confirmed: true));

        confirmed.Succeeded.Should().BeTrue();
        handler.Calls.Should().ContainSingle();
        handler.Calls[0].Request.Confirmed.Should().BeTrue();
        handler.Calls[0].Request.DryRun.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_Dispatches_DryRun_And_Result()
    {
        var handler = new FakeHandler("command");
        var service = CreateService(handler);
        var progress = new Progress<double>();

        var result = await service.ExecuteAsync(new ToolExecutionRequest("low-tool"), progress);

        result.Succeeded.Should().BeTrue();
        result.DryRun.Should().BeTrue();
        var call = handler.Calls.Should().ContainSingle().Subject;
        call.Tool.Id.Should().Be("low-tool");
        call.Request.DryRun.Should().BeTrue();
        call.Progress.Should().BeSameAs(progress);
    }

    [Fact]
    public async Task ExecuteAsync_Handler_Exception_Is_Returned_As_Failure()
    {
        var handler = new FakeHandler("command") { Throw = new InvalidOperationException("boom") };
        var service = CreateService(handler);

        var result = await service.ExecuteAsync(new ToolExecutionRequest("low-tool"));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("boom");
    }

    [Fact]
    public async Task Real_Manifest_Directory_Is_Loadable()
    {
        var service = ToolService.LoadFromDirectory(FindCatalogDirectory());

        var result = await service.ListAsync();

        result.Available.Should().BeTrue();
        result.Items.Should().NotBeNull();
    }

    private static ToolService CreateService(params IToolHandler[] handlers)
        => new(() => [ToolCatalogLoader.Parse(CatalogYaml, "test.yaml")], handlers);

    private static string FindCatalogDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "tools");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/tools 目录。");
    }

    private sealed class FakeHandler : IToolHandler
    {
        public FakeHandler(string kind) => Kind = kind;

        public string Kind { get; }

        public Exception? Throw { get; init; }

        public List<(ToolDescriptor Tool, ToolExecutionRequest Request, IProgress<double>? Progress)> Calls { get; } = [];

        public Task<ToolExecutionResult> ExecuteAsync(
            ToolDescriptor tool,
            ToolExecutionRequest request,
            IProgress<double>? progress,
            CancellationToken cancellationToken)
        {
            Calls.Add((tool, request, progress));
            if (Throw is not null)
            {
                throw Throw;
            }

            return Task.FromResult(new ToolExecutionResult(true, request.DryRun, "ok"));
        }
    }
}
