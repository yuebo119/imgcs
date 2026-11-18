// JPEG 端到端基准（T-M1-12）：同一份 JPEG 字节由三个实现解码，记录中位数与产物哈希。
// 对照实现只调用公开 API（compliance CR-05）。
using ImgCs.TestKit;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Formats.Png;
using SdcbImageFormat = Sdcb.SimdCodecs.Abstractions.ImageFormat;

namespace ImgCs.Benchmarks;

internal sealed class JpegDecodeCase : IBenchCase
{
    private readonly byte[] _jpeg;
    private readonly byte[] _destination;
    private readonly bool _ours;

    public JpegDecodeCase(string caseName, byte[] jpeg, bool ours)
    {
        CaseName = caseName;
        _jpeg = jpeg;
        _ours = ours;
        ImageCodecs.TryReadInfo(jpeg, out var info);
        Width = (int)info.Width;
        Height = (int)info.Height;
        _destination = new byte[Width * Height * 4];
    }

    public string CaseName { get; }

    public int Width { get; }

    public int Height { get; }

    public byte[] Run()
    {
        if (_ours)
        {
            ImageCodec.TryDecodeInto(_jpeg, _destination, Width * 4, out _, out _);
            return _destination;
        }

        using var decoded = ImageCodecs.Decode(_jpeg, PixelFormat.Rgba32);
        return decoded.Pixels.ToArray();
    }
}

internal sealed class ImageSharpDecodeCase : IBenchCase
{
    private readonly byte[] _jpeg;

    public ImageSharpDecodeCase(string caseName, byte[] jpeg)
    {
        CaseName = caseName;
        _jpeg = jpeg;
    }

    public string CaseName { get; }

    public byte[] Run()
    {
        using var image = Image.Load<Rgba32>(_jpeg);
        var pixels = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(pixels);
        return pixels;
    }
}

/// <summary>生成基准用 JPEG 字节：白噪声最难压，固定种子可复现。</summary>
internal static class JpegBenchCorpus
{
    public static byte[] EncodeJpeg(TestCorpusProfile profile, int width, int height, int quality = 85)
    {
        var rgba = TestCorpus.Build(profile, width, height, 0xC0FFEE);
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var pngStream = new MemoryStream();
        image.Save(pngStream, new PngEncoder());
        using var decoded = ImageCodecs.Decode(pngStream.ToArray(), PixelFormat.Rgba32);
        using var output = new MemoryStream();
        ImageCodecs.Encode(decoded.Pixels, decoded.Width, decoded.Height, decoded.Format, SdcbImageFormat.Jpeg, output, decoded.Stride, new Sdcb.SimdCodecs.Jpeg.JpegEncodeOptions { Quality = quality }, metadata: null);
        return output.ToArray();
    }
}
