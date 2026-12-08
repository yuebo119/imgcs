// IR-13（ADR-035）：JPEG 按内容优化的 Huffman 表。默认关闭产物不变；开启后体积下降且像素一致。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Jpeg")]
public class JpegOptimizeHuffmanTests
{
    private const int Width = 64;
    private const int Height = 64;

    [Fact]
    public void OptimizedTables_ShrinkAndKeepPixels()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, Width, Height, 23);
        var standard = Encode(rgba, optimize: false, out var standardWritten);
        var optimized = Encode(rgba, optimize: true, out var optimizedWritten);

        Assert.True(optimizedWritten < standardWritten, $"优化表 {optimizedWritten} B 应小于标准表 {standardWritten} B");

        Assert.True(ImageCodec.TryDecode(standard.AsSpan(0, standardWritten), out var standardPixels, out _, out var e1), e1.ToString());
        Assert.True(ImageCodec.TryDecode(optimized.AsSpan(0, optimizedWritten), out var optimizedPixels, out _, out var e2), e2.ToString());
        Assert.True(standardPixels.AsSpan().SequenceEqual(optimizedPixels), "两种表的解码像素应逐字节一致（量化相同，仅熵编码不同）");
    }

    [Fact]
    public void OptimizedTables_AreReadableByReferenceDecoder()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, Width, Height, 23);
        var standard = Encode(rgba, optimize: false, out var standardWritten);
        var optimized = Encode(rgba, optimize: true, out var optimizedWritten);

        // 两个解码器的 IDCT 与色彩转换实现不同，用「优化表对标准表」的相对 PSNR 判读，
        // 避免把跨实现差异误判成优化表位流错误。
        var standardPsnr = ReferencePsnr(standard.AsSpan(0, standardWritten));
        var optimizedPsnr = ReferencePsnr(optimized.AsSpan(0, optimizedWritten));
        Assert.True(standardPsnr - optimizedPsnr <= 0.5, $"优化表 PSNR {optimizedPsnr:F2} dB 相对标准表 {standardPsnr:F2} dB 下降超过 0.5 dB");
    }

    private static double ReferencePsnr(ReadOnlySpan<byte> encoded)
    {
        var bytes = encoded.ToArray();
        using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(bytes);
        var reference = new byte[Width * Height * 4];
        image.CopyPixelDataTo(reference);
        Assert.True(ImageCodec.TryDecode(bytes, out var pixels, out _, out var error), error.ToString());

        var sum = 0.0;
        var count = 0;
        for (var i = 0; i < reference.Length; i++)
        {
            if (i % 4 == 3) continue;
            var diff = reference[i] - pixels[i];
            sum += diff * diff;
            count++;
        }

        var mse = sum / count;
        return mse == 0 ? 99.0 : 10 * Math.Log10(255.0 * 255.0 / mse);
    }

    [Fact]
    public void DefaultOptions_KeepStandardTableOutput()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 23);
        var fromDefault = Encode(rgba, optimize: false, out var defaultWritten);
        var explicitOff = Encode(rgba, optimize: false, out var explicitWritten);
        Assert.Equal(defaultWritten, explicitWritten);
        Assert.True(fromDefault.AsSpan(0, defaultWritten).SequenceEqual(explicitOff.AsSpan(0, explicitWritten)));
        Assert.False(JpegEncodeOptions.Default.OptimizeHuffmanTables);
    }

    private static byte[] Encode(byte[] rgba, bool optimize, out int written)
    {
        var jpeg = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Jpeg)];
        var options = new JpegEncodeOptions { OptimizeHuffmanTables = optimize };
        Assert.True(ImageCodec.TryEncodeJpeg(rgba, Width, Height, Width * 4, options, jpeg, out written, out var error), error.ToString());
        return jpeg;
    }
}
