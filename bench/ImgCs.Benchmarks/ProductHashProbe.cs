// 产物哈希基线探针（M-06）：九格式使用同一 PhotoLike 语料编码，输出长度与 SHA-256。
// 用于架构重构前后确认默认编码产物未变；不读取任何外部实现内部结构。
using System.Security.Cryptography;
using System.Text.Json;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class ProductHashProbe
{
    public static int Run()
    {
        const int width = 320;
        const int height = 240;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        var results = new List<ProductHashResult>();
        foreach (var format in Enum.GetValues<ImgCs.ImageFormat>())
        {
            if (format == ImgCs.ImageFormat.Unknown) continue;
            var maxSize = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, format);
            var buffer = new byte[maxSize];
            if (!TryEncode(rgba, width, height, format, buffer, out var written, out var error))
            {
                results.Add(new ProductHashResult(format.ToString(), 0, "ERROR", error.ToString()));
                continue;
            }

            var hash = Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, written)));
            results.Add(new ProductHashResult(format.ToString(), written, hash, "None"));
        }

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            probe = "product-hash",
            width,
            height,
            profile = TestCorpusProfile.PhotoLike.ToString(),
            seed = "0xBEEF",
            results,
        }, new JsonSerializerOptions { WriteIndented = true }));
        return results.All(result => result.Error == "None") ? 0 : 1;
    }

    private static bool TryEncode(byte[] rgba, int width, int height, ImgCs.ImageFormat format, byte[] destination,
        out int written, out ImgCs.EncodeError error)
    {
        return format switch
        {
            ImgCs.ImageFormat.Jpeg => ImgCs.ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, ImgCs.JpegEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Png => ImgCs.ImageCodec.TryEncodePng(rgba, width, height, width * 4, ImgCs.PngEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Gif => ImgCs.ImageCodec.TryEncodeGif(rgba, width, height, width * 4, ImgCs.GifEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Bmp => ImgCs.ImageCodec.TryEncodeBmp(rgba, width, height, width * 4, ImgCs.BmpEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Tiff => ImgCs.ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, ImgCs.TiffEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Webp => ImgCs.ImageCodec.TryEncodeWebp(rgba, width, height, width * 4, destination, out written, out error),
            ImgCs.ImageFormat.Qoi => ImgCs.ImageCodec.TryEncodeQoi(rgba, width, height, width * 4, destination, out written, out error),
            ImgCs.ImageFormat.Tga => ImgCs.ImageCodec.TryEncodeTga(rgba, width, height, width * 4, ImgCs.TgaEncodeOptions.Default, destination, out written, out error),
            ImgCs.ImageFormat.Pbm => ImgCs.ImageCodec.TryEncodePbm(rgba, width, height, width * 4, ImgCs.PbmEncodeOptions.Default, destination, out written, out error),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
    }

    private sealed record ProductHashResult(string Format, int BytesWritten, string Sha256, string Error);
}
