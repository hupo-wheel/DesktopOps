using DesktopOps.Core.Design.MaterialColor;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Design.MaterialColor;

public sealed class MonetSeedSelectionTests
{
    [Fact]
    public void Quantize_Returns_Empty_For_No_Opaque_Pixels()
    {
        WallpaperColorQuantizer.Quantize([]).Should().BeEmpty();
        WallpaperColorQuantizer.Quantize([0x00FF0000u, 0x0000FF00u]).Should().BeEmpty();
    }

    [Fact]
    public void Quantize_Keeps_Distinct_Color_Regions_With_Matching_Shares()
    {
        var pixels = new List<uint>();
        for (var i = 0; i < 70; i++)
        {
            pixels.Add(0xFF1565C0u);
        }

        for (var i = 0; i < 20; i++)
        {
            pixels.Add(0xFFC62828u);
        }

        for (var i = 0; i < 10; i++)
        {
            pixels.Add(0xFF2E7D32u);
        }

        var clusters = WallpaperColorQuantizer.Quantize(pixels.ToArray());

        clusters.Should().HaveCountGreaterThanOrEqualTo(3);
        clusters[0].Argb.Should().Be(0xFF1565C0u);
        clusters[0].PopulationShare.Should().BeApproximately(0.7, 0.01);
        clusters.Sum(c => c.PopulationShare).Should().BeApproximately(1.0, 1e-9);
        clusters.Should().OnlyContain(c => (c.Argb >> 24) == 0xFF);
    }

    [Fact]
    public void ExtractSeed_Favors_Dominant_Vivid_Region_Over_Rare_High_Chroma_Accent()
    {
        var pixels = new List<uint>();
        // 大面积的中等彩度蓝 + 少量极亮荧光绿点缀
        for (var i = 0; i < 900; i++)
        {
            pixels.Add(0xFF2F6FD6u);
        }

        for (var i = 0; i < 12; i++)
        {
            pixels.Add(0xFF00FF66u);
        }

        var seed = WallpaperSeedExtractor.ExtractSeed(pixels.ToArray());

        seed.Should().NotBeNull();
        var hct = HctColor.FromArgb(seed!.Value);
        hct.Hue.Should().BeInRange(230, 280, "大面积蓝色区域应主导种子色");
    }

    [Fact]
    public void ExtractSeed_Is_Stable_Across_Pixel_Order_And_Gradient_Content()
    {
        var pixels = new List<uint>();
        for (var y = 0; y < 32; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                var r = (byte)(40 + (x * 5));
                var g = (byte)(90 + (y * 3));
                var b = (byte)(180 - (x * 2));
                pixels.Add((uint)((0xFF << 24) | (r << 16) | (g << 8) | b));
            }
        }

        var forward = WallpaperSeedExtractor.ExtractSeed(pixels.ToArray());
        var reversedInput = pixels.ToArray();
        Array.Reverse(reversedInput);
        var reversed = WallpaperSeedExtractor.ExtractSeed(reversedInput);

        forward.Should().NotBeNull();
        reversed.Should().Be(forward);
    }

    [Fact]
    public void ExtractSeed_Returns_Null_For_Grayscale_Gradient()
    {
        var pixels = new List<uint>();
        for (var i = 0; i < 64; i++)
        {
            var v = (byte)(20 + (i * 3));
            pixels.Add((uint)((0xFF << 24) | (v << 16) | (v << 8) | v));
        }

        WallpaperSeedExtractor.ExtractSeed(pixels.ToArray()).Should().BeNull();
    }

    [Fact]
    public void Scorer_Rejects_Gray_Dark_And_Bright_Clusters()
    {
        var share = 0.5;
        MonetSeedScorer.Score(new WallpaperCluster(0xFF808080u, share, HctColor.FromArgb(0xFF808080u)))
            .Should().Be(0);
        MonetSeedScorer.Score(new WallpaperCluster(0xFF000000u, share, HctColor.FromArgb(0xFF000000u)))
            .Should().Be(0);
        MonetSeedScorer.Score(new WallpaperCluster(0xFFFFFFFFu, share, HctColor.FromArgb(0xFFFFFFFFu)))
            .Should().Be(0);
        MonetSeedScorer.Score(new WallpaperCluster(0xFF1E6FD9u, 0, HctColor.FromArgb(0xFF1E6FD9u)))
            .Should().Be(0);
    }

    [Fact]
    public void Scorer_Prefers_Higher_Chroma_At_Equal_Population()
    {
        var muted = new WallpaperCluster(0xFF7A8A9Au, 0.5, HctColor.FromArgb(0xFF7A8A9Au));
        var vivid = new WallpaperCluster(0xFF1E6FD9u, 0.5, HctColor.FromArgb(0xFF1E6FD9u));

        MonetSeedScorer.Score(vivid).Should().BeGreaterThan(MonetSeedScorer.Score(muted));
        MonetSeedScorer.SelectSeed([muted, vivid]).Should().Be(vivid.Argb);
    }
}
