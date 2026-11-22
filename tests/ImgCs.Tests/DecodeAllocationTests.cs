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
public class DecodeAllocationTests
{
    private const int Width = 320;
    private const int Height = 240;

    /// <summary>
    /// 实测基线（320×240，PhotoLike 语料，50 次迭代取均值），单位字节/次。
    /// 超基线 10% 即判红：说明新增了未池化的分配。
    /// 2026-11-22 补 Webp（此前该格式不在门禁覆盖内，实测 1920×1080 每轮 16.6–24.9 MB）：
    /// 池化整帧工作区并把容器载荷改为偏移视图后降到 27,640 B/次，残量为前缀码表与码长数组。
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
        [ImgCs.ImageFormat.Gif] = 33336,
        [ImgCs.ImageFormat.Webp] = 27640,
    };

    private const double RegressionTolerance = 1.10;

    private static long Measure(int width, int height, ImgCs.ImageFormat format)
    {
        // PhotoLike 全不透明：PBM 只接受不透明输入（带 alpha 返回 UnsupportedFeature），
        // 其余格式对语料无要求，统一用同一套像素保证跨格式可比。
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, format, null);
        var buffer = new byte[Math.Max(bound, 4096)];
        Assert.True(
            ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, format, null, buffer, out var written, out var encodeError),
            $"{format} {width}x{height} 编码失败：{encodeError}");

        var encoded = buffer.AsSpan(0, written).ToArray();
        var destination = new byte[width * height * 4];

        // 迭代数取 50：单次分配接近 0 时，10 次迭代的差值会被 GC 内部计数抖动放大成数百字节。
        const int warmup = 5;
        const int iterations = 50;
        for (var i = 0; i < warmup; i++)
        {
            Assert.True(ImgCs.ImageCodec.TryDecodeInto(encoded, destination, width * 4, out _, out var error), error.ToString());
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
        {
            ImgCs.ImageCodec.TryDecodeInto(encoded, destination, width * 4, out _, out var error);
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
}
