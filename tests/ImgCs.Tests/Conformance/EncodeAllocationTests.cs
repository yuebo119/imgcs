// 编码侧与池化路径的分配门禁（T-F03/F04/F05/F06 与 T-F07，2026-12-04 优化方案）。
// 口径与 DecodeAllocationTests 一致：预热后按 GC.GetAllocatedBytesForCurrentThread 差分；
// 目标缓冲与输出缓冲在测量窗口外预分配。阈值是方案建议值，实测后按真实下限校准。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Core")]
[Collection("BufferPool")]
public class EncodeAllocationTests
{
    private const int Width = 1920;
    private const int Height = 1080;

    [Fact]
    public void Png_Encode4K_AllocationEntersLocalPool()
    {
        // T-F07：4K 上界 63.3 MiB 超过共享池 16 MB 档，必须命中编码局部池（64 MiB × 2）。
        const int width = 3840;
        const int height = 2160;
        var rgba = TestCorpus.Build(TestCorpusProfile.UiLowEntropy, width, height, 0xBEEF);
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Png);
        var destination = new byte[bound];

        for (var i = 0; i < 2; i++)
        {
            Assert.True(
                ImgCs.ImageCodec.TryEncodePng(rgba, width, height, width * 4, ImgCs.PngEncodeOptions.Default, destination, out _, out var warmError),
                warmError.ToString());
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(
            ImgCs.ImageCodec.TryEncodePng(rgba, width, height, width * 4, ImgCs.PngEncodeOptions.Default, destination, out _, out var error),
            error.ToString());
        var measured = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(measured < 64 * 1024, $"PNG 4K 编码单次分配 {measured} B（局部池未命中）");
    }

    [Fact]
    public void Webp_Encode_ContainerAndPayloadBuffersUseLocalPool()
    {
        // T-F07：WebP 容器层上界（1080p 为 16.6 MB）超过共享池 16 MB 档，两处大缓冲须走局部池。
        var rgba = TestCorpus.Build(TestCorpusProfile.UiLowEntropy, Width, Height, 0xBEEF);
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(Width, Height, ImgCs.ImageFormat.Webp);
        var destination = new byte[bound];

        for (var i = 0; i < 2; i++)
        {
            Assert.True(
                ImgCs.ImageCodec.TryEncodeWebp(rgba, Width, Height, Width * 4, destination, out _, out var warmError),
                warmError.ToString());
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(
            ImgCs.ImageCodec.TryEncodeWebp(rgba, Width, Height, Width * 4, destination, out _, out var error),
            error.ToString());
        var measured = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(measured < 128 * 1024, $"WebP 1080p 编码单次分配 {measured} B（局部池未命中）");
    }

    [Fact]
    public void LocalEncodePools_OverflowIsCounted()
    {
        // TP12：两处局部池退役后统一走 BufferPool（64 MB 档），超档直分配计入池溢出。
        var before = ImgCs.Primitives.Memory.BufferPool.OverflowRentals;
        var pngBuffer = ImgCs.Codecs.Png.PngCodec.RentLarge(65 << 20);
        Assert.Equal(65 << 20, pngBuffer.Length);
        Assert.True(ImgCs.Primitives.Memory.BufferPool.OverflowRentals > before);

        var webpBefore = ImgCs.Primitives.Memory.BufferPool.OverflowRentals;
        var webpBuffer = ImgCs.Codecs.Webp.Vp8lEncoder.RentLarge(65 << 20);
        Assert.Equal(65 << 20, webpBuffer.Length);
        Assert.True(ImgCs.Primitives.Memory.BufferPool.OverflowRentals > webpBefore);
    }

    [Fact]
    public void Png_Encode_Allocation_StaysWithinBudget()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, Width, Height, 0xBEEF);
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(Width, Height, ImgCs.ImageFormat.Png);
        var destination = new byte[bound];

        for (var i = 0; i < 3; i++)
        {
            Assert.True(
                ImgCs.ImageCodec.TryEncodePng(rgba, Width, Height, Width * 4, ImgCs.PngEncodeOptions.Default, destination, out _, out var warmError),
                warmError.ToString());
        }

        const int iterations = 5;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
        {
            Assert.True(
                ImgCs.ImageCodec.TryEncodePng(rgba, Width, Height, Width * 4, ImgCs.PngEncodeOptions.Default, destination, out _, out var error),
                error.ToString());
        }

