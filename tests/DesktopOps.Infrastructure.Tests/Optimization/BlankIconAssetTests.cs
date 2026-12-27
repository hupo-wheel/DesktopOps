using System.Buffers.Binary;
using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Optimization;

public sealed class BlankIconAssetTests
{
    [Fact]
    public void Embedded_BlankIcon_Is_Valid_And_Fully_Transparent()
    {
        var bytes = BlankIconAsset.Load();

        BlankIconAsset.IsValidIco(bytes).Should().BeTrue();
        BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4, 2)).Should().BeGreaterThanOrEqualTo(1);

        var count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4, 2));
        var sizes = new List<int>();
        for (var i = 0; i < count; i++)
        {
            var entry = bytes.AsSpan(6 + i * 16, 16);
            var size = BinaryPrimitives.ReadInt32LittleEndian(entry.Slice(8, 4));
            var offset = BinaryPrimitives.ReadInt32LittleEndian(entry.Slice(12, 4));
            var header = bytes.AsSpan(offset, 40);
            var width = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(4, 4));
            var height = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(8, 4)) / 2;
            var bpp = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(14, 2));
            sizes.Add(width);
            bpp.Should().Be(32);
            var pixels = bytes.AsSpan(offset + 40, width * height * 4);
            pixels.Length.Should().BeLessThanOrEqualTo(size);
            for (var p = 3; p < pixels.Length; p += 4)
            {
                pixels[p].Should().Be(0, "Blank.ico 必须是全透明像素");
            }
        }

        sizes.Should().Contain(16).And.Contain(32);
    }

    [Fact]
    public void IsValidIco_Rejects_Truncated_And_Corrupt_Data()
    {
        BlankIconAsset.IsValidIco([]).Should().BeFalse();
        BlankIconAsset.IsValidIco([0, 0, 1, 0, 1, 0]).Should().BeFalse();
        var bytes = BlankIconAsset.Load();
        BlankIconAsset.IsValidIco(bytes.AsSpan(0, bytes.Length - 10)).Should().BeFalse();
    }
}
