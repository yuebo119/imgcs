// 内存双侧对比（2026-11-30 用户「把比 imgcs 强的项都优化，包括内存占用」）：
// imgcs 与参照侧（bench 树黑盒公开 API）各格式 dec/enc 的单次分配字节对比。
// 口径与 MemoryProbe 一致：GC.GetAllocatedBytesForCurrentThread 差值 ÷ 迭代数，
// 两侧的输出缓冲都在循环外分配/复用，只统计编解码器内部自身分配。
// dec 输入流统一由 imgcs 编码产出（保证两侧同字节输入）。
//
// 用法：--kernel mem-compare [宽] [高]，缺省 1024x768
using ImgCs.TestKit;
using SixLabors.ImageSharp.PixelFormats;

namespace ImgCs.Benchmarks;

internal static class MemCompareProbe
{
    public static int Run(string[] args)
    {
        var width = args.Length > 0 && int.TryParse(args[0], out var w) ? w : 1024;
        var height = args.Length > 1 && int.TryParse(args[1], out var h) ? h : 768;
        const int warmup = 3;
        const int iterations = 10;
        var stride = width * 4;

        Console.WriteLine($"内存双侧对比 {width}x{height}（{warmup} 预热 + {iterations} 计数），单位：分配字节/次（输出缓冲循环外复用）");
        Console.WriteLine();
        Console.WriteLine($"{"格式",-12}{"imgcs dec",12}{"参照 dec",12}{"dec优劣",10}{"imgcs enc",12}{"参照 enc",12}{"enc优劣",10}");

        foreach (var (name, format, jpegOptions, tiffOptions) in Keys())
        {
            var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
            var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, format);
            var encoded = new byte[Math.Max(bound, 1024)];
            if (!TryEncode(rgba, width, height, stride, format, jpegOptions, tiffOptions, encoded, out var written, out var encErr))
            {
                Console.WriteLine($"{name,-12}imgcs 编码失败 {encErr}");
                continue;
            }

            var stream = encoded.AsSpan(0, written).ToArray();
            var destination = new byte[width * height * 4];

            // dec：imgcs
            var ourDec = Measure(() =>
            {
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _, DecodeOptions.Default);
            });

            // dec：参照（Image.Load + CopyPixelDataTo，与 MatrixRunner 的 ReferenceDecodeCase 同形态；
            // 参照解不了本库产出的流时记 -1，例如 ImageSharp 的 WebP 无损 Huffman 上限）
            double refDec;
            try
            {
                refDec = Measure(() =>
                {
                    using var image = SixLabors.ImageSharp.Image.Load<Rgba32>(new System.IO.MemoryStream(stream));
                    image.CopyPixelDataTo(destination);
                });
            }
            catch (Exception)
            {
                refDec = -1;
            }

            // enc：imgcs（目标缓冲复用）
            var ourEnc = Measure(() =>
            {
                TryEncode(rgba, width, height, stride, format, jpegOptions, tiffOptions, encoded, out _, out _);
            });

            // enc：参照
            var refEncoder = RefEncoder(format, jpegOptions, tiffOptions);
            if (refEncoder is null)
            {
                Console.WriteLine($"{name,-12}{ourDec,12:F0}{(refDec < 0 ? "解不了" : refDec.ToString("F0")),12}{Verdict(ourDec, refDec),10}{ourEnc,12:F0}{"无参照",12}{"—",10}");
                continue;
            }

            var refEnc = Measure(() =>
            {
                using var image = SixLabors.ImageSharp.Image.LoadPixelData<Rgba32>(rgba, width, height);
                using var ms = new System.IO.MemoryStream();
                image.Save(ms, refEncoder);
            });

