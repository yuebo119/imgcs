// JPEG 测试夹具：用对照实现（黑盒公开 API）生成基线/渐进/不同采样的 JPEG，供解析与解码测试使用。
using ImgCs.TestKit;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using SdcbImageFormat = Sdcb.SimdCodecs.Abstractions.ImageFormat;
using SdcbJpegOptions = Sdcb.SimdCodecs.Jpeg.JpegEncodeOptions;
using SdcbSubsampling = Sdcb.SimdCodecs.Jpeg.JpegSubsampling;

namespace ImgCs.Tests;

internal static class JpegFixtures
{
    /// <summary>生成 RGBA8 测试图（梯度语料）。</summary>
    public static byte[] Rgba(int width, int height, ulong seed = 0xC0FFEE) =>
        TestCorpus.Build(TestCorpusProfile.Gradient, width, height, seed);

    /// <summary>
    /// 用对照实现编码 JPEG。参数覆盖能力矩阵的变体：基线/渐进，4:2:0 与 4:4:4，重启间隔。
    /// </summary>
    public static byte[] Encode(
        int width,
        int height,
        bool progressive = false,
        SdcbSubsampling subsampling = SdcbSubsampling.Chroma420,
        int quality = 85,
        int restartInterval = 0)
    {
        var rgba = Rgba(width, height);
        var png = EncodePng(rgba, width, height);

        using var decoded = ImageCodecs.Decode(png, Sdcb.SimdCodecs.Abstractions.PixelFormat.Rgba32);
        using var output = new MemoryStream();
        var options = new SdcbJpegOptions
        {
            Quality = quality,
            Progressive = progressive,
            Subsampling = subsampling,
            RestartInterval = restartInterval,
        };

        ImageCodecs.Encode(decoded.Pixels, decoded.Width, decoded.Height, decoded.Format, SdcbImageFormat.Jpeg, output, decoded.Stride, options, metadata: null);
        return output.ToArray();
    }

    /// <summary>用对照实现解码任意 JPEG（测试侧公用）。</summary>
    public static byte[] DecodeWithSdcbPublic(byte[] jpeg)
    {
        using var decoded = ImageCodecs.Decode(jpeg, Sdcb.SimdCodecs.Abstractions.PixelFormat.Rgba32);
        return decoded.Pixels.ToArray();
    }

    /// <summary>用 ImageSharp 解码任意 JPEG 为 RGBA8（CMYK/YCCK 的独立黑盒参考）。</summary>
    public static byte[] DecodeWithImageSharp(byte[] jpeg)
    {
        using var image = Image.Load<Rgba32>(jpeg);
        var rgba = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(rgba);
        return rgba;
    }

    /// <summary>渐进式 CMYK 夹具：对照实现的编码器只产出基线 CMYK，该样本由 PIL 13 生成（登记见 corpus-registry）。</summary>
    public static byte[] ProgressiveCmykSample()
    {
        using var stream = typeof(JpegFixtures).Assembly.GetManifestResourceStream(
            "ImgCs.Tests.TestData.Jpeg.cmyk_progressive_64.jpg")
            ?? throw new InvalidOperationException("缺少嵌入资源 cmyk_progressive_64.jpg");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>用 ImageSharp 编码指定色彩形态的 JPEG（灰度 / 4:2:2 / 4:4:4 / CMYK / YCCK 等）。</summary>
    public static byte[] EncodeWithColor(
        int width,
        int height,
        SixLabors.ImageSharp.Formats.Jpeg.JpegEncodingColor color,
        int quality = 90,
        ulong seed = 0xC0FFEE)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, seed);
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = quality, ColorType = color });
        return stream.ToArray();
    }

    private static byte[] EncodePng(byte[] rgba, int width, int height)
    {
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new PngEncoder());
        return stream.ToArray();
    }
}
