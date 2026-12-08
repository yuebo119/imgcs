// IR-06 6b（ADR-035）：PNG 灰度直写。Gray8 目标跳过 RGBA8 中转，结果与中转路径逐字节一致。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Png")]
public class PngGray8DirectTests
{
    private const int Width = 8;
    private const int Height = 6;

    [Fact]
    public void GrayPng_DirectMatchesRgbaIntermediate()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 41);
        var png = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Png)];
        Assert.True(ImageCodec.TryEncodePng(rgba, Width, Height, Width * 4, new PngEncodeOptions { ColorType = PngColorType.Grayscale }, png, out var written, out var encodeError), encodeError.ToString());

        var direct = new byte[Width * Height];
        Assert.True(ImageCodec.TryDecodeInto(png.AsSpan(0, written), direct, Width, out _, out var error, new DecodeOptions { PixelFormat = PixelFormat.Gray8 }), error.ToString());

        Assert.True(ImageCodec.TryDecode(png.AsSpan(0, written), out var viaRgba, out _, out var rgbaError), rgbaError.ToString());
        for (var i = 0; i < Width * Height; i++)
        {
            Assert.Equal(viaRgba[i * 4], direct[i]);
        }
    }

    [Fact]
    public void Gray16Source_DirectMatchesNormalized()
    {
        var samples = new ushort[Width * Height];
        for (var i = 0; i < samples.Length; i++) samples[i] = (ushort)(i * 1234 + 7);

        var png = BuildPng16Gray(samples);
        var direct = new byte[Width * Height];
        Assert.True(ImageCodec.TryDecodeInto(png, direct, Width, out var info, out var error, new DecodeOptions { PixelFormat = PixelFormat.Gray8 }), error.ToString());
        Assert.Equal(16, info.BitsPerChannel);

        for (var i = 0; i < samples.Length; i++)
        {
            Assert.Equal((byte)((samples[i] + 128) / 257), direct[i]);
        }
    }

    [Fact]
    public void RgbPng_DirectTakesRedChannel()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 41);
        var png = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Png)];
        Assert.True(ImageCodec.TryEncodePng(rgba, Width, Height, Width * 4, new PngEncodeOptions { ColorType = PngColorType.Rgb }, png, out var written, out var encodeError), encodeError.ToString());

        var direct = new byte[Width * Height];
        Assert.True(ImageCodec.TryDecodeInto(png.AsSpan(0, written), direct, Width, out _, out var error, new DecodeOptions { PixelFormat = PixelFormat.Gray8 }), error.ToString());

        Assert.True(ImageCodec.TryDecode(png.AsSpan(0, written), out var viaRgba, out _, out _));
        for (var i = 0; i < Width * Height; i++)
        {
            Assert.Equal(viaRgba[i * 4], direct[i]);
        }
    }

    private static byte[] BuildPng16Gray(ushort[] samples)
    {
        var raw = new byte[(Width * 2 + 1) * Height];
        var offset = 0;
        for (var y = 0; y < Height; y++)
        {
            raw[offset++] = 0;
            for (var x = 0; x < Width; x++)
            {
                var value = samples[y * Width + x];
                raw[offset++] = (byte)(value >> 8);
                raw[offset++] = (byte)value;
            }
        }

        byte[] compressed;
        using (var output = new MemoryStream())
        {
            using (var zlib = new System.IO.Compression.ZLibStream(output, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(raw);
            }

            compressed = output.ToArray();
        }

        byte[] skeleton =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
        ];

        var ihdr = new byte[13];
        ihdr[0] = 0;
        ihdr[1] = 0;
        ihdr[2] = 0;
        ihdr[3] = Width;
        ihdr[4] = 0;
        ihdr[5] = 0;
        ihdr[6] = 0;
        ihdr[7] = Height;
        ihdr[8] = 16;

        var png = MetadataSamples.InsertPngChunk(skeleton, "IHDR", ihdr);
        return MetadataSamples.InsertPngChunk(png, "IDAT", compressed);
    }
}