            Console.WriteLine($"{name,-12}{ourDec,12:F0}{(refDec < 0 ? "解不了" : refDec.ToString("F0")),12}{Verdict(ourDec, refDec),10}{ourEnc,12:F0}{refEnc,12:F0}{Verdict(ourEnc, refEnc),10}");
        }

        return 0;
    }

    private static bool TryEncode(byte[] rgba, int width, int height, int stride, ImgCs.ImageFormat format,
        ImgCs.JpegEncodeOptions jpegOptions, ImgCs.TiffEncodeOptions tiffOptions, byte[] destination,
        out int written, out ImgCs.EncodeError error)
    {
        return format switch
        {
            ImgCs.ImageFormat.Jpeg => ImgCs.ImageCodec.TryEncodeJpeg(rgba, width, height, stride, jpegOptions, destination, out written, out error),
            ImgCs.ImageFormat.Png => ImgCs.ImageCodec.TryEncodePng(rgba, width, height, stride, ImgCs.PngEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Gif => ImgCs.ImageCodec.TryEncodeGif(rgba, width, height, stride, ImgCs.GifEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Bmp => ImgCs.ImageCodec.TryEncodeBmp(rgba, width, height, stride, ImgCs.BmpEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Tiff => ImgCs.ImageCodec.TryEncodeTiff(rgba, width, height, stride, tiffOptions, destination, out written, out error),
            ImgCs.ImageFormat.Webp => ImgCs.ImageCodec.TryEncodeWebp(rgba, width, height, stride, destination, out written, out error),
            ImgCs.ImageFormat.Qoi => ImgCs.ImageCodec.TryEncodeQoi(rgba, width, height, stride, destination, out written, out error),
            ImgCs.ImageFormat.Tga => ImgCs.ImageCodec.TryEncodeTga(rgba, width, height, stride, ImgCs.TgaEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Pbm => ImgCs.ImageCodec.TryEncodePbm(rgba, width, height, stride, ImgCs.PbmEncodeOptions.Default, destination, out written, out error),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
    }

    /// <summary>参照编码器（与 MatrixRunner 的 EncodeKey 同配置）。</summary>
    private static SixLabors.ImageSharp.Formats.IImageEncoder? RefEncoder(ImgCs.ImageFormat format,
        ImgCs.JpegEncodeOptions jpegOptions, ImgCs.TiffEncodeOptions tiffOptions)
    {
        switch (format)
        {
            case ImgCs.ImageFormat.Jpeg:
                var sampling = jpegOptions.Sampling;
                var colorType = sampling == ImgCs.JpegSampling.Ycbcr444
                    ? SixLabors.ImageSharp.Formats.Jpeg.JpegEncodingColor.YCbCrRatio444
                    : SixLabors.ImageSharp.Formats.Jpeg.JpegEncodingColor.YCbCrRatio420;
                return new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 85, ColorType = colorType };
            case ImgCs.ImageFormat.Png:
                return new SixLabors.ImageSharp.Formats.Png.PngEncoder();
            case ImgCs.ImageFormat.Gif:
                return new SixLabors.ImageSharp.Formats.Gif.GifEncoder();
            case ImgCs.ImageFormat.Bmp:
                return new SixLabors.ImageSharp.Formats.Bmp.BmpEncoder();
            case ImgCs.ImageFormat.Tiff:
                var useDeflate = tiffOptions.Compression == ImgCs.TiffCompression.Deflate;
                return new SixLabors.ImageSharp.Formats.Tiff.TiffEncoder
                {
                    Compression = useDeflate
                        ? SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression.Deflate
                        : SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression.None,
                };
            case ImgCs.ImageFormat.Webp:
                return new SixLabors.ImageSharp.Formats.Webp.WebpEncoder();
            case ImgCs.ImageFormat.Qoi:
                return null; // 参照不支持
            case ImgCs.ImageFormat.Tga:
                return new SixLabors.ImageSharp.Formats.Tga.TgaEncoder();
            case ImgCs.ImageFormat.Pbm:
                return null; // 参照侧配置不同，跳过
            default:
                return null;
        }
    }

    private static string Verdict(double ours, double reference)
    {
        if (ours <= reference * 1.05) return "优/平";
        return $"差 ×{ours / reference:F2}";
    }

    private static double Measure(Action action)
    {
        for (var i = 0; i < 3; i++) action();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10; i++) action();
        return (GC.GetAllocatedBytesForCurrentThread() - before) / 10.0;
    }

    private static (string Name, ImgCs.ImageFormat Format, ImgCs.JpegEncodeOptions Jpeg, ImgCs.TiffEncodeOptions Tiff)[] Keys()
    {
        return
        [
            ("JPEG-baseline", ImgCs.ImageFormat.Jpeg, new ImgCs.JpegEncodeOptions { Quality = 85 }, default),
            ("JPEG-444", ImgCs.ImageFormat.Jpeg, new ImgCs.JpegEncodeOptions { Quality = 85, Sampling = ImgCs.JpegSampling.Ycbcr444 }, default),
            ("PNG", ImgCs.ImageFormat.Png, default, default),
            ("GIF", ImgCs.ImageFormat.Gif, default, default),
            ("BMP", ImgCs.ImageFormat.Bmp, default, default),
            ("TIFF-none", ImgCs.ImageFormat.Tiff, default, new ImgCs.TiffEncodeOptions { Compression = ImgCs.TiffCompression.None }),
            ("TIFF-deflate", ImgCs.ImageFormat.Tiff, default, new ImgCs.TiffEncodeOptions { Compression = ImgCs.TiffCompression.Deflate }),
            ("WebP", ImgCs.ImageFormat.Webp, default, default),
            ("QOI", ImgCs.ImageFormat.Qoi, default, default),
            ("TGA", ImgCs.ImageFormat.Tga, default, default),
            ("PBM", ImgCs.ImageFormat.Pbm, default, default),
        ];
    }
}
