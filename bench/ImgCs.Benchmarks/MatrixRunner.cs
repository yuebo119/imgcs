// 全格式基准矩阵：同语料、同轮采集、五类语料取最差（ADR-004 与 perf-thresholds.md 口径）。
using System.Diagnostics;
using System.Text;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class MatrixRunner
{
    private static readonly TestCorpusProfile[] Profiles =
    [
        TestCorpusProfile.WhiteNoise,
        TestCorpusProfile.Gradient,
        TestCorpusProfile.UiLowEntropy,
        TestCorpusProfile.PhotoLike,
        TestCorpusProfile.TextLike,
    ];

    private sealed record DecodeKey(string Name, Func<byte[], int, int, (byte[] Encoded, string Reference)?> Encode);

    private sealed record EncodeKey(string Name, ImgCs.ImageFormat Format, ImgCs.EncodeOptions? Options, Func<byte[], int, int, byte[]?> Reference);

    public static int Run(int width, int height, string? filter = null)
    {
        // MATRIX_IMPLS=3：加测 Sdcb 第三侧（同批三实现；不支持格式的键该侧记空）
        var threeImpl = Environment.GetEnvironmentVariable("MATRIX_IMPLS") == "3";
        var prefix = threeImpl ? "matrix3" : "matrix";
        Console.WriteLine($"matrix width={width} height={height} profiles={Profiles.Length} iterations=11 warmup=3 impls={(threeImpl ? "ours+ImageSharp+Sdcb" : "ours+ImageSharp")}");
        var rows = new List<string>();
        var json = new StringBuilder("{\n  \"width\": ").Append(width).Append(",\n  \"height\": ").Append(height).Append(",\n  \"keys\": [\n");

        var decodeKeys = new List<(string Name, Func<byte[], int, int, (byte[] Encoded, string Reference)?> Encode)>
        {
            ("JPEG-baseline", (rgba, w, h) => (ImageSharpJpeg(rgba, w, h, quality: 85), "ImageSharp")),
            ("JPEG-progressive", (rgba, w, h) => SdcbProgressiveJpeg(rgba, w, h)),
            ("JPEG-baseline-444", (rgba, w, h) => (ImageSharpJpeg(rgba, w, h, quality: 85, SixLabors.ImageSharp.Formats.Jpeg.JpegEncodingColor.YCbCrRatio444), "ImageSharp")),
            ("PNG-noninterlaced", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Png(false)), "ImageSharp")),
            ("PNG-adam7", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Png(true)), "ImageSharp")),
            ("GIF", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Gif()), "ImageSharp")),
            ("BMP", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Bmp()), "ImageSharp")),
            ("TIFF-strips", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Tiff(SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression.None)), "ImageSharp")),
            ("TIFF-deflate", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Tiff(SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression.Deflate)), "ImageSharp")),
            ("TIFF-lzw", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Tiff(SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression.Lzw)), "ImageSharp")),
            ("TIFF-packbits", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Tiff(SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression.PackBits)), "ImageSharp")),
            ("WebP-lossless", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Webp(lossless: true)), "ImageSharp")),
            ("WebP-lossy", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Webp(lossless: false)), "ImageSharp")),
            ("QOI", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Qoi()), "ImageSharp")),
            ("TGA", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Tga(rle: false)), "ImageSharp")),
            ("TGA-rle", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Tga(rle: true)), "ImageSharp")),
            ("PBM", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.Pbm()), "ImageSharp")),
            ("PBM-ascii", (rgba, w, h) => (ImageSharp(rgba, w, h, ReferenceEncoders.PbmPlain()), "ImageSharp")),
        };

        var encodeKeys = new List<(string Name, ImgCs.ImageFormat Format, ImgCs.EncodeOptions? Options, Func<SixLabors.ImageSharp.Formats.IImageEncoder> Reference, Func<(Sdcb.SimdCodecs.Abstractions.ImageFormat Format, Sdcb.SimdCodecs.Abstractions.EncodeOptions? Options)>? Sdcb)>
        {
            ("JPEG-baseline", ImgCs.ImageFormat.Jpeg, new ImgCs.JpegEncodeOptions { Quality = 85 },
                () => new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 85 },
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Jpeg, new Sdcb.SimdCodecs.Jpeg.JpegEncodeOptions { Quality = 85, Subsampling = Sdcb.SimdCodecs.Jpeg.JpegSubsampling.Chroma420 })),
            ("JPEG-baseline-444", ImgCs.ImageFormat.Jpeg, new ImgCs.JpegEncodeOptions { Quality = 85, Sampling = ImgCs.JpegSampling.Ycbcr444 },
                () => new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 85, ColorType = SixLabors.ImageSharp.Formats.Jpeg.JpegEncodingColor.YCbCrRatio444 },
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Jpeg, new Sdcb.SimdCodecs.Jpeg.JpegEncodeOptions { Quality = 85, Subsampling = Sdcb.SimdCodecs.Jpeg.JpegSubsampling.Chroma444 })),
            ("PNG", ImgCs.ImageFormat.Png, null, () => ReferenceEncoders.Png(false),
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Png, null)),
            ("GIF", ImgCs.ImageFormat.Gif, null, ReferenceEncoders.Gif,
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Gif, null)),
            ("BMP", ImgCs.ImageFormat.Bmp, null, ReferenceEncoders.Bmp,
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Bmp, null)),
            ("TIFF-none", ImgCs.ImageFormat.Tiff, new ImgCs.TiffEncodeOptions { UseDeflate = false },
                () => ReferenceEncoders.Tiff(SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression.None),
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Tiff, null)),
            ("TIFF-deflate", ImgCs.ImageFormat.Tiff, new ImgCs.TiffEncodeOptions { UseDeflate = true },
                () => ReferenceEncoders.Tiff(SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression.Deflate),
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Tiff, null)),
            ("WebP-lossless", ImgCs.ImageFormat.Webp, new ImgCs.WebpEncodeOptions(), () => ReferenceEncoders.Webp(lossless: true),
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Webp, new Sdcb.SimdCodecs.Webp.WebpLosslessEncodeOptions())),
            ("QOI", ImgCs.ImageFormat.Qoi, null, ReferenceEncoders.Qoi,
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Qoi, null)),
            ("TGA", ImgCs.ImageFormat.Tga, new ImgCs.TgaEncodeOptions { UseRle = true }, () => ReferenceEncoders.Tga(rle: true), null),
            ("TGA-type2", ImgCs.ImageFormat.Tga, new ImgCs.TgaEncodeOptions { UseRle = false }, () => ReferenceEncoders.Tga(rle: false), null),
            ("PBM", ImgCs.ImageFormat.Pbm, null, ReferenceEncoders.Pbm,
                () => (Sdcb.SimdCodecs.Abstractions.ImageFormat.Pnm, null)),
        };

        var first = true;
        var verbose = Environment.GetEnvironmentVariable("MATRIX_VERBOSE") == "1";
        foreach (var key in decodeKeys)
        {
            if (filter is not null && !key.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            var worst = MeasureDecode(key.Name, key.Encode, width, height, threeImpl);
            if (worst is null)
            {
                rows.Add($"{key.Name} dec | 对照不可用");
                continue;
            }

            var sdcbPart = worst.Value.SdcbMs is { } sdcbMs ? $" | sdcb {sdcbMs:F2} ms" : threeImpl ? " | sdcb 不支持" : "";
            var line = $"{key.Name}@{width}x{height} dec | ours {worst.Value.OurMs:F2} ms | ref {worst.Value.RefMs:F2} ms | ratio {worst.Value.Ratio:F3}{sdcbPart}";
            rows.Add(line);
            Console.WriteLine(line);
            json.Append(first ? "" : ",\n");
            first = false;
            json.Append($"    {{ \"key\": \"{key.Name}@{width}x{height}\", \"op\": \"dec\", \"oursMs\": {worst.Value.OurMs:F4}, \"refMs\": {worst.Value.RefMs:F4}, \"ratio\": {worst.Value.Ratio:F4}, \"reference\": \"{worst.Value.Reference}\"{(worst.Value.SdcbMs is { } sm ? $", \"sdcbMs\": {sm:F4}" : "")} }}");
        }

        foreach (var key in encodeKeys)
        {
            if (filter is not null && !key.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            var worst = MeasureEncode(key.Name, key.Format, key.Options, key.Reference, width, height, threeImpl ? key.Sdcb : null);
            if (worst is null)
            {
                rows.Add($"{key.Name} enc | 对照不可用");
                continue;
            }

            var sdcbPart = worst.Value.SdcbMs is { } sdcbMs2 ? $" | sdcb {sdcbMs2:F2} ms" : threeImpl ? " | sdcb 不支持" : "";
            var line = $"{key.Name}@{width}x{height} enc | ours {worst.Value.OurMs:F2} ms | ref {worst.Value.RefMs:F2} ms | ratio {worst.Value.Ratio:F3} | oursBytes {worst.Value.OurBytes} refBytes {worst.Value.RefBytes}{sdcbPart}";
            rows.Add(line);
            Console.WriteLine(line);
            json.Append(first ? "" : ",\n");
            first = false;
            json.Append($"    {{ \"key\": \"{key.Name}@{width}x{height}\", \"op\": \"enc\", \"oursMs\": {worst.Value.OurMs:F4}, \"refMs\": {worst.Value.RefMs:F4}, \"ratio\": {worst.Value.Ratio:F4}, \"oursBytes\": {worst.Value.OurBytes}, \"refBytes\": {worst.Value.RefBytes}, \"reference\": \"{worst.Value.Reference}\"{(worst.Value.SdcbMs is { } sm2 ? $", \"sdcbMs\": {sm2:F4}" : "")} }}");
        }

        json.Append("\n  ]\n}\n");
        Directory.CreateDirectory(Path.Combine("bench", "results"));
        var path = Path.Combine("bench", "results", $"{prefix}-{width}x{height}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        File.WriteAllText(path, json.ToString());
        Console.WriteLine($"written {path} rows={rows.Count}");
        return 0;
    }

    private static (double OurMs, double RefMs, double Ratio, string Reference, double? SdcbMs)? MeasureDecode(string name, Func<byte[], int, int, (byte[] Encoded, string Reference)?> encode, int width, int height, bool threeImpl)
    {
        double worstRatio = 0;
        double worstOurs = 0;
        double worstRef = 0;
        double? worstSdcb = null;
        var sdcbBroken = false; // 首个语料解码抛异常即视为该格式整键不支持，后续语料不再尝试
        var referenceName = "ImageSharp";
        foreach (var profile in Profiles)
        {
            var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
            var encoded = encode(rgba, width, height);
            if (encoded is null) return null;
            var dumpDir = Environment.GetEnvironmentVariable("MATRIX_DUMP");
            if (!string.IsNullOrEmpty(dumpDir))
            {
                Directory.CreateDirectory(dumpDir);
                File.WriteAllBytes(Path.Combine(dumpDir, $"{name}-{profile}.bin"), encoded.Value.Encoded);
            }
            referenceName = encoded.Value.Reference;
            var ourCase = new OurDecodeCase(name, encoded.Value.Encoded, width, height);
            var refCase = new ReferenceDecodeCase(name, encoded.Value.Encoded);
            // 稳态两遍：首遍让目标缓冲与池完成页映射（gen2 压实会让大数组换页），第二遍取值。
            // 否则同一份流在不同语料上会出现 1.96 与 6.8 ms 的伪影差异（流字节完全相同）。
            ourCase.Run();
            CaseRunner.Measure(ourCase);
            CaseRunner.Measure(refCase);
            double? sdcbMedian = null;
            if (threeImpl && !sdcbBroken)
            {
                try
                {
                    var sdcbCase = new SdcbDecodeCase(name, encoded.Value.Encoded);
                    sdcbCase.Run();
                    var (sm, _) = CaseRunner.Measure(sdcbCase);
                    sdcbMedian = sm;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  [{name}] Sdcb 解码不可用（整键跳过该侧）：{ex.GetType().Name}: {ex.Message.Split('\n')[0]}");
                    sdcbBroken = true;
                    sdcbMedian = null;
                }
            }
            var (ourMedian, _) = CaseRunner.Measure(ourCase);
            var (refMedian, _) = CaseRunner.Measure(refCase);
            var ratio = ourMedian / refMedian;
            if (Environment.GetEnvironmentVariable("MATRIX_VERBOSE") == "1")
            {
                Console.WriteLine($"  [{name} {profile}] ours={ourMedian:F2} ref={refMedian:F2} ratio={ratio:F2} bytes={encoded.Value.Encoded.Length}");
            }
            if (ratio > worstRatio)
            {
                worstRatio = ratio;
                worstOurs = ourMedian;
                worstRef = refMedian;
                worstSdcb = sdcbMedian;
            }
        }

        return (worstOurs, worstRef, worstRatio, referenceName, sdcbBroken ? null : worstSdcb);
    }

    private static (double OurMs, double RefMs, double Ratio, int OurBytes, int RefBytes, string Reference, double? SdcbMs)? MeasureEncode(
        string name, ImgCs.ImageFormat format, ImgCs.EncodeOptions? options, Func<SixLabors.ImageSharp.Formats.IImageEncoder> referenceEncoder, int width, int height,
        Func<(Sdcb.SimdCodecs.Abstractions.ImageFormat Format, Sdcb.SimdCodecs.Abstractions.EncodeOptions? Options)>? sdcb)
    {
        double worstRatio = 0;
        double worstOurs = 0;
        double worstRef = 0;
        double worstSizeRatio = 0;
        double? worstSdcb = null;
        var sdcbBroken = false;
        var ourBytes = 0;
        var refBytes = 0;
        foreach (var profile in Profiles)
        {
            var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
            if (format == ImgCs.ImageFormat.Pbm)
            {
                // PBM 无 alpha 通道：不透明化后再测（编码器对透明输入显式拒绝）
                for (var i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
            }

            var ourCase = new OurEncodeCase(name, rgba, width, height, format, options);
            var refCase = new ReferenceEncodeCase(name, rgba, width, height, referenceEncoder());
            double? sdcbMedian = null;
            if (sdcb is not null && !sdcbBroken)
            {
                try
                {
                    var (sdcbFormat, sdcbOptions) = sdcb();
                    var sdcbCase = new SdcbEncodeCase(name, rgba, width, height, sdcbFormat, sdcbOptions);
                    sdcbCase.Run();
                    var (sm, _) = CaseRunner.Measure(sdcbCase);
                    sdcbMedian = sm;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  [{name}] Sdcb 编码不可用（整键跳过该侧）：{ex.GetType().Name}: {ex.Message.Split('\n')[0]}");
                    sdcbBroken = true;
                    sdcbMedian = null;
                }
            }
            var (ourMedian, ourProduct) = CaseRunner.Measure(ourCase);
            var (refMedian, refProduct) = CaseRunner.Measure(refCase);
            var ratio = ourMedian / refMedian;
            if (Environment.GetEnvironmentVariable("MATRIX_VERBOSE") == "1")
            {
                Console.WriteLine($"  [{name} {profile}] ours={ourMedian:F2} ref={refMedian:F2} ratio={ratio:F2} oursBytes={ourProduct.Length} refBytes={refProduct.Length}");
            }

            if (ratio > worstRatio)
            {
                worstRatio = ratio;
                worstOurs = ourMedian;
                worstRef = refMedian;
                worstSdcb = sdcbMedian;
            }

            // 体积是确定性量，按「体积比最差语料」独立记录：绑定耗时最差语料会因耗时抖动
            // 跨批漂移（BMP 两批 8,294,454/6,220,854 的漂移即此因），且体积判定需同语料字节对
            var sizeRatio = refProduct.Length > 0 ? ourProduct.Length / (double)refProduct.Length : 0;
            if (sizeRatio > worstSizeRatio)
            {
                worstSizeRatio = sizeRatio;
                ourBytes = ourProduct.Length;
                refBytes = refProduct.Length;
            }
        }

        return (worstOurs, worstRef, worstRatio, ourBytes, refBytes, "ImageSharp", sdcbBroken ? null : worstSdcb);
    }

    private static (byte[] Encoded, string Reference) SdcbProgressiveJpeg(byte[] rgba, int width, int height)
    {
        using var png = new MemoryStream();
        using (var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height))
        {
            image.Save(png, ReferenceEncoders.Png(false));
        }

        using var decoded = Sdcb.SimdCodecs.ImageCodecs.Decode(png.ToArray(), Sdcb.SimdCodecs.Abstractions.PixelFormat.Rgba32);
        using var output = new MemoryStream();
        var options = new Sdcb.SimdCodecs.Jpeg.JpegEncodeOptions { Quality = 85, Progressive = true };
        Sdcb.SimdCodecs.ImageCodecs.Encode(decoded.Pixels, decoded.Width, decoded.Height, decoded.Format,
            Sdcb.SimdCodecs.Abstractions.ImageFormat.Jpeg, output, decoded.Stride, options, metadata: null);
        return (output.ToArray(), "Sdcb");
    }

    private static byte[] ImageSharp(byte[] rgba, int width, int height, SixLabors.ImageSharp.Formats.IImageEncoder encoder)
    {
        using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }

    private static byte[] ImageSharpJpeg(byte[] rgba, int width, int height, int quality,
        SixLabors.ImageSharp.Formats.Jpeg.JpegEncodingColor color = SixLabors.ImageSharp.Formats.Jpeg.JpegEncodingColor.YCbCrRatio420)
    {
        using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = quality, ColorType = color });
        return stream.ToArray();
    }
}