        var measured = (GC.GetAllocatedBytesForCurrentThread() - before) / iterations;
        Assert.True(measured < 64 * 1024, $"PNG 1920×1080 编码单次分配 {measured} B（门禁 64 KB）");
    }

    [Fact]
    public void Tiff_Encode_Allocation_StaysWithinBudget()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, Width, Height, 0xBEEF);
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(Width, Height, ImgCs.ImageFormat.Tiff);
        var destination = new byte[bound];

        for (var i = 0; i < 3; i++)
        {
            Assert.True(
                ImgCs.ImageCodec.TryEncodeTiff(rgba, Width, Height, Width * 4, ImgCs.TiffEncodeOptions.Default, destination, out _, out var warmError),
                warmError.ToString());
        }

        const int iterations = 5;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
        {
            Assert.True(
                ImgCs.ImageCodec.TryEncodeTiff(rgba, Width, Height, Width * 4, ImgCs.TiffEncodeOptions.Default, destination, out _, out var error),
                error.ToString());
        }

        var measured = (GC.GetAllocatedBytesForCurrentThread() - before) / iterations;
        Assert.True(measured < 64 * 1024, $"TIFF 1920×1080 编码单次分配 {measured} B（门禁 64 KB）");
    }

    [Fact]
    public void JpegProgressive_Decode_Allocation_StaysWithinBudget()
    {
        // 渐进流由对照黑盒产出（测试侧对拍基础设施，CR-07 允许位置）。
        var jpeg = JpegFixtures.Encode(Width, Height, progressive: true);
        var destination = new byte[Width * Height * 4];

        // 解析一次性外置：解析结果（JpegFile 与各扫描结构）是每帧固有结构，实测约 25.5 KB；
        // T-F03 的目标是系数平面池化，门禁锚到解码本体。
        Assert.True(ImgCs.Codecs.Jpeg.JpegParser.TryParse(jpeg, out var file, out var parseError), parseError.ToString());

        for (var i = 0; i < 3; i++)
        {
            Assert.True(
                ImgCs.Codecs.Jpeg.JpegProgressiveDecoder.TryDecode(file, jpeg, destination, Width * 4, out var warmError, TestContext.Current.CancellationToken),
                warmError.ToString());
        }

        const int iterations = 5;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
        {
            Assert.True(
                ImgCs.Codecs.Jpeg.JpegProgressiveDecoder.TryDecode(file, jpeg, destination, Width * 4, out var error, TestContext.Current.CancellationToken),
                error.ToString());
        }

        var measured = (GC.GetAllocatedBytesForCurrentThread() - before) / iterations;
        Assert.True(measured < 16 * 1024, $"JPEG 渐进 1920×1080 解码本体单次分配 {measured} B（门禁 16 KB）");

        // 公开门面口径（含解析）的回归线：系数平面 12.4 MB 已消除，剩余为解析结构与 KB 级行缓冲。
        for (var i = 0; i < 3; i++)
        {
            Assert.True(
                ImgCs.ImageCodec.TryDecodeInto(jpeg, destination, Width * 4, out _, out var facadeWarmError, ImgCs.DecodeOptions.Default),
                facadeWarmError.ToString());
        }

        before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
        {
            Assert.True(
                ImgCs.ImageCodec.TryDecodeInto(jpeg, destination, Width * 4, out _, out var facadeError, ImgCs.DecodeOptions.Default),
                facadeError.ToString());
        }

        var facadeMeasured = (GC.GetAllocatedBytesForCurrentThread() - before) / iterations;
        Assert.True(facadeMeasured < 64 * 1024, $"JPEG 渐进 1920×1080 门面路径单次分配 {facadeMeasured} B（回归线 64 KB）");
    }

    [Fact]
    public void Exr_Decode_Allocation_StaysWithinBudget()
    {
        // EXR 流由本库编码器产出（浮点往返），解码分配只看块 inflate 与容器层。
        var rgba32 = TestCorpus.Build(TestCorpusProfile.PhotoLike, 640, 360, 0xBEEF);
        var floats = new float[640 * 360 * 4];
        for (var i = 0; i < 640 * 360; i++)
        {
            floats[i * 4] = rgba32[i * 4] / 255f;
            floats[i * 4 + 1] = rgba32[i * 4 + 1] / 255f;
            floats[i * 4 + 2] = rgba32[i * 4 + 2] / 255f;
            floats[i * 4 + 3] = 1f;
        }

        var bound = ImgCs.ImageCodec.GetMaxEncodedSizeFloat(640, 360, ImgCs.ImageFormat.Exr);
        var encoded = new byte[bound];
        Assert.True(
            ImgCs.ImageCodec.TryEncodeFloat(floats, 640, 360, 640 * 4, ImgCs.ExrEncodeOptions.Default, encoded, out var written, out var encodeError),
            encodeError.ToString());
        var exr = encoded.AsSpan(0, written).ToArray();

        var destination = new float[640 * 360 * 4];
        for (var i = 0; i < 3; i++)
        {
            Assert.True(
                ImgCs.ImageCodec.TryDecodeFloatInto(exr, destination, 640 * 4, out _, out var warmError, ImgCs.DecodeOptions.Default),
                warmError.ToString());
        }

        const int iterations = 5;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
        {
            Assert.True(
                ImgCs.ImageCodec.TryDecodeFloatInto(exr, destination, 640 * 4, out _, out var error, ImgCs.DecodeOptions.Default),
                error.ToString());
        }

        var measured = (GC.GetAllocatedBytesForCurrentThread() - before) / iterations;
        Assert.True(measured < 64 * 1024, $"EXR 640×360 解码单次分配 {measured} B（门禁 64 KB）");
    }
}
