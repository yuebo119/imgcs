// 全写不变量（评审报告第 3 节）：解码分配路径改用 GC.AllocateUninitializedArray 后，
// 每个解码器必须写满目标缓冲，否则调用方会看到未初始化内存。本文件用两种预填充
// （0x00 与 0xCC，float 用 0 与 NaN）各解码一次，输出必须逐字节相等。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Conformance")]
public class DecodeOverwriteTests
{
    private const int Width = 32;
    private const int Height = 32;

    private static byte[] OpaqueSource()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 0x0C0C);
        for (var i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        return rgba;
    }

    private static byte[] EncodeRgba(ImgCs.ImageFormat format, out int written)
    {
        var rgba = OpaqueSource();
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(Width, Height, format);
        var buffer = new byte[Math.Max(bound, 4096)];
        ImgCs.EncodeError error;
        var ok = format switch
        {
            ImgCs.ImageFormat.Jpeg => ImgCs.ImageCodec.TryEncodeJpeg(rgba, Width, Height, Width * 4, ImgCs.JpegEncodeOptions.Default, buffer, out written, out error),
            ImgCs.ImageFormat.Png => ImgCs.ImageCodec.TryEncodePng(rgba, Width, Height, Width * 4, ImgCs.PngEncodeOptions.Default, buffer, out written, out error),
            ImgCs.ImageFormat.Gif => ImgCs.ImageCodec.TryEncodeGif(rgba, Width, Height, Width * 4, ImgCs.GifEncodeOptions.Default, buffer, out written, out error),
            ImgCs.ImageFormat.Bmp => ImgCs.ImageCodec.TryEncodeBmp(rgba, Width, Height, Width * 4, ImgCs.BmpEncodeOptions.Default, buffer, out written, out error),
            ImgCs.ImageFormat.Tiff => ImgCs.ImageCodec.TryEncodeTiff(rgba, Width, Height, Width * 4, ImgCs.TiffEncodeOptions.Default, buffer, out written, out error),
            ImgCs.ImageFormat.Webp => ImgCs.ImageCodec.TryEncodeWebp(rgba, Width, Height, Width * 4, buffer, out written, out error),
            ImgCs.ImageFormat.Qoi => ImgCs.ImageCodec.TryEncodeQoi(rgba, Width, Height, Width * 4, buffer, out written, out error),
            ImgCs.ImageFormat.Tga => ImgCs.ImageCodec.TryEncodeTga(rgba, Width, Height, Width * 4, ImgCs.TgaEncodeOptions.Default, buffer, out written, out error),
            ImgCs.ImageFormat.Pbm => ImgCs.ImageCodec.TryEncodePbm(rgba, Width, Height, Width * 4, ImgCs.PbmEncodeOptions.Default, buffer, out written, out error),
            ImgCs.ImageFormat.Ico => ImgCs.ImageCodec.TryEncodeIco(rgba, Width, Height, Width * 4, buffer, out written, out error),
            ImgCs.ImageFormat.Cur => ImgCs.ImageCodec.TryEncodeCur(rgba, Width, Height, Width * 4, ImgCs.CurEncodeOptions.Default, buffer, out written, out error),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

        Assert.True(ok, $"{format} 编码失败：{error}");
        return buffer.AsSpan(0, written).ToArray();
    }

    [Theory]
    [InlineData(ImgCs.ImageFormat.Png)]
    [InlineData(ImgCs.ImageFormat.Jpeg)]
    [InlineData(ImgCs.ImageFormat.Gif)]
    [InlineData(ImgCs.ImageFormat.Bmp)]
    [InlineData(ImgCs.ImageFormat.Tiff)]
    [InlineData(ImgCs.ImageFormat.Webp)]
    [InlineData(ImgCs.ImageFormat.Qoi)]
    [InlineData(ImgCs.ImageFormat.Tga)]
    [InlineData(ImgCs.ImageFormat.Pbm)]
    [InlineData(ImgCs.ImageFormat.Ico)]
    [InlineData(ImgCs.ImageFormat.Cur)]
    public void DecodeInto_OverwritesPrefilledDestination(ImgCs.ImageFormat format)
    {
        var encoded = EncodeRgba(format, out _);
        var zeroed = new byte[Width * Height * 4];
        var prefilled = new byte[Width * Height * 4];
        Array.Fill(prefilled, (byte)0xCC);

        Assert.True(ImgCs.ImageCodec.TryDecodeInto(encoded, zeroed, Width * 4, out _, out var firstError), firstError.ToString());
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(encoded, prefilled, Width * 4, out _, out var secondError), secondError.ToString());
        Assert.Equal(zeroed, prefilled);
    }

    [Theory]
    [InlineData(ImgCs.PixelFormat.Gray8, 1)]
    [InlineData(ImgCs.PixelFormat.Rgb24, 3)]
    [InlineData(ImgCs.PixelFormat.Bgra32, 4)]
    public void DecodeInto_NonRgba32OverwritesPrefilledDestination(ImgCs.PixelFormat format, int bytesPerPixel)
    {
        var encoded = EncodeRgba(ImgCs.ImageFormat.Png, out _);
        var zeroed = new byte[Width * Height * bytesPerPixel];
        var prefilled = new byte[Width * Height * bytesPerPixel];
        Array.Fill(prefilled, (byte)0xCC);
        var options = new ImgCs.DecodeOptions { PixelFormat = format };

        Assert.True(ImgCs.ImageCodec.TryDecodeInto(encoded, zeroed, Width * bytesPerPixel, out _, out var firstError, options), firstError.ToString());
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(encoded, prefilled, Width * bytesPerPixel, out _, out var secondError, options), secondError.ToString());
        Assert.Equal(zeroed, prefilled);
    }

    [Theory]
    [InlineData(ImgCs.ImageFormat.Tiff)]
    [InlineData(ImgCs.ImageFormat.Exr)]
    public void DecodeFloatInto_OverwritesPrefilledDestination(ImgCs.ImageFormat format)
    {
        var rgba = new float[Width * Height * 4];
        for (var i = 0; i < rgba.Length; i++) rgba[i] = (i % 255) / 255f;

        var bound = ImgCs.ImageCodec.GetMaxEncodedSizeFloat(Width, Height, format);
        var buffer = new byte[Math.Max(bound, 4096)];
        ImgCs.EncodeError encodeError;
        bool encoded;
        int written;
        if (format == ImgCs.ImageFormat.Tiff)
        {
            encoded = ImgCs.ImageCodec.TryEncodeFloatTiff(rgba, Width, Height, Width * 4, ImgCs.TiffFloatEncodeOptions.Default, buffer, out written, out encodeError);
        }
        else
        {
            encoded = ImgCs.ImageCodec.TryEncodeFloatExr(rgba, Width, Height, Width * 4, ImgCs.ExrEncodeOptions.Default, buffer, out written, out encodeError);
        }

        Assert.True(encoded, encodeError.ToString());
        var stream = buffer.AsSpan(0, written).ToArray();
        var zeroed = new float[Width * Height * 4];
        var prefilled = new float[Width * Height * 4];
        Array.Fill(prefilled, float.NaN);

        Assert.True(ImgCs.ImageCodec.TryDecodeFloatInto(stream, zeroed, Width * 4, out _, out var firstError), firstError.ToString());
        Assert.True(ImgCs.ImageCodec.TryDecodeFloatInto(stream, prefilled, Width * 4, out _, out var secondError), secondError.ToString());
        Assert.Equal(zeroed, prefilled);
    }
}
