// AOT 发布产物探针（T-M0-16）：被 AOT 链接的程序集必须能在无 JIT 环境跑通本程序。
// 覆盖 9 格式的编解码往返：无损格式要求逐字节一致，有损与量化格式只要求解码成功且尺寸正确。
using ImgCs;

namespace ImgCs.AotProbe;

public static class Program
{
    private static readonly ImageFormat[] Formats =
    [
        ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Gif, ImageFormat.Bmp, ImageFormat.Tiff,
        ImageFormat.Tga, ImageFormat.Qoi, ImageFormat.Pbm, ImageFormat.Webp,
    ];

    public static int Main()
    {
        var failures = RunCases();
        Console.WriteLine(failures == 0 ? "aot-probe: 全部用例通过" : $"aot-probe: 失败 {failures} 项");
        return failures == 0 ? 0 : 1;
    }

    private static int RunCases()
    {
        var failures = 0;

        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        if (ImageCodec.DetectFormat(png) != ImageFormat.Png)
        {
            Console.Error.WriteLine("格式识别失败：PNG 前缀未识别");
            failures++;
        }

        var info = new ImageInfo(ImageFormat.Png, 16, 16, bitsPerChannel: 8, hasAlpha: true);
        if (info.RgbaByteCount != 16 * 16 * 4)
        {
            Console.Error.WriteLine("ImageInfo 计算失败");
            failures++;
        }

        foreach (var format in Formats)
        {
            if (!ImageCodec.IsDecodeSupported(format) || !ImageCodec.IsEncodeSupported(format))
            {
                Console.Error.WriteLine($"能力表失败：{format} 未声明支持");
                failures++;
                continue;
            }

            failures += RoundTrip(format);
        }

        return failures;
    }

    private static int RoundTrip(ImageFormat format)
    {
        const int size = 64;
        var rgba = BuildCorpus(size, size);
        var bound = ImageCodec.GetMaxEncodedSize(size, size, format, null);
        var encoded = new byte[bound];
        if (!ImageCodec.TryEncode(rgba, size, size, size * 4, format, null, encoded, out var written, out var encodeError))
        {
            Console.Error.WriteLine($"{format} 编码失败：{encodeError}");
            return 1;
        }

        var decoded = new byte[size * size * 4];
        if (!ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, size * 4, out var info, out var decodeError))
        {
            Console.Error.WriteLine($"{format} 解码失败：{decodeError}");
            return 1;
        }

        if (info.Width != size || info.Height != size)
        {
            Console.Error.WriteLine($"{format} 尺寸不符：{info.Width}x{info.Height}");
            return 1;
        }

        // 有损（JPEG）与量化（GIF）不做逐字节比对；其余格式要求往返一致
        if (format is ImageFormat.Jpeg or ImageFormat.Gif)
        {
            return 0;
        }

        if (!decoded.AsSpan().SequenceEqual(rgba))
        {
            Console.Error.WriteLine($"{format} 往返不一致");
            return 1;
        }

        return 0;
    }

    private static byte[] BuildCorpus(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = ((y * width) + x) * 4;
                rgba[offset] = (byte)(x * 4);
                rgba[offset + 1] = (byte)(y * 4);
                rgba[offset + 2] = (byte)((x + y) * 2);
                rgba[offset + 3] = 255;
            }
        }

        return rgba;
    }
}
