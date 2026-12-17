// AOT 发布产物探针（T-M0-16）：被 AOT 链接的程序集必须能在无 JIT 环境跑通本程序。
// 覆盖 9 格式的编解码往返：无损格式要求逐字节一致，有损与量化格式只要求解码成功且尺寸正确。
// `--timing` 模式输出各格式在 1920×1080 下的中位耗时，用于对照 AOT 与 JIT 的差距（requirements 5.5）。
using System.Diagnostics;
using ImgCs;
using ImgCs.Imaging;
using ImgCs.TestKit;

namespace ImgCs.AotProbe;

public static class Program
{
    private static readonly ImageFormat[] Formats =
    [
        ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Gif, ImageFormat.Bmp, ImageFormat.Tiff,
        ImageFormat.Tga, ImageFormat.Qoi, ImageFormat.Pbm, ImageFormat.Webp,
    ];

    public static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--timing", StringComparison.Ordinal))
        {
            return RunTiming(args.Length > 1 ? int.Parse(args[1]) : 1920);
        }

        if (args.Length > 0 && string.Equals(args[0], "--timing-keys", StringComparison.Ordinal))
        {
            // T-A01：逐键 AOT 计时（9 格式 × dec/enc × 5 语料），同程序两轮交替。
            return RunTimingKeys(args.Length > 1 ? int.Parse(args[1]) : 1920);
        }

        if (args.Length > 0 && string.Equals(args[0], "--matrix", StringComparison.Ordinal))
        {
            return RunMatrix(args.Length > 1 ? int.Parse(args[1]) : 1920);
        }

        if (args.Length > 0 && string.Equals(args[0], "--probe-bounds", StringComparison.Ordinal))
        {
            return RunBoundsProbe();
        }

