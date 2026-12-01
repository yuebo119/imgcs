// 单格式解码循环：供 dotnet-trace CPU 采样定位热点（阶段 2 测量骨架）。
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class ProfileRunner
{
    public static int Run(string[] args)
    {
        var format = args.Length > 1 ? args[1].ToLowerInvariant() : "jpeg";
        var seconds = args.Length > 2 && double.TryParse(args[2], out var parsed) ? parsed : 30;
        var width = args.Length > 5 && int.TryParse(args[5], out var parsedWidth) ? parsedWidth : 1920;
        var height = args.Length > 6 && int.TryParse(args[6], out var parsedHeight) ? parsedHeight : 1080;
        var profileName = args.Length > 3 ? args[3] : "PhotoLike";
        var corpus = Enum.TryParse<TestCorpusProfile>(profileName, ignoreCase: true, out var parsedProfile)
            ? parsedProfile
            : TestCorpusProfile.PhotoLike;

        var rgba = TestCorpus.Build(corpus, width, height, 0xBEEF);
        byte[] encoded;
        if (File.Exists(format))
        {
            encoded = File.ReadAllBytes(format);
        }
        else if (format == "jpeg")
        {
            encoded = ImageSharpJpeg(rgba, width, height);
        }
        else
        {
            var built = FuzzSeeds.Build(format, rgba, width, height);
            if (built is null)
            {
                Console.Error.WriteLine($"不支持的格式：{format}");
                return 2;
            }

            encoded = built;
        }

        var dumpPath = Environment.GetEnvironmentVariable("PROFILE_DUMP");
        if (!string.IsNullOrEmpty(dumpPath)) File.WriteAllBytes(dumpPath, encoded);

        var encodeMode = args.Length > 4 && string.Equals(args[4], "enc", StringComparison.OrdinalIgnoreCase);
        var encodeFormat = format switch
        {
            "jpeg" => ImgCs.ImageFormat.Jpeg,
            "png" => ImgCs.ImageFormat.Png,
            "tiff" => ImgCs.ImageFormat.Tiff,
            "webp" => ImgCs.ImageFormat.Webp,
            "qoi" => ImgCs.ImageFormat.Qoi,
            "gif" => ImgCs.ImageFormat.Gif,
            "bmp" => ImgCs.ImageFormat.Bmp,
            "tga" => ImgCs.ImageFormat.Tga,
            "pbm" => ImgCs.ImageFormat.Pbm,
            _ => ImgCs.ImageFormat.Jpeg,
        };
        var destination = new byte[width * height * 4];
        var bound = encodeMode ? ImgCs.ImageCodec.GetMaxEncodedSize(width, height, encodeFormat, null) : 0;
        var encodedBuffer = encodeMode ? new byte[Math.Max(bound, 1024)] : [];
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        var withBarrier = Environment.GetEnvironmentVariable("GC_BARRIER") == "1";
        long iterations = 0;
        var timedMs = 0.0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (DateTime.UtcNow < deadline)
        {
            if (withBarrier) GcBarrier.Run();
            var single = System.Diagnostics.Stopwatch.StartNew();
            if (encodeMode)
            {
                if (!ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, encodeFormat, null, encodedBuffer, out _, out var encodeError))
                {
                    Console.Error.WriteLine($"encode failed: {encodeError}");
                    return 1;
                }
            }
            else if (!ImgCs.ImageCodec.TryDecodeInto(encoded, destination, width * 4, out _, out var error, DecodeOptions.Default))
            {
                Console.Error.WriteLine($"decode failed: {error}");
                return 1;
            }

            single.Stop();
            timedMs += single.Elapsed.TotalMilliseconds;
            iterations++;
        }

        watch.Stop();
        Console.WriteLine($"profile {format}{ (encodeMode ? "-enc" : string.Empty) } {width}x{height} corpus={corpus} bytes={encoded.Length} ihdr={(format == "png" && encoded.Length > 26 ? $"bd{encoded[24]}/ct{encoded[25]}" : "-")} barrier={withBarrier} iterations={iterations} elapsed={watch.Elapsed.TotalSeconds:F1}s perIterMs={watch.Elapsed.TotalMilliseconds / iterations:F3} timedMs={timedMs / iterations:F3}");
        return 0;
    }

    private static byte[] ImageSharpJpeg(byte[] rgba, int width, int height)
    {
        using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 85 });
        return stream.ToArray();
    }
}
