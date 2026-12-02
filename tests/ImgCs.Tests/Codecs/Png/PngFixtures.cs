// PNG 测试夹具：用 ImageSharp 生成各色彩类型、位深与交错形态的样本。
using ImgCs.TestKit;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using IpColorType = SixLabors.ImageSharp.Formats.Png.PngColorType;

namespace ImgCs.Tests;

internal static class PngFixtures
{
    public static byte[] Rgba(int width, int height, ulong seed = 0xC0FFEE) =>
        TestCorpus.Build(TestCorpusProfile.Gradient, width, height, seed);

    public static byte[] Encode(
        int width,
        int height,
        IpColorType colorType = IpColorType.RgbWithAlpha,
        PngBitDepth bitDepth = PngBitDepth.Bit8,
        PngInterlaceMode interlace = PngInterlaceMode.None,
        int compressionLevel = 6,
        ulong seed = 0xC0FFEE)
    {
        var rgba = Rgba(width, height, seed);
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new PngEncoder
        {
            ColorType = colorType,
            BitDepth = bitDepth,
            InterlaceMethod = interlace,
            CompressionLevel = (SixLabors.ImageSharp.Formats.Png.PngCompressionLevel)compressionLevel,
        });
        return stream.ToArray();
    }

    /// <summary>解码参考：ImageSharp 的 RGBA8 输出。</summary>
    public static byte[] DecodeWithImageSharp(byte[] png)
    {
        using var image = Image.Load<Rgba32>(png);
        var pixels = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(pixels);
        return pixels;
    }
}