        var failures = RunCases();
        Console.WriteLine(failures == 0 ? "aot-probe: 全部用例通过" : $"aot-probe: 失败 {failures} 项");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>无 BenchmarkDotNet 依赖的最小矩阵：5 语料 × 本库可自产流的 13 个键 × 编解码，
    /// 每项预热 1 + 采样 3 取中位。输入流由本库编码器自产（6 个 dec-only 键因本库无对应编码器而未覆盖）。</summary>
    private static int RunMatrix(int width)
    {
        var height = width * 9 / 16;
        var profiles = new[]
        {
            TestCorpusProfile.WhiteNoise, TestCorpusProfile.Gradient, TestCorpusProfile.UiLowEntropy,
            TestCorpusProfile.PhotoLike, TestCorpusProfile.TextLike,
        };
        var keys = new (string Name, ImageFormat Format, JpegEncodeOptions Jpeg, TiffEncodeOptions Tiff, TgaEncodeOptions Tga, PbmEncodeOptions Pbm)[]
        {
            ("JPEG-baseline", ImageFormat.Jpeg, new JpegEncodeOptions { Quality = 85 }, default, default, default),
            ("JPEG-baseline-444", ImageFormat.Jpeg, new JpegEncodeOptions { Quality = 85, Sampling = JpegSampling.Ycbcr444 }, default, default, default),
            ("PNG", ImageFormat.Png, default, default, default, default),
            ("GIF", ImageFormat.Gif, default, default, default, default),
            ("BMP", ImageFormat.Bmp, default, default, default, default),
            ("TIFF-none", ImageFormat.Tiff, default, new TiffEncodeOptions { Compression = TiffCompression.None }, default, default),
            ("TIFF-deflate", ImageFormat.Tiff, default, new TiffEncodeOptions { Compression = TiffCompression.Deflate }, default, default),
            ("WebP-lossless", ImageFormat.Webp, default, default, default, default),
            ("QOI", ImageFormat.Qoi, default, default, default, default),
            ("TGA-rle", ImageFormat.Tga, default, default, new TgaEncodeOptions { UseRle = true }, default),
            ("TGA-type2", ImageFormat.Tga, default, default, new TgaEncodeOptions { UseRle = false }, default),
            ("PBM", ImageFormat.Pbm, default, default, default, default),
            ("PBM-ascii", ImageFormat.Pbm, default, default, default, new PbmEncodeOptions { Ascii = true }),
        };

        Console.WriteLine($"matrix-aot {width}x{height} keys={keys.Length} profiles={profiles.Length}");
        foreach (var profile in profiles)
        {
            var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
            foreach (var (name, format, jpegOptions, tiffOptions, tgaOptions, pbmOptions) in keys)
            {
                // PBM 无 alpha 通道，编码器对透明输入显式拒绝：语料先不透明化（与 MatrixRunner 口径一致）
                var source = rgba;
                if (format == ImageFormat.Pbm)
                {
                    var opaque = (byte[])rgba.Clone();
                    for (var i = 3; i < opaque.Length; i += 4) opaque[i] = 255;
                    source = opaque;
                }

                var bound = ImageCodec.GetMaxEncodedSize(width, height, format);
                var encoded = new byte[bound];
                var written = 0;
                if (!TryEncode(source, width, height, format, jpegOptions, tiffOptions, tgaOptions, pbmOptions, encoded, out written, out var encodeError))
                {
                    Console.Error.WriteLine($"{profile} {name} 编码失败：{encodeError}");
                    continue;
                }

                TryEncode(source, width, height, format, jpegOptions, tiffOptions, tgaOptions, pbmOptions, encoded, out written, out _);
                var encSamples = new double[3];
                for (var i = 0; i < 3; i++)
                {
                    var watch = Stopwatch.StartNew();
                    TryEncode(source, width, height, format, jpegOptions, tiffOptions, tgaOptions, pbmOptions, encoded, out written, out _);
                    watch.Stop();
                    encSamples[i] = watch.Elapsed.TotalMilliseconds;
                }

                var decoded = new byte[width * height * 4];
                ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, width * 4, out _, out _, DecodeOptions.Default);
                var decSamples = new double[3];
                for (var i = 0; i < 3; i++)
                {
                    var watch = Stopwatch.StartNew();
                    ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, width * 4, out _, out _, DecodeOptions.Default);
                    watch.Stop();
                    decSamples[i] = watch.Elapsed.TotalMilliseconds;
                }

                Array.Sort(encSamples);
                Array.Sort(decSamples);
                Console.WriteLine($"{profile} {name} enc={encSamples[1]:F2} dec={decSamples[1]:F2} bytes={written}");
            }
        }

        return 0;
    }

    /// <summary>边界检查敏感性探针：同一数组遍历的三种写法（数组索引 / Span / Unsafe）。
    /// 用于验证「AOT 下边界检查消除弱于 JIT」这一解释是否成立。</summary>
    private static int RunBoundsProbe()
    {
        const int length = 1 << 24; // 16M 个 int = 64 MB
        var data = new int[length];
        var random = new Random(53);
        for (var i = 0; i < length; i++) data[i] = random.Next(1, 1000);

        var sink = 0L;
        var indexed = CaseTiming(() =>
        {
            var sum = 0L;
            for (var i = 0; i < length; i++) sum += data[i];
            sink = sum;
        });
        var span = CaseTiming(() =>
        {
            var sum = 0L;
            var source = data.AsSpan();
            for (var i = 0; i < source.Length; i++) sum += source[i];
            sink = sum;
        });
        var unsafeWalk = CaseTiming(() =>
        {
            var sum = 0L;
            ref var start = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(data.AsSpan());
            for (var i = 0; i < length; i++) sum += System.Runtime.CompilerServices.Unsafe.Add(ref start, i);
            sink = sum;
        });

        Console.WriteLine($"bounds indexed={indexed:F3} span={span:F3} unsafe={unsafeWalk:F3} ms（64 MB 求和，sum={sink % 1000}）");
        Console.WriteLine($"bounds 相对开销：indexed/unsafe={indexed / unsafeWalk:F2}x span/unsafe={span / unsafeWalk:F2}x");
        return 0;
    }

    private static double CaseTiming(Action action)
    {
        for (var i = 0; i < 3; i++) action();
        var samples = new double[5];
        for (var i = 0; i < 5; i++)
        {
            var watch = Stopwatch.StartNew();
            action();
            watch.Stop();
            samples[i] = watch.Elapsed.TotalMilliseconds;
        }

        Array.Sort(samples);
        return samples[2];
    }

    /// <summary>9 格式端到端计时（预热 2 + 采样 5，取中位；单线程，不插 GC 屏障）。
    /// 与 bench 工程的口径差异：不每迭代 gen2 回收，因此数值比矩阵小，只用于 AOT 与 JIT 的同程序对比。</summary>
    private static int RunTiming(int width)
    {
        var height = width * 9 / 16;
        var rgba = BuildCorpus(width, height);
        Console.WriteLine($"timing {width}x{height} warmup=2 samples=5");

        foreach (var format in Formats)
        {
            var bound = ImageCodec.GetMaxEncodedSize(width, height, format);
            var encoded = new byte[bound];
            var written = 0;
            for (var i = 0; i < 2; i++)
            {
                if (!TryEncode(rgba, width, height, format, encoded, out written, out var warmupError))
                {
                    Console.Error.WriteLine($"{format} 预热编码失败：{warmupError}");
                    return 1;
                }
            }

            var encSamples = new double[5];
            for (var i = 0; i < 5; i++)
            {
                var watch = Stopwatch.StartNew();
                TryEncode(rgba, width, height, format, encoded, out written, out _);
                watch.Stop();
                encSamples[i] = watch.Elapsed.TotalMilliseconds;
            }

            var decoded = new byte[width * height * 4];
            for (var i = 0; i < 2; i++) ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, width * 4, out _, out _, DecodeOptions.Default);

            var decSamples = new double[5];
            for (var i = 0; i < 5; i++)
            {
                var watch = Stopwatch.StartNew();
                ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, width * 4, out _, out _, DecodeOptions.Default);
                watch.Stop();
                decSamples[i] = watch.Elapsed.TotalMilliseconds;
            }

            Array.Sort(encSamples);
            Array.Sort(decSamples);
            Console.WriteLine($"{format}: enc={encSamples[2]:F2} dec={decSamples[2]:F2} ms bytes={written}");
        }

        return 0;
    }

    private static readonly TestCorpusProfile[] TimingProfiles =
    [
        TestCorpusProfile.WhiteNoise, TestCorpusProfile.UiLowEntropy, TestCorpusProfile.PhotoLike,
        TestCorpusProfile.Gradient, TestCorpusProfile.TextLike,
    ];

    /// <summary>T-A01：逐键 AOT 计时（9 格式 × dec/enc × 5 语料）。同程序两轮交替（各 warmup 1 + 5 采样中位），
    /// 每键取两轮较小值抑制调度抖动；输出键名与 bench 判定键同形（格式@尺寸 op），供 AOT 与 JIT 同键对比。</summary>
    private static int RunTimingKeys(int width)
    {
        var height = width * 9 / 16;
        Console.WriteLine($"timing-keys {width}x{height} profiles={TimingProfiles.Length} rounds=2");
        var corpora = new byte[TimingProfiles.Length][];
        for (var i = 0; i < TimingProfiles.Length; i++) corpora[i] = TestCorpus.Build(TimingProfiles[i], width, height, 0xBEEF);

        foreach (var format in Formats)
        {
            // PBM 只接受不透明输入（灰度位图），用 alpha 置 255 的副本编码。
            var encCorpora = corpora;
            if (format == ImageFormat.Pbm)
            {
                encCorpora = new byte[TimingProfiles.Length][];
                for (var p = 0; p < TimingProfiles.Length; p++)
                {
                    var opaque = (byte[])corpora[p].Clone();
                    for (var i = 3; i < opaque.Length; i += 4) opaque[i] = 255;
                    encCorpora[p] = opaque;
                }
            }

            var streams = new (byte[] Encoded, int Written)[TimingProfiles.Length];
            for (var p = 0; p < TimingProfiles.Length; p++)
            {
                var bound = ImageCodec.GetMaxEncodedSize(width, height, format);
                var encoded = new byte[bound];
                if (!TryEncode(encCorpora[p], width, height, format, encoded, out var written, out var error))
                {
                    Console.Error.WriteLine($"{format}/{TimingProfiles[p]} 预编码失败：{error}");
                    return 1;
                }

                streams[p] = (encoded, written);
            }

            var destination = new byte[width * height * 4];
            for (var p = 0; p < TimingProfiles.Length; p++)
            {
                var corpus = encCorpora[p];
                var stream = streams[p];
                var enc = MeasureTwice(() =>
                {
                    TryEncode(corpus, width, height, format, stream.Encoded, out _, out _);
                });
                var dec = MeasureTwice(() =>
                {
                    ImageCodec.TryDecodeInto(stream.Encoded.AsSpan(0, stream.Written), destination, width * 4, out _, out _, DecodeOptions.Default);
                });
                Console.WriteLine($"{format}@{width}x{height} enc {TimingProfiles[p]} {enc:F3} ms");
                Console.WriteLine($"{format}@{width}x{height} dec {TimingProfiles[p]} {dec:F3} ms");
            }
        }

        return 0;
    }

    private static double MeasureTwice(Action action) => Math.Min(MeasureOnce(action), MeasureOnce(action));

    private static double MeasureOnce(Action action)
    {
        action();
        var samples = new double[5];
        for (var i = 0; i < 5; i++)
        {
            var watch = Stopwatch.StartNew();
            action();
            watch.Stop();
            samples[i] = watch.Elapsed.TotalMilliseconds;
        }

        Array.Sort(samples);
        return samples[2];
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

        var info = new ImageInfo(ImageFormat.Png, 16, 16, bitsPerChannel: 8, hasAlpha: true, isInterlaced: false);
        if (info.Rgba8ByteCount != 16 * 16 * 4)
        {
            Console.Error.WriteLine("ImageInfo 计算失败");
            failures++;
        }

        if (ImageCodec.ReadIccProfileInfo([]).IsValid)
        {
            Console.Error.WriteLine("ICC 摘要：空输入应判定无效");
            failures++;
        }

        // IR-02/IR-18：WebP 无损选项入口（effort + 元数据）与编码警告查询。
        var losslessRgba = new byte[4 * 4];
        for (var i = 3; i < losslessRgba.Length; i += 4) losslessRgba[i] = 255;
        var losslessDestination = new byte[ImageCodec.GetMaxEncodedSize(2, 2, ImageFormat.Webp) + 256];
        if (!ImageCodec.TryEncodeWebpLossless(losslessRgba, 2, 2, 8, WebpLosslessEncodeOptions.Default, losslessDestination, out _, out var losslessError))
        {
            Console.Error.WriteLine($"WebP 无损选项编码失败：{losslessError}");
            failures++;
        }
        else if (ImageCodec.LastEncodeWarnings != EncodeWarning.None)
        {
            Console.Error.WriteLine("编码警告：默认选项应为 None");
            failures++;
        }

        // IR-22：精确编码大小测量。
        if (!ImageCodec.TryMeasureEncodedSize(losslessRgba, 2, 2, 8, ImageFormat.Webp, out var measuredSize, out var measureError) || measuredSize <= 0)
        {
            Console.Error.WriteLine($"编码大小测量失败：{measureError}");
            failures++;
        }

        foreach (var format in Formats)
        {
            failures += RoundTrip(format);
        }

        failures += ImagingCase();
        failures += FacadeCoverageCase();
        failures += DecodeLayoutCase();
        failures += TiffExtCase();
        failures += ExrCase();
        failures += ScaledAndMultiPageCase();
        return failures;
    }

    /// <summary>
    /// 门面入口覆盖（G-5）：GetBytesPerPixel、TryReadInfo、TryReadPageInfo、TryReadPageCount、
    /// TryDecodeFloatInto、TryEncodeIco/TryEncodeCur（单帧与多帧）、TryEncodeWebpLossy、
    /// TryEncodeGifFrames/GetMaxEncodedSizeGifFrames。arch-invariants 会核对
    /// PublicAPI 里的每个 ImageCodec 方法都在本文件被调用。
    /// </summary>
    private static int FacadeCoverageCase()
    {
        var failures = 0;
        const int size = 16;
        var rgba = BuildCorpus(size, size);

        if (ImageCodec.GetBytesPerPixel(PixelFormat.Rgba32) != 4 ||
            ImageCodec.GetBytesPerPixel(PixelFormat.Rgb24) != 3 ||
            ImageCodec.GetBytesPerPixel(PixelFormat.Gray16) != 2)
        {
            Console.Error.WriteLine("GetBytesPerPixel 返回值不符");
            failures++;
        }

        var png = new byte[ImageCodec.GetMaxEncodedSize(size, size, ImageFormat.Png)];
        if (!ImageCodec.TryEncodePng(rgba, size, size, size * 4, PngEncodeOptions.Default, png, out var pngWritten, out var pngError))
        {
            Console.Error.WriteLine($"封面用例 PNG 编码失败：{pngError}");
            return failures + 1;
        }

        if (!ImageCodec.TryReadInfo(png.AsSpan(0, pngWritten), out var info, out var infoError, DecodeOptions.Default) || info.Width != size || info.Height != size)
        {
            Console.Error.WriteLine($"TryReadInfo 失败：{infoError}");
            failures++;
        }

        using (var infoStream = new MemoryStream(png, 0, pngWritten, writable: false))
        {
            if (!ImageCodec.TryReadInfoStream(infoStream, out var streamInfo, out var streamInfoError) ||
                streamInfo.Width != size || streamInfo.Height != size)
            {
                Console.Error.WriteLine($"TryReadInfoStream 失败：{streamInfoError}");
                failures++;
            }
        }

        // 多页 TIFF：两页异尺寸，逐页读头与页数。
        var first = RgbSolid(size, size, 200, 40, 10);
        var second = RgbSolid(size / 2, size, 10, 40, 200);
        var multi = MultiPageTiffWriter.Write([(first, size, size), (second, size / 2, size)]);
        if (!ImageCodec.TryReadPageCount(multi, out var pageCount, out var countError) || pageCount != 2)
        {
            Console.Error.WriteLine($"TryReadPageCount 失败：{countError}");
            failures++;
        }

        if (!ImageCodec.TryReadPageInfo(multi, 1, out var pageInfo, out var pageError) || pageInfo.Width != size / 2 || pageInfo.Height != size)
        {
            Console.Error.WriteLine($"TryReadPageInfo 失败：{pageError}");
            failures++;
        }

        // 浮点 Into 形态：EXR 编码后直接写入调用方缓冲。
        var floats = new float[size * size * 4];
        for (var i = 0; i < floats.Length; i++) floats[i] = (i % 13) / 12.0f;
        var exr = new byte[ImageCodec.GetMaxEncodedSizeFloat(size, size, ImageFormat.Exr)];
        if (!ImageCodec.TryEncodeFloat(floats, size, size, size * 4, ExrEncodeOptions.Default, exr, out var exrWritten, out var exrError))
        {
            Console.Error.WriteLine($"EXR 浮点编码失败：{exrError}");
            return failures + 1;
        }

        var floatPixels = new float[size * size * 4];
        if (!ImageCodec.TryDecodeFloatInto(exr.AsSpan(0, exrWritten), floatPixels, size * 4, out _, out var floatIntoError, DecodeOptions.Default))
        {
            Console.Error.WriteLine($"TryDecodeFloatInto 失败：{floatIntoError}");
            failures++;
        }

        // ICO/CUR：单帧与多帧（IconFrame 集合）两种重载。
        var iconBound = 64 * 1024;
        var ico = new byte[iconBound];
        if (!ImageCodec.TryEncodeIco(rgba, size, size, size * 4, ico, out _, out var icoError))
        {
            Console.Error.WriteLine($"TryEncodeIco 失败：{icoError}");
            failures++;
        }

        var cur = new byte[iconBound];
        if (!ImageCodec.TryEncodeCur(rgba, size, size, size * 4, CurEncodeOptions.Default, cur, out _, out var curError))
        {
            Console.Error.WriteLine($"TryEncodeCur 失败：{curError}");
            failures++;
        }

        var frames = new[] { new IconFrame(rgba, size, size, size * 4) };
        var icoMulti = new byte[iconBound];
        if (!ImageCodec.TryEncodeIco(frames, icoMulti, out _, out var icoMultiError))
        {
            Console.Error.WriteLine($"多帧 TryEncodeIco 失败：{icoMultiError}");
            failures++;
        }

        var curMulti = new byte[iconBound];
        if (!ImageCodec.TryEncodeCur(frames, curMulti, out _, out var curMultiError))
        {
            Console.Error.WriteLine($"多帧 TryEncodeCur 失败：{curMultiError}");
            failures++;
        }

        // WebP 有损编码（ADR-026 2026-12-06 发布裁决公开）。
        var lossy = new byte[ImageCodec.GetMaxEncodedSize(size, size, ImageFormat.Webp)];
        if (!ImageCodec.TryEncodeWebpLossy(rgba, size, size, size * 4, WebpLossyEncodeOptions.Default, lossy, out _, out var lossyError))
        {
            Console.Error.WriteLine($"TryEncodeWebpLossy 失败：{lossyError}");
            failures++;
        }

        // GIF 动画编码（ADR-030）：两帧整画布 + 帧序列上界查询。
        var animationFrames = new[]
        {
            new AnimationFrame(rgba, 100, 0, 0, size, size),
            new AnimationFrame(rgba, 100, 0, 0, size, size),
        };
        var gifAnimationBound = ImageCodec.GetMaxEncodedSizeGifFrames(size, size, animationFrames.Length);
        var gifAnimation = new byte[gifAnimationBound];
        if (!ImageCodec.TryEncodeGifFrames(animationFrames, size, size, GifAnimationEncodeOptions.Default, gifAnimation, out _, out var gifAnimationError))
        {
            Console.Error.WriteLine($"TryEncodeGifFrames 失败：{gifAnimationError}");
            failures++;
        }

        return failures;
    }

    private static byte[] RgbSolid(int width, int height, byte r, byte g, byte b)
    {
        var rgb = new byte[width * height * 3];
        for (var i = 0; i < width * height; i++)
        {
            rgb[i * 3] = r;
            rgb[i * 3 + 1] = g;
            rgb[i * 3 + 2] = b;
        }

        return rgb;
    }

    private static int TiffExtCase()
    {
        const int size = 16;
        var rgba = BuildCorpus(size, size);

        var bound = ImageCodec.GetMaxEncodedSize(size, size, ImageFormat.Tiff);
        var tiled = new byte[bound];
        if (!ImageCodec.TryEncodeTiff(rgba, size, size, size * 4, new TiffEncodeOptions { Tiling = true, TileWidth = 16 }, tiled, out var tiledWritten, out var tiledEncodeError))
        {
            Console.Error.WriteLine($"TIFF 平铺编码失败：{tiledEncodeError}");
            return 1;
        }

        var decoded = new byte[size * size * 4];
        if (!ImageCodec.TryDecodeInto(tiled.AsSpan(0, tiledWritten), decoded, size * 4, out _, out var tiledDecodeError, DecodeOptions.Default))
        {
            Console.Error.WriteLine($"TIFF 平铺解码失败：{tiledDecodeError}");
            return 1;
        }

        var floats = new float[size * size * 4];
        for (var i = 0; i < floats.Length; i++) floats[i] = (i % 17) / 16.0f;
        var floatBound = ImageCodec.GetMaxEncodedSizeFloat(size, size, ImageFormat.Tiff);
        var floatEncoded = new byte[floatBound];
        if (!ImageCodec.TryEncodeFloat(floats, size, size, size * 4, TiffFloatEncodeOptions.Default, floatEncoded, out var floatWritten, out var floatEncodeError))
        {
            Console.Error.WriteLine($"TIFF 浮点编码失败：{floatEncodeError}");
            return 1;
        }

        if (!ImageCodec.TryDecodeFloat(floatEncoded.AsSpan(0, floatWritten), out _, out _, out var floatDecodeError, DecodeOptions.Default))
        {
            Console.Error.WriteLine($"TIFF 浮点解码失败：{floatDecodeError}");
            return 1;
        }

        return 0;
    }

    private static int DecodeLayoutCase()
    {
        const int size = 16;
        var rgba = BuildCorpus(size, size);
        var bound = ImageCodec.GetMaxEncodedSize(size, size, ImageFormat.Png);
        var encoded = new byte[bound];
        if (!ImageCodec.TryEncodePng(rgba, size, size, size * 4, PngEncodeOptions.Default, encoded, out var written, out var encodeError))
        {
            Console.Error.WriteLine($"解码布局 PNG 编码失败：{encodeError}");
            return 1;
        }

        var rgb24 = new byte[size * size * 3];
        if (!ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), rgb24, size * 3, out var info, out var error, new DecodeOptions { PixelFormat = PixelFormat.Rgb24 }) ||
            info.Width != size || info.Height != size)
        {
            Console.Error.WriteLine($"RGB24 解码失败：{error}");
            return 1;
        }

        var gray8 = new byte[size * size];
        if (!ImageCodec.TryDecode(encoded.AsSpan(0, written), out var allocated, out _, out error, new DecodeOptions { PixelFormat = PixelFormat.Gray8 }) ||
            allocated.Length != size * size)
        {
            Console.Error.WriteLine($"Gray8 解码失败：{error}");
            return 1;
        }

        var region = new PixelRegion(2, 2, 8, 8);
        var regionPixels = new byte[region.Width * region.Height * 4];
        if (!ImageCodec.TryDecodeRegion(encoded.AsSpan(0, written), region, regionPixels, region.Width * 4, out _, out var regionError, DecodeOptions.Default))
        {
            Console.Error.WriteLine($"区域解码失败：{regionError}");
            return 1;
        }

        // 有损调色板：全不透明输入走 Wu 量化，产物须能被本库读回。
        var lossy = new byte[bound];
        var lossyDecoded = new byte[size * size * 4];
        if (!ImageCodec.TryEncodePng(rgba, size, size, size * 4, new PngEncodeOptions { PaletteColors = 16, Dither = true }, lossy, out var lossyWritten, out var lossyError))
        {
            Console.Error.WriteLine($"有损调色板编码失败：{lossyError}");
            return 1;
        }

        if (!ImageCodec.TryDecodeInto(lossy.AsSpan(0, lossyWritten), lossyDecoded, size * 4, out _, out var lossyDecodeError, DecodeOptions.Default))
        {
            Console.Error.WriteLine($"有损调色板解码失败：{lossyDecodeError}");
            return 1;
        }

        // 16 位输出布局（ADR-018）：Rgba64 / Rgb48 / Gray16。
        var rgba64 = new byte[size * size * 8];
        if (!ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), rgba64, size * 8, out _, out var e64, new DecodeOptions { PixelFormat = PixelFormat.Rgba64 }))
        {
            Console.Error.WriteLine($"Rgba64 解码失败：{e64}");
            return 1;
        }

        var rgb48 = new byte[size * size * 6];
        if (!ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), rgb48, size * 6, out _, out var e48, new DecodeOptions { PixelFormat = PixelFormat.Rgb48 }))
        {
            Console.Error.WriteLine($"Rgb48 解码失败：{e48}");
            return 1;
        }

        var gray16 = new byte[size * size * 2];
        if (!ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), gray16, size * 2, out _, out var eg16, new DecodeOptions { PixelFormat = PixelFormat.Gray16 }))
        {
            Console.Error.WriteLine($"Gray16 解码失败：{eg16}");
            return 1;
        }

        // 元数据读取（ADR-018）。
        if (!ImageCodec.TryReadMetadata(encoded.AsMemory(0, written), out _, out var metadataError))
        {
            Console.Error.WriteLine($"PNG 元数据读取失败：{metadataError}");
            return 1;
        }

        // EXIF Orientation 转正（ADR-018）：PNG 无 EXIF 时应为恒等。
        var oriented = new byte[size * size * 4];
        if (!ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), oriented, size * 4, out var orientedInfo, out var orientedError, new DecodeOptions { ApplyOrientation = true }) ||
            orientedInfo.Width != size)
        {
            Console.Error.WriteLine($"Orientation 转正失败：{orientedError}");
            return 1;
        }

        // 流式 I/O（ADR-019）。
        using (var stream = new MemoryStream(encoded, 0, written, writable: false))
        {
            if (!ImageCodec.TryDecodeStream(stream, out var streamed, out _, out var streamError) ||
                streamed.Length != size * size * 4)
            {
                Console.Error.WriteLine($"流式解码失败：{streamError}");
                return 1;
            }
        }

        // 动画帧枚举（ADR-019）：静态 PNG 应返回单帧。
        var frames = new List<AnimationFrame>();
        if (!ImageCodec.TryEnumerateFrames(encoded.AsSpan(0, written), frames, out _, out var framesError) ||
            frames.Count != 1)
        {
            Console.Error.WriteLine($"动画帧枚举失败：{framesError}，帧数 {frames.Count}");
            return 1;
        }

        // 动画信息查询（ADR-032）：静态 PNG 应返回 1 帧、循环 0。
        if (!ImageCodec.TryReadAnimationInfo(encoded.AsSpan(0, written), out var animationInfo, out var animationError) ||
            animationInfo.FrameCount != 1 || animationInfo.LoopCount != 0 || animationInfo.Width != size)
        {
            Console.Error.WriteLine($"动画信息查询失败：{animationError}，{animationInfo}");
            return 1;
        }

        // 动画帧编码（ADR-031）：APNG 与动画 WebP 各两帧，回读帧数为 2。
        var framePixels = BuildCorpus(size, size);
        AnimationFrame[] animFrames =
        [
            new AnimationFrame(framePixels, 100, 0, 0, size, size),
            new AnimationFrame(framePixels, 100, 0, 0, size, size),
        ];
        var apngBound = ImageCodec.GetMaxEncodedSizePngFrames(size, size, 2);
        var apng = new byte[apngBound];
        if (!ImageCodec.TryEncodePngFrames(animFrames, size, size, default, apng, out var apngWritten, out var apngError))
        {
            Console.Error.WriteLine($"APNG 帧编码失败：{apngError}");
            return 1;
        }

        var webpFramesBound = ImageCodec.GetMaxEncodedSizeWebpFrames(size, size, 2);
        var webpFrames = new byte[webpFramesBound];
        if (!ImageCodec.TryEncodeWebpFrames(animFrames, size, size, new WebpAnimationEncodeOptions { Lossless = true }, webpFrames, out var webpWritten, out var webpError))
        {
            Console.Error.WriteLine($"动画 WebP 编码失败：{webpError}");
            return 1;
        }

        var roundTripFrames = new List<AnimationFrame>();
        if (!ImageCodec.TryEnumerateFrames(apng.AsSpan(0, apngWritten), roundTripFrames, out _, out var apngReadError) || roundTripFrames.Count != 2)
        {
            Console.Error.WriteLine($"APNG 回读失败：{apngReadError}，帧数 {roundTripFrames.Count}");
            return 1;
        }

        roundTripFrames.Clear();
        if (!ImageCodec.TryEnumerateFrames(webpFrames.AsSpan(0, webpWritten), roundTripFrames, out _, out var webpReadError) || roundTripFrames.Count != 2)
        {
            Console.Error.WriteLine($"动画 WebP 回读失败：{webpReadError}，帧数 {roundTripFrames.Count}");
            return 1;
        }

        // 首帧入口（ADR-036）：动画 WebP 取首帧，分配与直写两条路径。
        if (!ImageCodec.TryDecodeFirstFrame(webpFrames.AsSpan(0, webpWritten), out var webpFirstFrame, out var webpFirstInfo, out var webpFirstError) ||
            webpFirstInfo.Width != size || webpFirstFrame.Length != size * size * 4)
        {
            Console.Error.WriteLine($"动画 WebP 首帧解码失败：{webpFirstError}");
            return 1;
        }

        var webpFirstInto = new byte[size * size * 4];
        if (!ImageCodec.TryDecodeFirstFrameInto(webpFrames.AsSpan(0, webpWritten), webpFirstInto, size * 4, out _, out var webpFirstIntoError))
        {
            Console.Error.WriteLine($"动画 WebP 首帧直写失败：{webpFirstIntoError}");
            return 1;
        }

        return 0;
    }

    /// <summary>JPEG 1/8 缩放与 TIFF 多页（ADR-019）的 AOT 用例。</summary>
    private static int ScaledAndMultiPageCase()
    {
        const int width = 32;
        const int height = 24;
        var rgba = BuildCorpus(width, height);

        // JPEG 1/8 缩放：4:4:4 支持，尺寸应为 ceil(w/8)×ceil(h/8)。
        var jpeg = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Jpeg)];
        if (!ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4,
                new JpegEncodeOptions { Sampling = JpegSampling.Ycbcr444 }, jpeg, out var jpegWritten, out var jpegEncodeError))
        {
            Console.Error.WriteLine($"JPEG 编码失败：{jpegEncodeError}");
            return 1;
        }

        var scaledWidth = (width + 7) / 8;
        var scaledHeight = (height + 7) / 8;
        var scaled = new byte[scaledWidth * scaledHeight * 4];
        if (!ImageCodec.TryDecodeInto(jpeg.AsSpan(0, jpegWritten), scaled, scaledWidth * 4, out var scaledInfo, out var scaleError,
                new DecodeOptions { ScaleDenom = 8 }) ||
            scaledInfo.Width != scaledWidth || scaledInfo.Height != scaledHeight)
        {
            Console.Error.WriteLine($"JPEG 1/8 缩放失败：{scaleError}");
            return 1;
        }

        // 1/2 与 1/4 缩放（ADR-020：N×N 缩减 IDCT）。
        foreach (var denom in new[] { 2, 4 })
        {
            var w = (width + denom - 1) / denom;
            var h = (height + denom - 1) / denom;
            var buffer = new byte[w * h * 4];
            if (!ImageCodec.TryDecodeInto(jpeg.AsSpan(0, jpegWritten), buffer, w * 4, out var denomInfo, out var denomError,
                    new DecodeOptions { ScaleDenom = denom }) ||
                denomInfo.Width != w || denomInfo.Height != h)
            {
                Console.Error.WriteLine($"JPEG 1/{denom} 缩放失败：{denomError}");
                return 1;
            }
        }

        // 4:2:0 的 1/8 缩放（ADR-020：最常见的 JPEG 采样）。
        var jpeg420 = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Jpeg)];
        if (!ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4,
                new JpegEncodeOptions { Sampling = JpegSampling.Ycbcr420 }, jpeg420, out var jpeg420Written, out var jpeg420Error))
        {
            Console.Error.WriteLine($"JPEG 4:2:0 编码失败：{jpeg420Error}");
            return 1;
        }

        var scaled420 = new byte[scaledWidth * scaledHeight * 4];
        if (!ImageCodec.TryDecodeInto(jpeg420.AsSpan(0, jpeg420Written), scaled420, scaledWidth * 4, out _, out var error420,
                new DecodeOptions { ScaleDenom = 8 }))
        {
            Console.Error.WriteLine($"JPEG 4:2:0 的 1/8 缩放失败：{error420}");
            return 1;
        }

        // TIFF 多页：单页 TIFF 页数应为 1。
        var tiff = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Tiff)];        if (!ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, TiffEncodeOptions.Default, tiff, out var tiffWritten, out var tiffEncodeError))
        {
            Console.Error.WriteLine($"TIFF 编码失败：{tiffEncodeError}");
            return 1;
        }

        if (!ImageCodec.TryReadPageCount(tiff.AsSpan(0, tiffWritten), out var pageCount, out var countError) || pageCount != 1)
        {
            Console.Error.WriteLine($"TIFF 页数读取失败：{countError}，页数 {pageCount}");
            return 1;
        }

        var pagePixels = new byte[width * height * 4];
        if (!ImageCodec.TryDecodePage(tiff.AsSpan(0, tiffWritten), 0, pagePixels, width * 4, out _, out var pageError))
        {
            Console.Error.WriteLine($"TIFF 按页解码失败：{pageError}");
            return 1;
        }

        // 首帧入口（ADR-036）：TIFF 第 0 页，分配与直写两条路径。
        if (!ImageCodec.TryDecodeFirstFrame(tiff.AsSpan(0, tiffWritten), out var tiffFirstFrame, out var tiffFirstInfo, out var tiffFirstError) ||
            tiffFirstInfo.Width != width || tiffFirstFrame.Length != width * height * 4)
        {
            Console.Error.WriteLine($"TIFF 首帧解码失败：{tiffFirstError}");
            return 1;
        }

        var tiffFirstInto = new byte[width * height * 4];
        if (!ImageCodec.TryDecodeFirstFrameInto(tiff.AsSpan(0, tiffWritten), tiffFirstInto, width * 4, out _, out var tiffFirstIntoError))
        {
            Console.Error.WriteLine($"TIFF 首帧直写失败：{tiffFirstIntoError}");
            return 1;
        }

        return 0;
    }

    private static int ExrCase()
    {
        const int width = 4;
        const int height = 4;
        var source = new float[width * height * 4];
        for (var i = 0; i < source.Length; i++)
        {
            source[i] = (i % 16) * 0.25f;
        }

        var bound = ImageCodec.GetMaxEncodedSizeFloat(width, height, ImageFormat.Exr);
        var product = new byte[bound];
        if (!ImageCodec.TryEncodeFloat(source, width, height, width * 4, new ExrEncodeOptions { PixelType = ExrPixelType.Float, Compression = ExrCompression.Zips }, product, out var written, out var encodeError))
        {
            Console.Error.WriteLine($"EXR 编码失败：{encodeError}");
            return 1;
        }

        if (!ImageCodec.TryDecodeFloat(product.AsSpan(0, written), out var decoded, out var info, out var decodeError))
        {
            Console.Error.WriteLine($"EXR 解码失败：{decodeError}");
            return 1;
        }

        if (info.Width != width || info.Height != height || !decoded.AsSpan().SequenceEqual(source))
        {
            Console.Error.WriteLine("EXR 往返不一致");
            return 1;
        }

        return 0;
    }

    private static int ImagingCase()
    {
        const int size = 16;
        var rgba = BuildCorpus(size, size);

        var resized = new byte[8 * 8 * 4];
        if (!ImageOps.Resize(new ImageView(rgba, size, size, size * 4), resized, 8, 8, 8 * 4, ResizeOptions.Default, out var error))
        {
            Console.Error.WriteLine($"Imaging 缩放失败：{error}");
            return 1;
        }

        var same = new byte[size * size * 4];
        if (!ImageOps.Resize(new ImageView(rgba, size, size, size * 4), same, size, size, size * 4, ResizeOptions.Default, out error) ||
            !same.AsSpan().SequenceEqual(rgba))
        {
            Console.Error.WriteLine($"Imaging 同尺寸缩放不一致：{error}");
            return 1;
        }

        var rotated = new byte[size * size * 4];
        if (!ImageOps.Transform(new ImageView(rgba, size, size, size * 4), rotated, size * 4, new TransformOptions { RotateDegrees = 90 }, out var width, out var height, out error) ||
            width != size || height != size)
        {
            Console.Error.WriteLine($"Imaging 旋转失败：{error}");
            return 1;
        }

        var bicubic = new byte[8 * 8 * 4];
        if (!ImageOps.Resize(new ImageView(rgba, size, size, size * 4), bicubic, 8, 8, 8 * 4, new ResizeOptions { Resampler = ResamplerKind.Bicubic }, out error) ||
            !ImageOps.Resize(new ImageView(rgba, size, size, size * 4), bicubic, 8, 8, 8 * 4, new ResizeOptions { Resampler = ResamplerKind.Lanczos2 }, out error))
        {
            Console.Error.WriteLine($"Imaging 新采样器失败：{error}");
            return 1;
        }

        var filtered = new byte[size * size * 4];
        if (!ImageOps.Grayscale(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), filtered, size * 4, out error) ||
            !ImageOps.Invert(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), filtered, size * 4, out error) ||
            !ImageOps.Sepia(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), filtered, size * 4, out error) ||
            !ImageOps.Brightness(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), filtered, size * 4, new BrightnessOptions { Percent = 10 }, out error) ||
            !ImageOps.Contrast(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), filtered, size * 4, new ContrastOptions { Percent = 10 }, out error) ||
            !ImageOps.Saturation(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), filtered, size * 4, new SaturationOptions { Percent = 10 }, out error) ||
            !ImageOps.Gamma(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), filtered, size * 4, new GammaOptions { Gamma = 1.2 }, out error))
        {
            Console.Error.WriteLine($"Imaging 滤镜失败：{error}");
            return 1;
        }

        // ADR-017 新增滤镜：色彩变换、S 曲线与不透明度；Bgra32 布局走同一批内核。
        var bgra = new byte[size * size * 4];
        if (!ImageOps.Hue(new ImageView(rgba, size, size, size * 4, PixelFormat.Bgra32), bgra, size * 4, new HueOptions { Degrees = 30 }, out error) ||
            !ImageOps.ColorBalance(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), filtered, size * 4, new ColorBalanceOptions { Red = 10, Green = -5, Blue = 0 }, out error) ||
            !ImageOps.Colorize(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), filtered, size * 4, new ColorizeOptions { Hue = 200, Saturation = 0.6 }, out error) ||
            !ImageOps.Opacity(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), filtered, size * 4, new OpacityOptions { Percent = 50 }, out error) ||
            !ImageOps.Sigmoid(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), filtered, size * 4, new SigmoidOptions { Contrast = 8, Midpoint = 0.5 }, out error) ||
            !ImageOps.Invert(new ImageView(bgra, size, size, size * 4, PixelFormat.Bgra32), filtered, size * 4, out error))
        {
            Console.Error.WriteLine($"Imaging 色彩滤镜失败：{error}");
            return 1;
        }

        // ADR-017 卷积与组合滤镜：模糊、锐化、像素化、图层混合、遮罩。
        if (!ImageOps.GaussianBlur(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), filtered, size * 4, new GaussianBlurOptions { Sigma = 2.0 }, out error) ||
            !ImageOps.UnsharpMask(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), filtered, size * 4, new UnsharpMaskOptions { Sigma = 1.5, Amount = 80, Threshold = 4 }, out error) ||
            !ImageOps.Pixelate(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), filtered, size * 4, new PixelateOptions { BlockSize = 4 }, out error) ||
            !ImageOps.Overlay(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), new ImageView(bgra, size, size, size * 4, PixelFormat.Bgra32), filtered, size * 4, new OverlayOptions { Mode = BlendMode.Screen, Opacity = 70 }, out error) ||
            !ImageOps.Mask(new ImageView(rgba, size, size, size * 4, PixelFormat.Rgba32), new ImageView(bgra, size, size, size * 4, PixelFormat.Bgra32), filtered, size * 4, new MaskOptions { Source = MaskSource.Luminance, Opacity = 80 }, out error))
        {
            Console.Error.WriteLine($"Imaging 卷积/组合滤镜失败：{error}");
            return 1;
        }

        if (!ImageOps.GetRotateSize(size, size, new RotateOptions { AngleDegrees = 30 }, out var rotatedWidth, out var rotatedHeight, out error))
        {
            Console.Error.WriteLine($"Imaging 旋转尺寸失败：{error}");
            return 1;
        }

        var rotatedAny = new byte[rotatedWidth * rotatedHeight * 4];
        if (!ImageOps.Rotate(new ImageView(rgba, size, size, size * 4), rotatedAny, rotatedWidth * 4, new RotateOptions { AngleDegrees = 30 }, out _, out _, out error))
        {
            Console.Error.WriteLine($"Imaging 任意角度旋转失败：{error}");
            return 1;
        }

        var affineOptions = new AffineOptions { M11 = 1.2, M22 = 1.2 };
        if (!ImageOps.GetAffineSize(size, size, affineOptions, out var affineWidth, out var affineHeight, out error))
        {
            Console.Error.WriteLine($"Imaging 仿射尺寸失败：{error}");
            return 1;
        }

        var affine = new byte[affineWidth * affineHeight * 4];
        if (!ImageOps.Affine(new ImageView(rgba, size, size, size * 4), affine, affineWidth * 4, affineOptions, out _, out _, out error))
        {
            Console.Error.WriteLine($"Imaging 仿射失败：{error}");
            return 1;
        }

        if (!ImageOps.Quantize(new ImageView(rgba, size, size, size * 4), new QuantizeOptions { MaxColors = 16, Dither = true }, out var quantized, out error) ||
            quantized.ColorCount is < 1 or > 16 ||
            quantized.Indices.Length != size * size)
        {
            Console.Error.WriteLine($"Imaging 量化失败：{error}");
            return 1;
        }

        return 0;
    }

    private static int RoundTrip(ImageFormat format)
    {
        const int size = 64;
        var rgba = BuildCorpus(size, size);
        var bound = ImageCodec.GetMaxEncodedSize(size, size, format);
        var encoded = new byte[bound];
        if (!TryEncode(rgba, size, size, format, encoded, out var written, out var encodeError))
        {
            Console.Error.WriteLine($"{format} 编码失败：{encodeError}");
            return 1;
        }

        var decoded = new byte[size * size * 4];
        if (!ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, size * 4, out var info, out var decodeError, DecodeOptions.Default))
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

    private static bool TryEncode(byte[] rgba, int width, int height, ImageFormat format, byte[] destination,
        out int written, out EncodeError error) =>
        TryEncode(rgba, width, height, format, JpegEncodeOptions.Default, TiffEncodeOptions.Default,
            TgaEncodeOptions.Default, PbmEncodeOptions.Default, destination, out written, out error);

    private static bool TryEncode(byte[] rgba, int width, int height, ImageFormat format,
        JpegEncodeOptions jpegOptions, TiffEncodeOptions tiffOptions, TgaEncodeOptions tgaOptions,
        PbmEncodeOptions pbmOptions, byte[] destination, out int written, out EncodeError error)
    {
        return format switch
        {
            ImageFormat.Jpeg => ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, jpegOptions, destination, out written, out error),
            ImageFormat.Png => ImageCodec.TryEncodePng(rgba, width, height, width * 4, PngEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Gif => ImageCodec.TryEncodeGif(rgba, width, height, width * 4, GifEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Bmp => ImageCodec.TryEncodeBmp(rgba, width, height, width * 4, BmpEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Tiff => ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, tiffOptions, destination, out written, out error),
            ImageFormat.Webp => ImageCodec.TryEncodeWebp(rgba, width, height, width * 4, destination, out written, out error),
            ImageFormat.Qoi => ImageCodec.TryEncodeQoi(rgba, width, height, width * 4, destination, out written, out error),
            ImageFormat.Tga => ImageCodec.TryEncodeTga(rgba, width, height, width * 4, tgaOptions, destination, out written, out error),
            ImageFormat.Pbm => ImageCodec.TryEncodePbm(rgba, width, height, width * 4, pbmOptions, destination, out written, out error),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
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
