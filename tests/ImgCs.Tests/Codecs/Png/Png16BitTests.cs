// IR-11（ADR-035）：PNG 16 位解码直出。16 位源按 color type 直写 16 位小端布局，逐样本相等。
using System.IO.Compression;
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Png")]
public class Png16BitTests
{
    private const int Width = 4;
    private const int Height = 3;

    [Fact]
    public void Gray16_DecodesToGray16()
    {
        var samples = new ushort[Width * Height];
        for (var i = 0; i < samples.Length; i++) samples[i] = (ushort)(i * 4369);
        var png = BuildPng16(0, samples);

        Assert.True(ImageCodec.TryDecode(png, out var pixels, out var info, out var error, new DecodeOptions { PixelFormat = PixelFormat.Gray16 }), error.ToString());
        Assert.Equal(16, info.BitsPerChannel);
        Assert.True(info.IsGrayscale);
        Assert.Equal(Width * Height * 2, pixels.Length);
        for (var i = 0; i < samples.Length; i++)
        {
            Assert.Equal(samples[i], (ushort)(pixels[i * 2] | pixels[i * 2 + 1] << 8));
        }
    }

    [Fact]
    public void Rgb48_DecodesToRgb48()
    {
        var samples = new ushort[Width * Height * 3];
        for (var i = 0; i < samples.Length; i++) samples[i] = (ushort)(i * 257);
        var png = BuildPng16(2, samples);

        Assert.True(ImageCodec.TryDecode(png, out var pixels, out var info, out var error, new DecodeOptions { PixelFormat = PixelFormat.Rgb48 }), error.ToString());
        Assert.Equal(16, info.BitsPerChannel);
        Assert.False(info.HasAlpha);
        Assert.Equal(Width * Height * 6, pixels.Length);
        for (var i = 0; i < samples.Length; i++)
        {
            Assert.Equal(samples[i], (ushort)(pixels[i * 2] | pixels[i * 2 + 1] << 8));
        }
    }

    [Fact]
    public void Rgba64_DecodesToRgba64()
    {
        var samples = new ushort[Width * Height * 4];
        for (var i = 0; i < samples.Length; i++) samples[i] = (ushort)(i * 193);
        var png = BuildPng16(6, samples);

        Assert.True(ImageCodec.TryDecode(png, out var pixels, out var info, out var error, new DecodeOptions { PixelFormat = PixelFormat.Rgba64 }), error.ToString());
        Assert.Equal(16, info.BitsPerChannel);
        Assert.True(info.HasAlpha);
        Assert.Equal(Width * Height * 8, pixels.Length);
        for (var i = 0; i < samples.Length; i++)
        {
            Assert.Equal(samples[i], (ushort)(pixels[i * 2] | pixels[i * 2 + 1] << 8));
        }
    }

    [Fact]
    public void Rgb48Source_Rgba64Target_FillsOpaqueAlpha()
    {
        var samples = new ushort[Width * Height * 3];
        for (var i = 0; i < samples.Length; i++) samples[i] = (ushort)(i * 257);
        var png = BuildPng16(2, samples);

        Assert.True(ImageCodec.TryDecode(png, out var pixels, out _, out var error, new DecodeOptions { PixelFormat = PixelFormat.Rgba64 }), error.ToString());
        for (var i = 0; i < Width * Height; i++)
        {
            Assert.Equal(65535, (ushort)(pixels[i * 8 + 6] | pixels[i * 8 + 7] << 8));
        }
    }

    [Fact]
    public void Gray16Source_EightBitLayout_Normalizes()
    {
        var samples = new ushort[Width * Height];
        samples[0] = 0;
        samples[1] = 65535;
        samples[2] = 32768;
        samples[3] = 257;
        var png = BuildPng16(0, samples);

        Assert.True(ImageCodec.TryDecode(png, out var pixels, out _, out var error, new DecodeOptions { PixelFormat = PixelFormat.Rgba32 }), error.ToString());
        Assert.Equal(0, pixels[0]);
        Assert.Equal(255, pixels[4]);
        // 32768 → (32768*255+32767)/65535 = 128
        Assert.Equal(128, pixels[8]);
        Assert.Equal(1, pixels[12]);
    }

    [Fact]
    public void NonPngHighDepthSource_StillRejected()
    {
        // P6 16 位（maxval 65535）的 PBM 源：位深 16，请求 16 位布局仍显式拒绝（ADR-022 决策 3）。
        var header = System.Text.Encoding.ASCII.GetBytes($"P6\n{Width} {Height}\n65535\n");
        var pbm = new byte[header.Length + Width * Height * 6];
        header.CopyTo(pbm, 0);
        for (var i = header.Length; i < pbm.Length; i++) pbm[i] = (byte)(i & 0xFF);

        Assert.False(ImageCodec.TryDecode(pbm, out _, out var info, out var error, new DecodeOptions { PixelFormat = PixelFormat.Rgba64 }));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
        Assert.Equal(default, info);
    }

    /// <summary>构造 16 位 PNG（非交错）：IHDR + zlib(IDAT) + IEND。</summary>
    private static byte[] BuildPng16(int colorType, ushort[] samples)
    {
        var channels = colorType switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => throw new ArgumentOutOfRangeException(nameof(colorType)) };
        var rowBytes = Width * channels * 2;
        var raw = new byte[(rowBytes + 1) * Height];
        var offset = 0;
        for (var y = 0; y < Height; y++)
        {
            raw[offset++] = 0; // filter None
            for (var x = 0; x < Width * channels; x++)
            {
                var value = samples[y * Width * channels + x];
                raw[offset++] = (byte)(value >> 8);
                raw[offset++] = (byte)value;
            }
        }

        byte[] compressed;
        using (var output = new MemoryStream())
        {
            using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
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
        WriteUInt32Big(ihdr, 0, Width);
        WriteUInt32Big(ihdr, 4, Height);
        ihdr[8] = 16;
        ihdr[9] = (byte)colorType;

        var png = MetadataSamples.InsertPngChunk(skeleton, "IHDR", ihdr);
        return MetadataSamples.InsertPngChunk(png, "IDAT", compressed);
    }

    private static void WriteUInt32Big(byte[] target, int offset, uint value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }
}
