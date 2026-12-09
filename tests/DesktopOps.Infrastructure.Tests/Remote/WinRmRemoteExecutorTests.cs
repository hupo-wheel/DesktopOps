using System.Text;
using DesktopOps.Core.Remote;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Remote;
using DesktopOps.Infrastructure.Security;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Remote;

public sealed class WinRmRemoteExecutorTests
{
    private static readonly RemoteTarget Target = new("192.0.2.10", 5985);

    [Fact]
    public void Constructor_Rejects_Local_Target()
    {
        var act = () => new WinRmRemoteExecutor(
            new Mock<IProcessRunner>().Object,
            new RemoteTarget("localhost"),
            CreateCredentialStore().Object,
            "vm");
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task RunAsync_Throws_When_Credential_Missing()
    {
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var executor = new WinRmRemoteExecutor(
            runner.Object,
            Target,
            CreateCredentialStore(exists: false).Object,
            "vm");

        var act = () => executor.RunAsync(new RemoteRequest("preflight", "Get-Date"));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*vm-credential.ps1*");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RunAsync_Returns_Json_On_Success()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(r => r.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SuccessResult("{\"computerName\":\"vm\"}"));
        var executor = new WinRmRemoteExecutor(
            runner.Object,
            Target,
            CreateCredentialStore().Object,
            "vm");

        var result = await executor.RunAsync(new RemoteRequest("preflight", "Get-Date"));

        result.Succeeded.Should().BeTrue();
        result.Json.Should().Be("{\"computerName\":\"vm\"}");
        result.Attempts.Should().Be(1);
        result.Message.Should().BeNull();
        executor.Target.Should().Be(Target);
        runner.Verify(
            r => r.RunAsync(
                It.Is<ProcessRequest>(request =>
                    request.FileName == "powershell.exe"
                    && request.Arguments.Contains("-EncodedCommand")
                    && request.Arguments.Contains("-NonInteractive")),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task RunAsync_Does_Not_Retry_On_Authentication_Failure()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(r => r.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(
                1,
                string.Empty,
                "WinRM 客户端无法处理该请求。登录失败: 未知的用户名或错误密码。",
                TimeSpan.FromMilliseconds(5)));
        var executor = new WinRmRemoteExecutor(
            runner.Object,
            Target,
            CreateCredentialStore().Object,
            "vm",
            options: new RemoteExecutorOptions { MaxRetries = 3 });

        var result = await executor.RunAsync(new RemoteRequest("preflight", "Get-Date"));

        result.Succeeded.Should().BeFalse();
        result.Attempts.Should().Be(1);
        result.Message.Should().Contain("登录失败");
    }

    [Fact]
    public async Task RunAsync_Decodes_Base64_Error_And_Does_Not_Retry_Access_Denied()
    {
        const string Message = "连接到远程服务器 192.0.2.10 失败，并显示以下错误消息: 拒绝访问。";
        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(Message));
        var runner = new Mock<IProcessRunner>();
        runner.Setup(r => r.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(
                1,
                string.Empty,
                $"{RemoteScriptBuilder.ErrorB64Marker}\r\n{base64}\r\n",
                TimeSpan.FromMilliseconds(5)));
        var executor = new WinRmRemoteExecutor(
            runner.Object,
            Target,
            CreateCredentialStore().Object,
            "vm",
            options: new RemoteExecutorOptions { MaxRetries = 3 });

        var result = await executor.RunAsync(new RemoteRequest("preflight", "Get-Date"));

        result.Succeeded.Should().BeFalse();
        result.Attempts.Should().Be(1);
        result.Message.Should().Be(Message);
    }

    [Fact]
    public async Task RunAsync_Retries_Transient_Failure()
    {
        var runner = new Mock<IProcessRunner>();
        runner.SetupSequence(r => r.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(1, string.Empty, "temporary failure", TimeSpan.FromMilliseconds(5)))
            .ReturnsAsync(SuccessResult("{\"ok\":true}"));
        var executor = new WinRmRemoteExecutor(
            runner.Object,
            Target,
            CreateCredentialStore().Object,
            "vm",
            options: new RemoteExecutorOptions { MaxRetries = 1 });

        var result = await executor.RunAsync(new RemoteRequest("preflight", "Get-Date"));

        result.Succeeded.Should().BeTrue();
        result.Attempts.Should().Be(2);
    }

    [Fact]
    public async Task RunAsync_Does_Not_Retry_On_Timeout()
    {
        var runner = new Mock<IProcessRunner>();
        runner.Setup(r => r.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(
                -1,
                string.Empty,
                string.Empty,
                TimeSpan.FromMinutes(2),
                TimedOut: true));
        var executor = new WinRmRemoteExecutor(
            runner.Object,
            Target,
            CreateCredentialStore().Object,
            "vm",
            options: new RemoteExecutorOptions { MaxRetries = 2 });

        var result = await executor.RunAsync(new RemoteRequest("preflight", "Get-Date"));

        result.Succeeded.Should().BeFalse();
        result.Attempts.Should().Be(1);
        result.Message.Should().Contain("超时");
    }

    private static Mock<ICredentialStore> CreateCredentialStore(bool exists = true)
    {
        var store = new Mock<ICredentialStore>();
        store.Setup(s => s.Exists(It.IsAny<string>())).Returns(exists);
        store.Setup(s => s.ResolvePath(It.IsAny<string>())).Returns(@"C:\fake\vm.bin");
        return store;
    }

    private static ProcessResult SuccessResult(string json)
    {
        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        var stdout =
            $"{RemoteScriptBuilder.PayloadBeginMarker}\n{base64}\n{RemoteScriptBuilder.PayloadEndMarker}\n";
        return new ProcessResult(0, stdout, string.Empty, TimeSpan.FromMilliseconds(5));
    }
}
