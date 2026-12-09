using System.Text;
using DesktopOps.Core.Remote;
using DesktopOps.Infrastructure.Remote;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Remote;

public sealed class RemoteScriptBuilderTests
{
    [Fact]
    public void BuildWrapperScript_Embeds_Target_And_Payload()
    {
        var script = RemoteScriptBuilder.BuildWrapperScript(
            new RemoteTarget("192.0.2.10", 5986),
            @"C:\ProgramData\DesktopOps\credentials\vm.bin",
            "Get-Date");

        script.Should().Contain("-ComputerName '192.0.2.10'");
        script.Should().Contain("-Port 5986");
        script.Should().Contain(@"C:\ProgramData\DesktopOps\credentials\vm.bin");
        script.Should().Contain("[System.Security.Cryptography.ProtectedData]::Unprotect");
        script.Should().Contain(RemoteScriptBuilder.PayloadBeginMarker);
        script.Should().Contain(RemoteScriptBuilder.PayloadEndMarker);
        Convert.ToBase64String(Encoding.UTF8.GetBytes("Get-Date")).Should().NotBeEmpty();
        script.Should().Contain(Convert.ToBase64String(Encoding.UTF8.GetBytes("Get-Date")));
    }

    [Fact]
    public void BuildWrapperScript_Escapes_Single_Quotes_In_Path()
    {
        var script = RemoteScriptBuilder.BuildWrapperScript(
            new RemoteTarget("192.0.2.10"),
            @"C:\it's\vm.bin",
            "Get-Date");

        script.Should().Contain(@"C:\it''s\vm.bin");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildWrapperScript_Rejects_Empty_Payload(string payload)
    {
        var act = () => RemoteScriptBuilder.BuildWrapperScript(
            new RemoteTarget("192.0.2.10"),
            @"C:\vm.bin",
            payload);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void TryExtractPayload_Roundtrips_Markers()
    {
        var json = "{\"ok\":true}";
        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        var stdout =
            $"noise\r\n{RemoteScriptBuilder.PayloadBeginMarker}\r\n{base64}\r\n{RemoteScriptBuilder.PayloadEndMarker}\r\ntail";

        var ok = RemoteScriptBuilder.TryExtractPayload(stdout, out var extracted);

        ok.Should().BeTrue();
        extracted.Should().Be(json);
    }

    [Fact]
    public void TryExtractPayload_Fails_Without_Markers()
    {
        var ok = RemoteScriptBuilder.TryExtractPayload("plain output", out var json);
        ok.Should().BeFalse();
        json.Should().BeNull();
    }

    [Fact]
    public void TryExtractPayload_Fails_On_Empty_Payload()
    {
        var stdout = $"{RemoteScriptBuilder.PayloadBeginMarker}\n{RemoteScriptBuilder.PayloadEndMarker}";
        RemoteScriptBuilder.TryExtractPayload(stdout, out var json).Should().BeFalse();
        json.Should().BeNull();
    }

    [Fact]
    public void TryExtractPayload_Fails_On_Invalid_Base64()
    {
        var stdout = $"{RemoteScriptBuilder.PayloadBeginMarker}\n!!!not-base64!!!\n{RemoteScriptBuilder.PayloadEndMarker}";
        RemoteScriptBuilder.TryExtractPayload(stdout, out var json).Should().BeFalse();
        json.Should().BeNull();
    }

    [Fact]
    public void BuildWrapperScript_Emits_Base64_Error_Marker_On_Failure()
    {
        var script = RemoteScriptBuilder.BuildWrapperScript(
            new RemoteTarget("192.0.2.10"),
            @"C:\vm.bin",
            "Get-Date");

        script.Should().Contain(RemoteScriptBuilder.ErrorB64Marker);
        script.Should().Contain("[System.Text.Encoding]::UTF8.GetBytes($message)");
    }

    [Fact]
    public void TryExtractError_Roundtrips_Chinese_Message()
    {
        const string Message = "连接到远程服务器 192.0.2.10 失败，并显示以下错误消息: 拒绝访问。";
        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(Message));
        var stderr = $"noise\r\n{RemoteScriptBuilder.ErrorB64Marker}\r\n{base64}\r\n";

        RemoteScriptBuilder.TryExtractError(stderr, out var decoded).Should().BeTrue();
        decoded.Should().Be(Message);
    }

    [Fact]
    public void TryExtractError_Fails_Without_Marker()
    {
        RemoteScriptBuilder.TryExtractError("plain error", out var message).Should().BeFalse();
        message.Should().BeNull();
    }

    [Fact]
    public void TryExtractError_Fails_On_Invalid_Base64()
    {
        var stderr = $"{RemoteScriptBuilder.ErrorB64Marker}\n!!!not-base64!!!";
        RemoteScriptBuilder.TryExtractError(stderr, out var message).Should().BeFalse();
        message.Should().BeNull();
    }
}
