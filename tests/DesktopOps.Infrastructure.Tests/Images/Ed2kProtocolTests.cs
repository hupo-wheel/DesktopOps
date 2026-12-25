using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using DesktopOps.Infrastructure.Images.P2P;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class Ed2kProtocolTests
{
    [Fact]
    public void BuildLoginPayload_Includes_OldFormat_Tags()
    {
        var hash = Enumerable.Range(0, 16).Select(i => (byte)(i + 1)).ToArray();

        var payload = Ed2kServerSession.BuildLoginPayload(hash);

        payload.AsSpan(0, 16).ToArray().Should().Equal(hash);
        BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(16, 4)).Should().Be(0);
        BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(20, 2)).Should().Be(0);
        BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(22, 4)).Should().Be(4);

        var tags = ParseTags(payload.AsSpan(26));
        tags["name"].Should().Be("DesktopOps");
        Convert.ToUInt32(tags["version"], CultureInfo.InvariantCulture).Should().Be(0x3C);
        Convert.ToUInt32(tags["serverFlags"], CultureInfo.InvariantCulture).Should().Be(0x0118);
        Convert.ToUInt32(tags["emuleVersion"], CultureInfo.InvariantCulture).Should().Be((70u << 10) | (1u << 7));
    }

    [Fact]
    public void BuildClientHelloPayload_Has_HashSize_Prefix_And_Tags()
    {
        var hash = Enumerable.Range(0, 16).Select(i => (byte)(i + 1)).ToArray();

        var payload = Ed2kServerSession.BuildClientHelloPayload(hash);

        payload[0].Should().Be(0x10);
        payload.AsSpan(1, 16).ToArray().Should().Equal(hash);
        BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(17, 4)).Should().Be(0);
        BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(21, 2)).Should().Be(0);
        BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(23, 4)).Should().Be(4);
        var tags = ParseTags(payload.AsSpan(27));
        tags["name"].Should().Be("DesktopOps");
        Convert.ToUInt32(tags["version"], CultureInfo.InvariantCulture).Should().Be(0x3C);
        Convert.ToUInt32(tags["miscOptions2"], CultureInfo.InvariantCulture).Should().Be((1u << 4) | (1u << 10) | (1u << 13));
    }

    [Fact]
    public void BuildGetSourcesPayload_Uses_Size_Format_For_Small_And_Large_Files()
    {
        var hash = Enumerable.Repeat((byte)0xAB, 16).ToArray();

        var small = Ed2kServerSession.BuildGetSourcesPayload(hash, 123456789);
        var large = Ed2kServerSession.BuildGetSourcesPayload(hash, 9521555456L);

        small.Should().HaveCount(20);
        BinaryPrimitives.ReadUInt32LittleEndian(small.AsSpan(16, 4)).Should().Be(123456789);
        large.Should().HaveCount(28);
        BinaryPrimitives.ReadUInt32LittleEndian(large.AsSpan(16, 4)).Should().Be(0);
        BinaryPrimitives.ReadUInt64LittleEndian(large.AsSpan(20, 8)).Should().Be(9521555456L);
    }

    [Fact]
    public void ParseFoundSources_Handles_Zero_And_Multiple_Sources()
    {
        var hash = Enumerable.Repeat((byte)0x11, 16).ToArray();
        var empty = new byte[17];
        hash.CopyTo(empty, 0);

        Ed2kServerSession.ParseFoundSources(empty, hash).Should().BeEmpty();

        var payload = new byte[17 + 12];
        hash.CopyTo(payload, 0);
        payload[16] = 2;
        new byte[] { 1, 2, 3, 4 }.CopyTo(payload, 17);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(21, 2), 4661);
        new byte[] { 5, 6, 7, 8 }.CopyTo(payload, 23);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(27, 2), 4672);

        var sources = Ed2kServerSession.ParseFoundSources(payload, hash);

        sources.Should().HaveCount(2);
        sources[0].Should().Be(new IPEndPoint(new IPAddress(new byte[] { 1, 2, 3, 4 }), 4661));
        sources[1].Should().Be(new IPEndPoint(new IPAddress(new byte[] { 5, 6, 7, 8 }), 4672));
    }

    [Fact]
    public async Task AskSourcesAsync_Sends_FileSize_And_Returns_On_Zero_Count()
    {
        var hash = Enumerable.Repeat((byte)0x22, 16).ToArray();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var endpoint = (IPEndPoint)listener.LocalEndpoint;
            var receivedPayload = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var serverTask = Task.Run(async () =>
            {
                using var server = await listener.AcceptTcpClientAsync();
                var stream = server.GetStream();
                var header = new byte[5];
                await stream.ReadExactlyAsync(header);
                var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1, 4));
                var body = new byte[length];
                await stream.ReadExactlyAsync(body);
                receivedPayload.TrySetResult(body);
                var responsePayload = new byte[17];
                hash.CopyTo(responsePayload, 0);
                await Ed2kServerSession.SendPacketAsync(stream, 0x42, responsePayload, CancellationToken.None);
                await Task.Delay(1000);
            });

            var server = new TcpClient();
            await server.ConnectAsync(endpoint.Address, endpoint.Port);
            using var session = new Ed2kServerSession(server);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var stopwatch = Stopwatch.StartNew();
            var sources = await session.AskSourcesAsync(Convert.ToHexString(hash), 9521555456L, cts.Token);

            sources.Should().BeEmpty();
            stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3));
            var body = await receivedPayload.Task.WaitAsync(TimeSpan.FromSeconds(2));
            body[0].Should().Be(0x19);
            body.AsSpan(1).ToArray().Should().Equal(Ed2kServerSession.BuildGetSourcesPayload(hash, 9521555456L));
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            listener.Stop();
        }
    }

    private static Dictionary<string, object> ParseTags(ReadOnlySpan<byte> tags)
    {
        var result = new Dictionary<string, object>(StringComparer.Ordinal);
        var offset = 0;
        while (offset < tags.Length)
        {
            var type = tags[offset++];
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(tags.Slice(offset, 2));
            offset += 2;
            var nameId = tags[offset++];
            _ = nameLength;
            var name = nameId switch
            {
                0x01 => "name",
                0x11 => "version",
                0x20 => "serverFlags",
                0xFB => "emuleVersion",
                0xFE => "miscOptions2",
                _ => $"0x{nameId:X2}"
            };

            if (type == 0x02)
            {
                var length = BinaryPrimitives.ReadUInt16LittleEndian(tags.Slice(offset, 2));
                offset += 2;
                result[name] = System.Text.Encoding.UTF8.GetString(tags.Slice(offset, length));
                offset += length;
            }
            else if (type == 0x03)
            {
                result[name] = BinaryPrimitives.ReadUInt32LittleEndian(tags.Slice(offset, 4));
                offset += 4;
            }
            else
            {
                throw new InvalidOperationException($"Unexpected tag type 0x{type:X2}.");
            }
        }

        return result;
    }
}
