// ADR-003 检查方式第 1 条（解码目标缓冲足够时单次分配受控）的机械载体。
//
// 历史：该条长期只是文字，从未有测量，因此自管池的记账缺陷被静默掩盖 ——
// PNG 解码每轮重新分配整份中间缓冲（1024×768 白噪 5.45 MB/次），TIFF 每个 tile 新分配一次。
// 2026-11-21 修正池记账后这两项归零，本测试即为此设的回归门禁。
//
// 判据是「实测基线 + 10% 容忍」而非固定绝对值：基线里含解析对象图（PngFile / TiffFile）
// 与 BCL 内部状态（ZLibStream 的 inflater、LZW 字典），后者不归本库控制，无法压到零；
// 把它们压下去需要把解析结果改成 ref struct 或池化对象，收益是常数级、代价是全部格式的可读性。
// 真正要拦的是「新增未池化的分配」，基线门禁能精确捕捉这一点。
//
// 口径与 bench 的 --mem 一致：GC.GetAllocatedBytesForCurrentThread 差值 ÷ 迭代数，单线程（C-13）。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Core")]
[Collection("BufferPool")]
public class DecodeAllocationTests
{
    private const int Width = 320;
    private const int Height = 240;

    /// <summary>
    /// 实测基线（320×240，PhotoLike 语料，50 次迭代取均值），单位字节/次。
    /// 超基线 10% 即判红：说明新增了未池化的分配。
    /// 2026-11-22 补 Webp（此前该格式不在门禁覆盖内，实测 1920×1080 每轮 16.6–24.9 MB）：
    /// 池化整帧工作区并把容器载荷改为偏移视图后降到 27,640 B/次，残量为前缀码表与码长数组。
    /// 2026-11-26 补 GIF 的 LZW 四张表（固定 4096 项、约 24 KB）改进程级复用后，
    /// 1920×1080 解码分配 22,456 → 1,880 B；320×240 门禁口径实测 2,512 B（原基线 33,336）。
    /// </summary>
    private static readonly Dictionary<ImgCs.ImageFormat, long> Baseline = new()
    {
        [ImgCs.ImageFormat.Bmp] = 704,
        [ImgCs.ImageFormat.Tga] = 688,
        [ImgCs.ImageFormat.Pbm] = 632,
        [ImgCs.ImageFormat.Qoi] = 912,
        [ImgCs.ImageFormat.Tiff] = 2120,
        [ImgCs.ImageFormat.Png] = 10408,
        [ImgCs.ImageFormat.Jpeg] = 12080,
        [ImgCs.ImageFormat.Gif] = 2512,
        [ImgCs.ImageFormat.Webp] = 27640,
    };

