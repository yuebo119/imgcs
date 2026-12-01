// 模糊测试种子：用对照实现编码一张确定性语料 JPEG（只在 bench 工程使用，合规见 CR-07）。
using ImgCs.TestKit;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using SdcbImageFormat = Sdcb.SimdCodecs.Abstractions.ImageFormat;

namespace ImgCs.Benchmarks;

internal static class FuzzSeedJpeg
{
    public static byte[] Build(int width, int height)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 0xC0FFEE);
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var pngStream = new MemoryStream();
        image.Save(pngStream, new PngEncoder());

        using var decoded = ImageCodecs.Decode(pngStream.ToArray(), Sdcb.SimdCodecs.Abstractions.PixelFormat.Rgba32);
        using var output = new MemoryStream();
        ImageCodecs.Encode(decoded.Pixels, decoded.Width, decoded.Height, decoded.Format, SdcbImageFormat.Jpeg, output, decoded.Stride, new Sdcb.SimdCodecs.Jpeg.JpegEncodeOptions { Quality = 85 }, metadata: null);
        return output.ToArray();
    }
}
