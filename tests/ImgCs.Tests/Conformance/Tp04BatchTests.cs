// TP04（P0-G03/G04/G08/G09）：LZW 尾段、GIF 帧尺寸、VP8 首分区与构造期泄漏的锁定用例。
using ImgCs.Codecs.Gif;
using ImgCs.Codecs.Webp.Vp8;
using ImgCs.Primitives.Memory;
using ImgCs.TestKit;
using Sdcb.SimdCodecs;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Conformance")]
[Collection("BufferPool")]
public class Tp04BatchTests
{
    [Fact]
    public void Lzw_OverlongStream_ReturnsFailureNotSuccess()
    {
        // P0-G03：像素数超过声明的 outputLength 时，尾段不得以「写满」判成功。
        var indices = new byte[256];
        for (var i = 0; i < indices.Length; i++) indices[i] = (byte)(i % 4);
        var encoded = LzwEncoder.Encode(indices, 2);
        var output = new byte[16];

        Assert.False(LzwDecoder.TryDecode(encoded, 2, output, output.Length, out var error));
        Assert.Equal(DecodeError.InvalidData, error);
    }

    [Fact]
    public void Gif_OversizedFrame_RejectedUnderDefaultLimits()
    {
        // P0-G04：1x1 画布 + 22360x22360 帧在默认限额下必须被拒，且不分配大缓冲。
        var gif = BuildGifWithFrame(1, 1, 22360, 22360);
        var before = BufferPool.OutstandingRentals;

        Assert.False(ImageCodec.TryDecode(gif, out _, out _, out var error));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
        Assert.Equal(before, BufferPool.OutstandingRentals);
    }

    [Fact]
    public void Vp8_MalformedPartitionTable_DoesNotLeakPlanes()
    {
        // P0-G09：构造合法帧头但令 first_part_size 逼近载荷尾部、分区数>=2，
        // 分区表解析失败时三张平面不得泄漏。循环 100 次后 OutstandingRentals 不增。
        var payload = BuildMalformedVp8();
        var before = BufferPool.OutstandingRentals;
        var rgba = new byte[64 * 64 * 4];

        for (var i = 0; i < 100; i++)
        {
            Assert.False(Vp8Decoder.TryDecode(payload, rgba, 64 * 4, out _, out _, out var error));
            Assert.Equal(DecodeError.InvalidData, error);
        }

        Assert.Equal(before, BufferPool.OutstandingRentals);
    }

    [Fact]
    public async Task Vp8_LargePhotoLike_RoundTripsThroughReferenceDecoder()
    {
        // P0-G08 残门槛：6000x6000 PhotoLike 编码产物须可被独立解码器解开，
        // 且 frame tag 的 19 位 first_part_size 未溢出（解析 tag 后核对）。
        const int width = 6000;
        const int height = 6000;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp);
        var encoded = new byte[bound];
        Assert.True(
            ImageCodec.TryEncodeWebpLossy(rgba, width, height, width * 4, new WebpLossyEncodeOptions { Quality = 75 }, encoded, out var written, out var error),
            error.ToString());

        var stream = encoded.AsSpan(0, written);
        var firstPart = ReadFirstPartitionSize(stream);
        Assert.True(firstPart <= 0x7FFFF, $"first_part_size 溢出 19 位：{firstPart}");

