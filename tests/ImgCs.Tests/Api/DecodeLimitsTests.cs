// IR-15（ADR-035）：超大图上限可放宽。默认一亿像素上限不变；显式开启后可读 134 MP 头；
// 工作集预算在分配前拒绝。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class DecodeLimitsTests
{
    [Fact]
    public void AboveDefaultPixels_Allows134MpHeader()
    {
        var png = BuildPngHeader(16384, 8192);

        Assert.False(ImageCodec.TryReadInfo(png, out _, out var error));
        Assert.Equal(DecodeError.DimensionTooLarge, error);

        var relaxed = new DecodeOptions { AllowAboveDefaultPixels = true, MaxPixels = 200_000_000 };
        Assert.True(ImageCodec.TryReadInfo(png, out var info, out var relaxedError, relaxed), relaxedError.ToString());
        Assert.Equal(16384, info.Width);
        Assert.Equal(8192, info.Height);
    }

    [Fact]
    public void AboveDefaultPixels_StillRejectsAboveAbsoluteLimit()
    {
        var png = BuildPngHeader(16384, 8192);
        var tooSmall = new DecodeOptions { AllowAboveDefaultPixels = true, MaxPixels = 100_000_000 };
        Assert.False(ImageCodec.TryReadInfo(png, out _, out var error, tooSmall));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
    }

    [Fact]
    public void WorkingSetBudget_RejectsBeforeAllocation()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 32, 32, 5);
        var png = new byte[ImageCodec.GetMaxEncodedSize(32, 32, ImageFormat.Png)];
        Assert.True(ImageCodec.TryEncodePng(rgba, 32, 32, 32 * 4, PngEncodeOptions.Default, png, out var written, out var encodeError), encodeError.ToString());

        var budget = new DecodeOptions { MaxWorkingSetBytes = 1024 };
        Assert.False(ImageCodec.TryDecode(png.AsSpan(0, written), out _, out _, out var error, budget));
        Assert.Equal(DecodeError.DimensionTooLarge, error);

        var enough = new DecodeOptions { MaxWorkingSetBytes = 32 * 32 * 4 };
        Assert.True(ImageCodec.TryDecode(png.AsSpan(0, written), out var pixels, out _, out var okError, enough), okError.ToString());
        Assert.Equal(32 * 32 * 4, pixels.Length);
    }

    [Fact]
    public void DefaultOptions_KeepOneHundredMillionLimit()
    {
        Assert.Equal(100_000_000, DecodeOptions.Default.MaxPixels);
        Assert.False(DecodeOptions.Default.AllowAboveDefaultPixels);
        Assert.Equal(0, DecodeOptions.Default.MaxWorkingSetBytes);
        Assert.False(DecodeOptions.Default.IsValid(16384, 8192));
    }

    /// <summary>只含 IHDR 与 IEND 的 PNG：InfoOnly 读头足够，不解码像素。</summary>
    private static byte[] BuildPngHeader(int width, int height)
    {
        byte[] skeleton =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
        ];

        var ihdr = new byte[13];
        WriteUInt32Big(ihdr, 0, (uint)width);
        WriteUInt32Big(ihdr, 4, (uint)height);
        ihdr[8] = 8; // 位深
        ihdr[9] = 6; // RGBA
        return MetadataSamples.InsertPngChunk(skeleton, "IHDR", ihdr);
    }

    private static void WriteUInt32Big(byte[] target, int offset, uint value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }
}
