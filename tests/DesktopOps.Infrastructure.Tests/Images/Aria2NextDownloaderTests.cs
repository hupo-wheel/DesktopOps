using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopOps.Core.Images;
using DesktopOps.Infrastructure.Images.P2P;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class Aria2NextDownloaderTests
{
    [Fact]
    public void BuildConfig_And_Arguments_Keep_RpcSecret_Out_Of_CommandLine()
    {
        var config = Aria2NextRpc.BuildConfig(16888, "topsecret", "54.37.74.32:4661,57.128.161.24:6666", 128);
        var args = Aria2NextRpc.BuildArguments(@"C:\work\aria2.conf", @"C:\work\state", null);

        config.Should().Contain("enable-rpc=true");
        config.Should().Contain("rpc-listen-all=false");
        config.Should().Contain("rpc-listen-port=16888");
        config.Should().Contain("rpc-secret=topsecret");
        config.Should().Contain("ed2k-server=54.37.74.32:4661,57.128.161.24:6666");
        config.Should().Contain("ed2k-port-mapping=false");
        config.Should().Contain("ed2k-max-connections=128");
        config.Should().NotContain("ed2k-server-list");
        args.Should().NotContain(argument => argument.Contains("topsecret", StringComparison.Ordinal));
        args.Should().Contain(@"--conf-path=C:\work\aria2.conf");
        args.Should().Contain(@"--state-dir=C:\work\state");
        args.Should().NotContain(argument => argument.StartsWith("--ed2k-node-list", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildArguments_Adds_Existing_NodesFile()
    {
        using var workspace = new TempDirectory();
        var nodes = Path.Combine(workspace.Path, "nodes.dat");
        File.WriteAllBytes(nodes, [1, 2, 3]);

        var args = Aria2NextRpc.BuildArguments("aria2.conf", "state", nodes);

        args.Should().Contain($"--ed2k-node-list={nodes}");
    }

    [Fact]
    public void BuildServerArgument_Uses_HostPort_Inline_List()
    {
        const string yaml = """
            schemaVersion: 1
            kind: ed2k.servers
            servers:
              - host: 54.37.74.32
                port: 4661
              - host: 57.128.161.24
                port: 6666
              - host: ""
                port: 1234
            """;

        var servers = Ed2kServerList.Parse(yaml);

        Aria2NextRpc.BuildServerArgument(servers).Should().Be("54.37.74.32:4661,57.128.161.24:6666");
    }

    [Fact]
    public async Task RpcClient_Sends_Token_And_Parses_Result()
    {
        var handler = new RecordingHandler(_ => JsonResponse("""{"jsonrpc":"2.0","id":"x","result":"209f93590ae4867d"}"""));
        using var httpClient = new HttpClient(handler);
        var client = new Aria2RpcClient(httpClient, new Uri("http://127.0.0.1:16888/jsonrpc"), "s3cr3t");

        var result = await client.CallAsync(
            "aria2.addUri",
            new JsonArray
            {
                new JsonArray(JsonValue.Create("ed2k://|file|a.iso|3|A448017AAF21D8525FC10AE87AA6729D|/")),
                new JsonObject { ["dir"] = @"C:\tmp", ["out"] = "a.part" }
            },
            CancellationToken.None);

        result.GetString().Should().Be("209f93590ae4867d");
        handler.Bodies.Should().ContainSingle();
        using var request = JsonDocument.Parse(handler.Bodies[0]);
        request.RootElement.GetProperty("method").GetString().Should().Be("aria2.addUri");
        var parameters = request.RootElement.GetProperty("params");
        parameters[0].GetString().Should().Be("token:s3cr3t");
        parameters[1][0].GetString().Should().StartWith("ed2k://");
        parameters[2].GetProperty("out").GetString().Should().Be("a.part");
    }

    [Fact]
    public async Task RpcClient_Throws_ProtocolException_On_Error_Response()
    {
        var handler = new RecordingHandler(
            _ => JsonResponse("""{"jsonrpc":"2.0","id":"x","error":{"code":1,"message":"std::bad_alloc"}}"""));
        using var httpClient = new HttpClient(handler);
        var client = new Aria2RpcClient(httpClient, new Uri("http://127.0.0.1:16888/jsonrpc"), "token");

        Func<Task> act = () => client.CallAsync("aria2.tellStatus", null, CancellationToken.None);

        (await act.Should().ThrowAsync<Ed2kProtocolException>())
            .WithMessage("*std::bad_alloc*");
    }

    [Fact]
    public void ParseStatus_Maps_Real_Ed2k_Fields()
    {
        const string json = """
            {
              "gid": "400f42b9ebe0036c",
              "status": "active",
              "totalLength": "9521555456",
              "completedLength": "1048576",
              "downloadSpeed": "2048",
              "errorCode": "0",
              "errorMessage": "",
              "ed2k": {
                "peerCount": "2",
                "deadPeerCount": "1",
                "serverCount": "5",
                "connectedServerCount": "1",
                "kadNodeCount": "55",
                "kadRouterCount": "148",
                "serverName": "Cyberchrist"
              }
            }
            """;
        using var document = JsonDocument.Parse(json);

        var status = Aria2Ed2kStatus.Parse(document.RootElement, 1);

        status.State.Should().Be("active");
        status.CompletedLength.Should().Be(1048576);
        status.TotalLength.Should().Be(9521555456);
        status.DownloadSpeed.Should().Be(2048);
        status.PeerCount.Should().Be(2);
        status.DeadPeerCount.Should().Be(1);
        status.ServerCount.Should().Be(5);
        status.ConnectedServerCount.Should().Be(1);
        status.KadNodeCount.Should().Be(55);
        status.KadRouterCount.Should().Be(148);
        status.ServerName.Should().Be("Cyberchrist");
    }

    [Fact]
    public void ParseStatus_Uses_FallbackLength_When_Total_Is_Missing()
    {
        using var document = JsonDocument.Parse("""{"status":"active"}""");

        var status = Aria2Ed2kStatus.Parse(document.RootElement, 12345);

        status.TotalLength.Should().Be(12345);
        status.CompletedLength.Should().Be(0);
        status.PeerCount.Should().Be(0);
        status.ServerName.Should().BeNull();
    }

    [Fact]
    public async Task DownloadAsync_Falls_Back_When_Executable_Missing()
    {
        using var workspace = new TempDirectory();
        var fallback = new FakeEd2kDownloader();
        var downloader = new Aria2NextEd2kImageDownloader(
            new Aria2NextEd2kOptions(Path.Combine(workspace.Path, "missing-aria2-next.exe")),
            new NeverProcessRunner(),
            Path.Combine(workspace.Path, "servers.yaml"),
            fallback: fallback);
        var request = new P2PDownloadRequest(
            "ed2k://|file|test.iso|3|A448017AAF21D8525FC10AE87AA6729D|/",
            Path.Combine(workspace.Path, "work"),
            Path.Combine(workspace.Path, "test.iso.part"),
            2);

        await downloader.DownloadAsync(request, null, CancellationToken.None);

        fallback.Calls.Should().Be(1);
    }

    [Fact]
    public void ReserveLoopbackPort_Returns_Valid_Port()
    {
        Aria2NextRpc.ReserveLoopbackPort().Should().BeInRange(1024, 65535);
    }

    private static HttpResponseMessage JsonResponse(string json)
        => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return responder(request);
        }
    }

    private sealed class NeverProcessRunner : DesktopOps.Infrastructure.Processes.IProcessRunner
    {
        public Task<DesktopOps.Infrastructure.Processes.ProcessResult> RunAsync(
            DesktopOps.Infrastructure.Processes.ProcessRequest request,
            CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("本测试不应启动 aria2-next。");
    }

    private sealed class FakeEd2kDownloader : IEd2kImageDownloader
    {
        public int Calls { get; private set; }

        public Task DownloadAsync(
            P2PDownloadRequest request,
            IProgress<ImageTransferProgress>? progress,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "desktopops-aria2-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