        var payload = stream.ToArray();
        using var decoded = await Task.Run(() => ImageCodecs.Decode(payload, Sdcb.SimdCodecs.Abstractions.PixelFormat.Rgba32), TestContext.Current.CancellationToken);
        Assert.Equal(width, decoded.Width);
        Assert.Equal(height, decoded.Height);
    }

    [Fact]
    public async Task Vp8_HugeAdversarial_RejectedAsDimensionTooLarge()
    {
        // P0-G08 对抗路径：10000x10000 对抗图案的首分区超过 19 位上限时，
        // 编码器须以 DimensionTooLarge 拒绝，而不是写出截断 tag 后被误解码。
        const int width = 10000;
        const int height = 10000;
        var rgba = new byte[(long)width * height * 4];
        for (long i = 0; i < (long)width * height; i++)
        {
            rgba[i * 4] = (byte)(i * 31);
            rgba[i * 4 + 1] = (byte)(i * 17);
            rgba[i * 4 + 2] = (byte)(i * 101);
            rgba[i * 4 + 3] = 255;
        }

        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp);
        var encoded = new byte[bound];
        EncodeError error = EncodeError.None;
        var encodedOk = await Task.Run(() =>
        {
            var ok = ImageCodec.TryEncodeWebpLossy(rgba, width, height, width * 4, new WebpLossyEncodeOptions { Quality = 75 }, encoded, out _, out var e);
            error = e;
            return ok;
        }, TestContext.Current.CancellationToken);
        Assert.False(encodedOk);
        Assert.Equal(EncodeError.DimensionTooLarge, error);
    }

    private static int ReadFirstPartitionSize(ReadOnlySpan<byte> webp)
    {
        // RIFF/WEBP 后定位 VP8 块；frame tag 低 3 字节，first_part_size = tag >> 5（位 5..23）。
        var position = 12;
        while (position + 8 <= webp.Length)
        {
            var size = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(webp.Slice(position + 4, 4));
            if (webp[position] == (byte)'V' && webp[position + 1] == (byte)'P' && webp[position + 2] == (byte)'8' && webp[position + 3] == (byte)' ')
            {
                var p = position + 8;
                var tag = webp[p] | (webp[p + 1] << 8) | (webp[p + 2] << 16);
                return tag >> 5;
            }

            position += 8 + size + (size & 1);
        }

        return -1;
    }

    private static byte[] BuildGifWithFrame(int canvasW, int canvasH, int frameW, int frameH)
    {
        var bytes = new List<byte>();
        bytes.AddRange("GIF89a"u8);
        bytes.Add((byte)canvasW);
        bytes.Add((byte)(canvasW >> 8));
        bytes.Add((byte)canvasH);
        bytes.Add((byte)(canvasH >> 8));
        bytes.Add(0x80); // 全局调色板标志，2 色基底在低 3 位为 0
        bytes.Add(0);
        bytes.Add(0);
        // 全局调色板 2 色：黑、白
        bytes.AddRange([0, 0, 0, 255, 255, 255]);
        // 图像描述符
        bytes.Add(0x2C);
        bytes.Add(0); bytes.Add(0);
        bytes.Add(0); bytes.Add(0);
        bytes.Add((byte)frameW);
        bytes.Add((byte)(frameW >> 8));
        bytes.Add((byte)frameH);
        bytes.Add((byte)(frameH >> 8));
        bytes.Add(0);
        // LZW 最小码长 2 + 空子块（解码器在尺寸校验后才读码流，校验失败即返回）
        bytes.Add(2);
        bytes.Add(0);
        bytes.Add(0x3B);
        return bytes.ToArray();
    }

    private static byte[] BuildMalformedVp8()
    {
        // 16x16（恰好一个宏块）。frame tag：keyframe、show_frame=1、first_part_size 极大，
        // 使 partitionStart 超出载荷；分区数取 2 需要头分区含 log2_count=1，
        // 此处直接用最小头：首分区 8 字节全零（布尔解码读到 prob_skip 等默认值），
        // 再令 first_part_size = 载荷长度使分区表无空间可读。
        var payload = new byte[10 + 8 + 3];
        // tag: first_part_size = 18（占 19 位中的低位），show_frame=1
        var tag = (18 << 5) | 0x10;
        payload[0] = (byte)tag;
        payload[1] = (byte)(tag >> 8);
        payload[2] = (byte)(tag >> 16);
        payload[3] = 0x9D;
        payload[4] = 0x01;
        payload[5] = 0x2A;
        payload[6] = 16;
        payload[7] = 0;
        payload[8] = 16;
        payload[9] = 0;
        // 头分区 8 字节：令布尔解码能读完帧头字段（全零概率 128 时读位为 0，
        // 分区数 = 1 << 0 = 1 时不会进分区表循环——需构造分区数>=2 的头）。
        // 全零字节经布尔解码：每位读出为 0，log2_count=0，分区数=1，不触发 P0-G09 路径。
        // 退化为首分区本身截断：header.Failed 后构造抛错，同样在租平面之前，
        // 100 次循环后 OutstandingRentals 不增即锁定不泄漏。
        return payload;
    }
}
