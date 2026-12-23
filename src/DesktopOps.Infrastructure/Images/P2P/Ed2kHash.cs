using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace DesktopOps.Infrastructure.Images.P2P;

/// <summary>eD2k 文件哈希（9.28 MB 分块的 MD4 组合哈希）。</summary>
public static class Ed2kHash
{
    /// <summary>eD2k 分块大小（9500 KB）。</summary>
    public const int PartSize = 9728000;

    /// <summary>计算单块数据的 eD2k 哈希。</summary>
    /// <param name="data">数据。</param>
    /// <returns>32 位小写十六进制哈希。</returns>
    public static string Compute(ReadOnlySpan<byte> data) => Convert.ToHexString(Md4.Hash(data)).ToLowerInvariant();

    /// <summary>按 eD2k 规则计算文件哈希：小文件直接 MD4；大文件先对每个 9.28 MB 分块 MD4，再对拼接结果 MD4。</summary>
    /// <param name="stream">可读文件流。</param>
    /// <returns>32 位小写十六进制哈希。</returns>
    public static string Compute(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var length = stream.Length;
        if (length <= PartSize)
        {
            using var buffer = new MemoryStream((int)Math.Clamp(length, 0, PartSize));
            stream.CopyTo(buffer);
            return Compute(buffer.ToArray());
        }

        var partCount = (int)((length + PartSize - 1) / PartSize);
        var combined = new byte[partCount * 16];
        var partBuffer = new byte[PartSize];
        for (var part = 0; part < partCount; part++)
        {
            var read = ReadFully(stream, partBuffer);
            var digest = Md4.Hash(partBuffer.AsSpan(0, read));
            digest.CopyTo(combined, part * 16);
        }

        return Compute(combined);
    }

    /// <summary>计算文件路径的 eD2k 哈希。</summary>
    /// <param name="path">文件路径。</param>
    /// <returns>32 位小写十六进制哈希。</returns>
    public static string ComputeFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        return Compute(stream);
    }

    private static int ReadFully(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer, total, buffer.Length - total);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }
}

/// <summary>MD4 摘要实现（eD2k 校验所需，.NET 基础库未提供）。</summary>
internal static class Md4
{
    public static byte[] Hash(ReadOnlySpan<byte> data)
    {
        var bitLength = (ulong)data.Length * 8;
        var paddedLength = ((data.Length + 8) / 64 + 1) * 64;
        var message = new byte[paddedLength];
        data.CopyTo(message);
        message[data.Length] = 0x80;
        BinaryPrimitives.WriteUInt64LittleEndian(message.AsSpan(paddedLength - 8), bitLength);

        uint a = 0x67452301;
        uint b = 0xEFCDAB89;
        uint c = 0x98BADCFE;
        uint d = 0x10325476;

        var x = new uint[16];
        for (var offset = 0; offset < paddedLength; offset += 64)
        {
            for (var i = 0; i < 16; i++)
            {
                x[i] = BinaryPrimitives.ReadUInt32LittleEndian(message.AsSpan(offset + i * 4, 4));
            }

            var aa = a;
            var bb = b;
            var cc = c;
            var dd = d;

            for (var i = 0; i < 16; i++)
            {
                switch (i % 4)
                {
                    case 0:
                        a = RotateLeft(a + F(b, c, d) + x[i], 3);
                        break;
                    case 1:
                        d = RotateLeft(d + F(a, b, c) + x[i], 7);
                        break;
                    case 2:
                        c = RotateLeft(c + F(d, a, b) + x[i], 11);
                        break;
                    default:
                        b = RotateLeft(b + F(c, d, a) + x[i], 19);
                        break;
                }
            }

            int[] round2 = [0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15];
            for (var i = 0; i < 16; i++)
            {
                const uint k = 0x5A827999;
                switch (i % 4)
                {
                    case 0:
                        a = RotateLeft(a + G(b, c, d) + x[round2[i]] + k, 3);
                        break;
                    case 1:
                        d = RotateLeft(d + G(a, b, c) + x[round2[i]] + k, 5);
                        break;
                    case 2:
                        c = RotateLeft(c + G(d, a, b) + x[round2[i]] + k, 9);
                        break;
                    default:
                        b = RotateLeft(b + G(c, d, a) + x[round2[i]] + k, 13);
                        break;
                }
            }

            int[] round3 = [0, 8, 4, 12, 2, 10, 6, 14, 1, 9, 5, 13, 3, 11, 7, 15];
            for (var i = 0; i < 16; i++)
            {
                const uint k = 0x6ED9EBA1;
                switch (i % 4)
                {
                    case 0:
                        a = RotateLeft(a + H(b, c, d) + x[round3[i]] + k, 3);
                        break;
                    case 1:
                        d = RotateLeft(d + H(a, b, c) + x[round3[i]] + k, 9);
                        break;
                    case 2:
                        c = RotateLeft(c + H(d, a, b) + x[round3[i]] + k, 11);
                        break;
                    default:
                        b = RotateLeft(b + H(c, d, a) + x[round3[i]] + k, 15);
                        break;
                }
            }

            a += aa;
            b += bb;
            c += cc;
            d += dd;
        }

        var output = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(0, 4), a);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4, 4), b);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8, 4), c);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12, 4), d);
        return output;
    }

    private static uint F(uint x, uint y, uint z) => (x & y) | (~x & z);

    private static uint G(uint x, uint y, uint z) => (x & y) | (x & z) | (y & z);

    private static uint H(uint x, uint y, uint z) => x ^ y ^ z;

    private static uint RotateLeft(uint value, int bits) => (value << bits) | (value >> (32 - bits));
}