    private const double RegressionTolerance = 1.10;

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
            ImgCs.ImageFormat.Ico => ImgCs.ImageCodec.TryEncodeIco(rgba, width, height, width * 4, destination, out written, out error),
            ImgCs.ImageFormat.Cur => ImgCs.ImageCodec.TryEncodeCur(rgba, width, height, width * 4, ImgCs.CurEncodeOptions.Default, destination, out written, out error),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
    }

    private static long Measure(int width, int height, ImgCs.ImageFormat format)
    {
        // PhotoLike 全不透明：PBM 只接受不透明输入（带 alpha 返回 UnsupportedFeature），
        // 其余格式对语料无要求，统一用同一套像素保证跨格式可比。
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, format);
        var buffer = new byte[Math.Max(bound, 4096)];
        Assert.True(
            TryEncode(rgba, width, height, format, buffer, out var written, out var encodeError),
            $"{format} {width}x{height} 编码失败：{encodeError}");

        var encoded = buffer.AsSpan(0, written).ToArray();
        var destination = new byte[width * height * 4];

        // 迭代数取 50：单次分配接近 0 时，10 次迭代的差值会被 GC 内部计数抖动放大成数百字节。
        const int warmup = 5;
        const int iterations = 50;
        for (var i = 0; i < warmup; i++)
        {
            Assert.True(ImgCs.ImageCodec.TryDecodeInto(encoded, destination, width * 4, out _, out var error, DecodeOptions.Default), error.ToString());
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
        {
            ImgCs.ImageCodec.TryDecodeInto(encoded, destination, width * 4, out _, out var error, DecodeOptions.Default);
            Assert.Equal(ImgCs.DecodeError.None, error);
        }

        return (GC.GetAllocatedBytesForCurrentThread() - before) / iterations;
    }

    [Theory]
    [InlineData(ImgCs.ImageFormat.Png)]
    [InlineData(ImgCs.ImageFormat.Bmp)]
    [InlineData(ImgCs.ImageFormat.Tga)]
    [InlineData(ImgCs.ImageFormat.Qoi)]
    [InlineData(ImgCs.ImageFormat.Pbm)]
    [InlineData(ImgCs.ImageFormat.Tiff)]
    [InlineData(ImgCs.ImageFormat.Jpeg)]
    [InlineData(ImgCs.ImageFormat.Gif)]
    [InlineData(ImgCs.ImageFormat.Webp)]
    public void Decode_Allocation_StaysWithinMeasuredBaseline(ImgCs.ImageFormat format)
    {
        var measured = Measure(Width, Height, format);
        var limit = (long)(Baseline[format] * RegressionTolerance);
        Assert.True(
            measured <= limit,
            $"{format} 解码单次分配 {measured} 字节，超实测基线 {Baseline[format]} 的 10%（上限 {limit}）：新增了未池化的分配");
    }

    [Theory]
    [InlineData(ImgCs.ImageFormat.Png)]
    [InlineData(ImgCs.ImageFormat.Tiff)]
    [InlineData(ImgCs.ImageFormat.Webp)]
    public void Decode_SameSizeRepeated_DoesNotAllocateMoreThanBaseline(ImgCs.ImageFormat format)
    {
        // 池命中检查：连续两次同尺寸解码，第二次不得超基线。
        // 旧记账缺陷下 PNG 第二次会是 MB 量级（整份中间缓冲重新分配）。
        _ = Measure(Width, Height, format);
        var second = Measure(Width, Height, format);
        var limit = (long)(Baseline[format] * RegressionTolerance);
        Assert.True(
            second <= limit,
            $"{format} 同尺寸第二次解码分配 {second} 字节（上限 {limit}），池未命中");
    }

    [Fact]
    public void Decode_Ico_Allocation_StaysWithinMeasuredBaseline()
    {
        // ICO 上限 256×256；用 128×128 走同一 Measure 口径。
        var measured = Measure(128, 128, ImgCs.ImageFormat.Ico);
        const long baseline = 12_000;
        var limit = (long)(baseline * RegressionTolerance);
        Assert.True(measured <= limit, $"Ico 解码单次分配 {measured} 字节，超基线 {baseline} 的 10%（上限 {limit}）");
    }

    [Fact]
    public void Decode_Cur_Allocation_StaysWithinMeasuredBaseline()
    {
        var measured = Measure(128, 128, ImgCs.ImageFormat.Cur);
        const long baseline = 12_000;
        var limit = (long)(baseline * RegressionTolerance);
        Assert.True(measured <= limit, $"Cur 解码单次分配 {measured} 字节，超基线 {baseline} 的 10%（上限 {limit}）");
    }

    /// <summary>
    /// 带 alpha 的有损 WebP：alpha 走容器的 ALPH 块。本库不编码有损 WebP（D-07），上面的门禁用本库编码器
    /// 产流，故该路径此前不在覆盖内。ALPH 的整帧 alpha 缓冲原为每次 new（1080p 即 2 MB 大对象），
    /// 2026-11-25 改走池后 1920×1080 由 2,184 KB 降到 159 KB/次。流由参照编码器产生（对拍用法）。
    /// </summary>
    [Fact]
    public void Decode_LossyWebpWithAlpha_StaysWithinMeasuredBaseline()
    {
        const int width = 1920;
        const int height = 1080;
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                rgba[i] = (byte)x;
                rgba[i + 1] = (byte)y;
                rgba[i + 2] = (byte)((x + y) >> 1);
                rgba[i + 3] = (byte)(x * 255 / (width - 1));
            }
        }

        using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder
        {
            FileFormat = SixLabors.ImageSharp.Formats.Webp.WebpFileFormatType.Lossy,
        });
        var encoded = stream.ToArray();
        var destination = new byte[width * height * 4];

        const int warmup = 5;
        const int iterations = 20;
        for (var i = 0; i < warmup; i++)
        {
            Assert.True(ImgCs.ImageCodec.TryDecodeInto(encoded, destination, width * 4, out var info, out var warmupError, DecodeOptions.Default), warmupError.ToString());
            Assert.True(info.HasAlpha, "参照编码器产出的流应带 ALPH 块");
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
        {
            ImgCs.ImageCodec.TryDecodeInto(encoded, destination, width * 4, out _, out var error, DecodeOptions.Default);
            Assert.Equal(ImgCs.DecodeError.None, error);
        }

        var measured = (GC.GetAllocatedBytesForCurrentThread() - before) / iterations;
        const long baseline = 163_000; // 2026-11-25 实测 159.1 KB/次
        var limit = (long)(baseline * RegressionTolerance);
        Assert.True(
            measured <= limit,
            $"有损 WebP 带 alpha 解码单次分配 {measured} 字节，超实测基线 {baseline} 的 10%（上限 {limit}）：ALPH 缓冲未走池");
    }

    /// <summary>
    /// 非 Rgba32 布局的解码分配上界（ADR-016 §2）：2026-12-04 T-O04 起中间 RGBA8 缓冲改为
    /// 池租借（此前 DecodeAllocate 每次整图 GC 分配），稳态分配只剩解析残量（PNG 约 10 KB）。
    /// 阈值取 16 KB 常数，用于捕捉整图 GC 分配回归；16 位布局（Rgba64/Rgb48/Gray16）同口径。
    /// </summary>
    [Theory]
    [InlineData(ImgCs.PixelFormat.Gray8, 1)]
    [InlineData(ImgCs.PixelFormat.Rgb24, 3)]
    [InlineData(ImgCs.PixelFormat.Bgra32, 4)]
    [InlineData(ImgCs.PixelFormat.Bgr24, 3)]
    [InlineData(ImgCs.PixelFormat.Rgba64, 8)]
    [InlineData(ImgCs.PixelFormat.Rgb48, 6)]
    [InlineData(ImgCs.PixelFormat.Gray16, 2)]
    public void DecodeInto_NonRgba32_AllocationBoundedByIntermediateRgba(ImgCs.PixelFormat format, int bytesPerPixel)
    {
        const int width = 320;
        const int height = 240;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Png);
        var buffer = new byte[Math.Max(bound, 4096)];
        Assert.True(ImgCs.ImageCodec.TryEncodePng(rgba, width, height, width * 4, ImgCs.PngEncodeOptions.Default, buffer, out var written, out var encodeError), encodeError.ToString());
        var encoded = buffer.AsSpan(0, written).ToArray();

        var destination = new byte[width * height * bytesPerPixel];
        var options = new ImgCs.DecodeOptions { PixelFormat = format };
        const int warmup = 5;
        const int iterations = 50;
        for (var i = 0; i < warmup; i++)
        {
            Assert.True(ImgCs.ImageCodec.TryDecodeInto(encoded, destination, width * bytesPerPixel, out _, out var warmupError, options), warmupError.ToString());
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
        {
            ImgCs.ImageCodec.TryDecodeInto(encoded, destination, width * bytesPerPixel, out _, out var error, options);
            Assert.Equal(ImgCs.DecodeError.None, error);
        }

        var measured = (GC.GetAllocatedBytesForCurrentThread() - before) / iterations;
        const long limit = 16 * 1024;
        Assert.True(
            measured <= limit,
            $"{format} 解码单次分配 {measured} 字节，超 {limit} 上限：非 Rgba32 中转缓冲未走池（出现整图 GC 分配）");
    }

    /// <summary>
    /// 区域解码的整图路径（PNG 非整宽区域）改用池缓冲后，单次分配只剩解析残量，
    /// 不再每次分配整幅 W×H×4。320×240 的整图为 307,200 B，门槛取 100 KB 可明确区分。
    /// </summary>
    [Fact]
    public void DecodeRegion_FullImagePath_DoesNotAllocateWholeImagePerCall()
    {
        const int width = 320;
        const int height = 240;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Png);
        var buffer = new byte[Math.Max(bound, 4096)];
        Assert.True(
            ImgCs.ImageCodec.TryEncodePng(rgba, width, height, width * 4, ImgCs.PngEncodeOptions.Default, buffer, out var written, out var encodeError),
            encodeError.ToString());
        var encoded = buffer.AsSpan(0, written).ToArray();

        // X > 0 使 PNG 无法走按需行窗口，强制整图解码后裁剪。
        var region = new ImgCs.PixelRegion(16, 16, 64, 48);
        var destination = new byte[region.Width * region.Height * 4];
        const int warmup = 5;
        const int iterations = 50;
        for (var i = 0; i < warmup; i++)
        {
            Assert.True(ImgCs.ImageCodec.TryDecodeRegion(encoded, region, destination, region.Width * 4, out _, out var warmupError), warmupError.ToString());
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
        {
            Assert.True(ImgCs.ImageCodec.TryDecodeRegion(encoded, region, destination, region.Width * 4, out _, out var decodeError), decodeError.ToString());
        }

        var measured = (GC.GetAllocatedBytesForCurrentThread() - before) / iterations;
        const long limit = 100_000;
        Assert.True(measured <= limit, $"区域解码单次分配 {measured} 字节，超过 {limit}：整图缓冲未走池");
    }
}
