// 模糊测试种子：用对照实现的公开 API 为每种格式生成一份合法小流。
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.PixelFormats;

namespace ImgCs.Benchmarks;

internal static class FuzzSeeds
{
    /// <summary>返回 (种子字节, 宽, 高)；未知格式返回 null。</summary>
    public static (byte[] Data, int Width, int Height)? Build(string format, int width = 48, int height = 40)
    {
        var rgba = ImgCs.TestKit.TestCorpus.Build(ImgCs.TestKit.TestCorpusProfile.Gradient, width, height, 0x5EED);
        var data = Build(format, rgba, width, height);
        return data is null ? null : (data, width, height);
    }

    /// <summary>用给定像素编码指定格式（供采样器按语料生成流）。</summary>
    public static byte[]? Build(string format, byte[] rgba, int width, int height)
    {
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        IImageEncoder? encoder = format switch
        {
            "png" => new SixLabors.ImageSharp.Formats.Png.PngEncoder(),
            "gif" => new SixLabors.ImageSharp.Formats.Gif.GifEncoder(),
            "bmp" => new SixLabors.ImageSharp.Formats.Bmp.BmpEncoder(),
            "tga" => new SixLabors.ImageSharp.Formats.Tga.TgaEncoder(),
            "tiff" => new SixLabors.ImageSharp.Formats.Tiff.TiffEncoder(),
            "qoi" => new SixLabors.ImageSharp.Formats.Qoi.QoiEncoder(),
            "pbm" => new SixLabors.ImageSharp.Formats.Pbm.PbmEncoder(),
            "webp" => new SixLabors.ImageSharp.Formats.Webp.WebpEncoder
            {
                FileFormat = SixLabors.ImageSharp.Formats.Webp.WebpFileFormatType.Lossless,
            },
            _ => null,
        };

        if (encoder is null) return null;
        image.Save(stream, encoder);
        return stream.ToArray();
    }

    public static readonly string[] Formats = ["jpeg", "png", "gif", "bmp", "tga", "tiff", "qoi", "pbm", "webp"];
}
